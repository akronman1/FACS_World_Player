using System;
using System.IO;
using System.Threading;

namespace FACS.WorldPlayer.Editor
{
    // UnityFS uses raw blocks, without an LZ4 frame or the LZMA-alone size field.
    internal static class WorldCompression
    {
        internal static void ReadExact(Stream stream, byte[] output, int offset, int count)
        {
            while (count > 0) {
                int n = stream.Read(output, offset, count);
                if (n == 0) throw new EndOfStreamException("Truncated UnityFS block");
                count -= n;
                offset += n;
            }
        }

        static int Length(byte[] input, ref int index, int length, int limit)
        {
            if (length == 15) {
                int extra;
                do {
                    if (index >= input.Length) throw new InvalidDataException("Missing LZ4 length");
                    extra = input[index++];
                    length = checked(length + extra);
                } while (extra == 255);
            }
            if (length > limit) throw new InvalidDataException("Invalid LZ4 length");
            return length;
        }

        internal static byte[] Lz4(Stream stream, int packed, int size, CancellationToken token)
        {
            if (packed > 64 << 20 || size > 64 << 20)
                throw new InvalidDataException("LZ4 block exceeds 64 MiB");
            var src = new byte[packed];
            var dst = new byte[size];
            ReadExact(stream, src, 0, packed);
            int i = 0, j = 0;
            while (i < packed) {
                token.ThrowIfCancellationRequested();
                int tag = src[i++];
                int literals = Length(src, ref i, tag >> 4, size - j);
                if (literals > packed - i) throw new InvalidDataException("Truncated LZ4 literals");
                Buffer.BlockCopy(src, i, dst, j, literals);
                i += literals;
                j += literals;
                if (i == packed) break;
                if (packed - i < 2) throw new InvalidDataException("Missing LZ4 distance");
                int back = src[i] | src[i + 1] << 8;
                i += 2;
                if (back == 0 || back > j) throw new InvalidDataException("Invalid LZ4 distance");
                int end = j + 4 + Length(src, ref i, tag & 15, size - j - 4);
                // Matches may overlap their source.
                while (j < end) { dst[j] = dst[j - back]; j++; }
            }
            if (j != size) throw new InvalidDataException("Wrong LZ4 output length");
            return dst;
        }

        // Forward-only LZMA1 reader. Discard gaps, retaining just the history window.
        internal sealed class Lzma
        {
            readonly Stream source;
            readonly long end;
            readonly byte[] window;
            readonly int size, lc, literalMask, positionMask;
            readonly CancellationToken token;
            readonly ushort[] literal;
            readonly ushort[] match = Model(192), repeated = Model(12), shortRep = Model(192);
            readonly ushort[] rep0 = Model(12), rep1 = Model(12), rep2 = Model(12);
            readonly ushort[] slots = Model(256), special = Model(114), align = Model(16);
            readonly ushort[] length = Model(514), repeatLength = Model(514);
            uint range = uint.MaxValue, code;
            int state, pending, distance = 1, second = 1, third = 1, fourth = 1;
            internal int Position { get; private set; }

            static ushort[] Model(int count)
            {
                var m = new ushort[count];
                for (int i = 0; i < count; i++) m[i] = 1024;
                return m;
            }

            internal Lzma(Stream input, int packed, int unpacked, CancellationToken cancellation)
            {
                source = input;
                end = input.Position + packed;
                size = unpacked;
                token = cancellation;
                int properties = Next();
                lc = properties % 9;
                literalMask = (1 << (properties / 9 % 5)) - 1;
                positionMask = (1 << (properties / 45)) - 1;
                uint dictionary = 0;
                for (int i = 0; i < 32; i += 8) dictionary |= (uint)Next() << i;
                if (properties >= 225 || dictionary > 128 << 20 || Next() != 0)
                    throw new InvalidDataException("Invalid LZMA header or dictionary above 128 MiB");
                window = new byte[Math.Min(size, Math.Max(4096, (int)dictionary))];
                literal = Model(768 * (literalMask + 1) << lc);
                for (int i = 0; i < 4; i++) code = code << 8 | (uint)Next();
            }

            int Next()
            {
                if (source.Position >= end) throw new EndOfStreamException("Truncated LZMA block");
                int value = source.ReadByte();
                if (value < 0) throw new EndOfStreamException();
                return value;
            }

            void Normalize()
            {
                if (range >= 1u << 24) return;
                range <<= 8;
                code = code << 8 | (uint)Next();
            }

            int Bit(ushort[] model, int index)
            {
                int probability = model[index];
                uint split = (range >> 11) * (uint)probability;
                int bit = code < split ? 0 : 1;
                if (bit == 0) {
                    range = split;
                    probability += (2048 - probability) >> 5;
                } else {
                    range -= split;
                    code -= split;
                    probability -= probability >> 5;
                }
                model[index] = (ushort)probability;
                Normalize();
                return bit;
            }

            int Tree(ushort[] model, int start, int bits, bool reverse = false)
            {
                int node = 1, reversed = 0;
                for (int i = 0; i < bits; i++) {
                    int bit = Bit(model, start + node);
                    node = node * 2 + bit;
                    reversed |= bit << i;
                }
                return reverse ? reversed : node - (1 << bits);
            }

            int Run(ushort[] model, int slot)
            {
                if (Bit(model, 0) == 0) return 2 + Tree(model, 2 + slot * 8, 3);
                if (Bit(model, 1) == 0) return 10 + Tree(model, 130 + slot * 8, 3);
                return 18 + Tree(model, 258, 8);
            }

            int Distance(int run)
            {
                int slot = Tree(slots, Math.Min(3, run - 2) * 64, 6);
                if (slot < 4) return slot + 1;
                int bits = (slot >> 1) - 1;
                long start = (long)(2 + (slot & 1)) << bits;
                if (slot < 14)
                    return (int)start + Tree(special, (int)start - slot - 1, bits, true) + 1;
                for (int i = bits - 1; i >= 4; i--) {
                    range >>= 1;
                    if (code >= range) { code -= range; start += 1L << i; }
                    Normalize();
                }
                return checked((int)(start + Tree(align, 0, 4, true) + 1));
            }

            byte History(int back)
            {
                if (back > Position || back > window.Length || back < 1)
                    throw new InvalidDataException("Invalid LZMA match");
                return window[(Position - back) % window.Length];
            }

            byte Decode()
            {
                if (pending > 0) { pending--; return History(distance); }
                int slot = Position & positionMask;
                int index = state * 16 + slot;
                if (Bit(match, index) == 0) {
                    int previous = Position == 0 ? 0 : History(1);
                    int context = ((Position & literalMask) << lc) + (previous >> (8 - lc));
                    int node = 1, predictor = state >= 7 ? History(distance) : 0;
                    bool useMatch = state >= 7;
                    while (node < 256) {
                        int expected = (predictor >> 7) & 1;
                        predictor <<= 1;
                        int bit = Bit(literal, context * 768 + node + (useMatch ? 256 * (1 + expected) : 0));
                        if (bit != expected) useMatch = false;
                        node = node * 2 + bit;
                    }
                    state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                    return (byte)(node - 256);
                }
                if (Bit(repeated, state) == 0) {
                    fourth = third; third = second; second = distance;
                    pending = Run(length, slot);
                    distance = Distance(pending);
                    state = state < 7 ? 7 : 10;
                } else {
                    if (Bit(rep0, state) == 0) {
                        if (Bit(shortRep, index) == 0) {
                            state = state < 7 ? 9 : 11;
                            return History(distance);
                        }
                    } else {
                        int next = second;
                        if (Bit(rep1, state) != 0) {
                            next = third;
                            if (Bit(rep2, state) != 0) { next = fourth; fourth = third; }
                            third = second;
                        }
                        second = distance; distance = next;
                    }
                    pending = Run(repeatLength, slot);
                    state = state < 7 ? 8 : 11;
                }
                if (pending > size - Position) throw new InvalidDataException("LZMA match outside block");
                pending--;
                return History(distance);
            }

            internal void Read(int offset, byte[] output, int start, int count)
            {
                if (offset < Position || offset > size - count) throw new InvalidDataException("Invalid LZMA range");
                while (Position < offset + count) {
                    if ((Position & 16383) == 0) token.ThrowIfCancellationRequested();
                    byte b = Decode();
                    window[Position % window.Length] = b;
                    if (Position >= offset) output[start++] = b;
                    Position++;
                }
            }
        }
    }
}
