using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace FACS.WorldPlayer.Editor
{
    // Pure managed inspection. Runs on a worker and never registers an AssetBundle with Unity.
    internal sealed class WorldMetadata
    {
        const int MiB = 1024 * 1024;
        const long Limit = 2048L * MiB;
        readonly CancellationToken token;
        readonly FileStream file;
        readonly List<Block> blocks = new List<Block>();
        readonly List<Node> nodes = new List<Node>();
        readonly Dictionary<string, FACSSdkEvidence> evidence = new Dictionary<string, FACSSdkEvidence>();
        bool windows = true, sdk2, sdk3;
        int current = -1;
        byte[] decoded;
        WorldCompression.Lzma lzma;
        long remainingMetadata = 256L * MiB;

        struct Block { internal long Start, Offset; internal int Size, Packed, Mode; }
        struct Node { internal long Start, Size; internal string Name; }

        sealed class Cursor
        {
            readonly byte[] data;
            internal bool Little;
            internal int Pos;
            internal Cursor(byte[] bytes) { data = bytes; }
            internal int Skip(int count)
            {
                if (count < 0 || count > data.Length - Pos) throw new InvalidDataException("Truncated metadata");
                int p = Pos;
                Pos += count;
                return p;
            }
            internal int Byte() => data[Skip(1)];
            internal int U16() => Little ? Byte() | Byte() << 8 : Byte() << 8 | Byte();
            internal uint U32() => Little ? (uint)U16() | (uint)U16() << 16 : (uint)U16() << 16 | (uint)U16();
            internal long I64() => Little ? U32() | (long)U32() << 32 : (long)U32() << 32 | U32();
            internal int Count(int max)
            {
                uint value = U32();
                if (value > max) throw new InvalidDataException("Metadata count or size outside limits");
                return (int)value;
            }
            internal string Text()
            {
                int start = Pos;
                while (Byte() != 0)
                    if (Pos - start > 4096) throw new InvalidDataException("Overlong metadata string");
                return Encoding.UTF8.GetString(data, start, Pos - start - 1);
            }
            internal string ScriptId() => BitConverter.ToString(data, Skip(16), 16).Replace("-", "");
            internal HashSet<string> Fields(int version, bool inspect)
            {
                int count = Count(100000), size = Count(10000000);
                int stride = version >= 19 ? 32 : 24;
                int rows = Skip(count * stride);
                int strings = Skip(size);
                if (!inspect) return null;
                int end = Pos;
                var fields = new HashSet<string>(StringComparer.Ordinal);
                int previous = -1;
                for (int i = 0; i < count; i++) {
                    Pos = rows + i * stride + 2;
                    int level = Byte();
                    if (level > previous + 1 || (i != 0 && level == 0))
                        throw new InvalidDataException("Invalid TypeTree hierarchy");
                    previous = level;
                    Pos += 5;
                    uint name = U32();
                    // SDK-specific names are local strings, never Unity shared strings.
                    if ((name & 0x80000000u) != 0) continue;
                    if (name >= size) throw new InvalidDataException("Invalid TypeTree name");
                    int start = strings + (int)name;
                    int zero = Array.IndexOf(data, (byte)0, start, Math.Min(64, end - start));
                    if (zero >= 0) fields.Add(Encoding.UTF8.GetString(data, start, zero - start));
                }
                Pos = end;
                return fields;
            }
        }

        WorldMetadata(FileStream stream, CancellationToken cancellation)
        {
            file = stream;
            token = cancellation;
        }

        internal static FACSSdkResult Inspect(string path, CancellationToken token)
        {
            var info = new FileInfo(path);
            long size = info.Length, stamp = info.LastWriteTimeUtc.Ticks;
            if (size < 32 || size > Limit) throw new InvalidDataException("Expected a UnityFS file up to 2 GiB");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536)) {
                var world = new WorldMetadata(stream, token);
                world.Directory();
                foreach (var node in world.nodes) {
                    token.ThrowIfCancellationRequested();
                    world.InspectNode(node);
                }
                info.Refresh();
                if (!info.Exists || info.Length != size || info.LastWriteTimeUtc.Ticks != stamp)
                    throw new IOException("World changed during inspection. Select it again.");
                return new FACSSdkResult {
                    sdk = world.sdk2 ? (world.sdk3 ? "MIXED" : "SDK2") : world.sdk3 ? "SDK3" : "UNKNOWN",
                    platform = world.windows ? "WINDOWS" : "UNKNOWN_OR_UNSUPPORTED",
                    errors = Array.Empty<string>(),
                    evidence = new List<FACSSdkEvidence>(world.evidence.Values).ToArray()
                };
            }
        }

        void Directory()
        {
            var header = new byte[(int)Math.Min(file.Length, 16384)];
            WorldCompression.ReadExact(file, header, 0, header.Length);
            var h = new Cursor(header);
            if (h.Text() != "UnityFS") throw new InvalidDataException("Expected a UnityFS bundle");
            int version = h.Count(8);
            if (version < 6) throw new InvalidDataException("Unsupported UnityFS version");
            h.Text(); h.Text();
            if (h.I64() != file.Length) throw new InvalidDataException("Bundle length mismatch");
            int packed = h.Count(32 * MiB), size = h.Count(32 * MiB);
            uint flags = h.U32();
            bool atEnd = (flags & 128) != 0;
            long head = version >= 7 ? (h.Pos + 15) & ~15 : h.Pos;
            if (packed == 0 || size == 0 || head + packed > file.Length)
                throw new InvalidDataException("Invalid bundle index");
            file.Position = atEnd ? file.Length - packed : head;
            var index = new Cursor(Unpack((int)(flags & 63), packed, size));
            index.Skip(16);
            long physical = head + (atEnd ? 0 : packed), logical = 0;
            if ((flags & 512) != 0) physical = (physical + 15) & ~15L;
            int count = index.Count(500000);
            for (int i = 0; i < count; i++) {
                int expanded = index.Count(int.MaxValue), compressed = index.Count(int.MaxValue);
                int mode = index.U16() & 63;
                if (expanded == 0 || compressed == 0 || physical + compressed > file.Length - (atEnd ? packed : 0)
                    || logical + expanded > Limit || mode > 3 || (mode == 0 && expanded != compressed))
                    throw new InvalidDataException("Invalid UnityFS data block");
                blocks.Add(new Block { Start = logical, Offset = physical, Size = expanded, Packed = compressed, Mode = mode });
                physical += compressed;
                logical += expanded;
            }
            count = index.Count(100000);
            for (int i = 0; i < count; i++) {
                var node = new Node { Start = index.I64(), Size = index.I64() };
                uint kind = index.U32();
                node.Name = index.Text();
                if (node.Start < 0 || node.Size < 0 || node.Size > logical - node.Start)
                    throw new InvalidDataException("Invalid UnityFS entry");
                if ((kind & 4) != 0) nodes.Add(node);
            }
            if (nodes.Count == 0) throw new InvalidDataException("No serialized Unity files");
            nodes.Sort((a,b) => a.Start.CompareTo(b.Start));
            long end = 0;
            foreach (var node in nodes) {
                if (node.Start < end) throw new InvalidDataException("Overlapping serialized files");
                end = node.Start + node.Size;
            }
        }

        byte[] Unpack(int mode, int packed, int size)
        {
            if (mode == 2 || mode == 3) return WorldCompression.Lz4(file, packed, size, token);
            var bytes = new byte[size];
            if (mode == 0 && size == packed) WorldCompression.ReadExact(file, bytes, 0, size);
            else if (mode == 1) new WorldCompression.Lzma(file, packed, size, token).Read(0, bytes, 0, size);
            else throw new InvalidDataException("Unsupported UnityFS compression");
            return bytes;
        }

        void Read(long offset, byte[] output, int start, int count)
        {
            while (count > 0) {
                token.ThrowIfCancellationRequested();
                if (current < 0 || offset >= blocks[current].Start + blocks[current].Size) {
                    do { current++; } while (current < blocks.Count && offset >= blocks[current].Start + blocks[current].Size);
                    if (current == blocks.Count) throw new EndOfStreamException();
                    var next = blocks[current];
                    file.Position = next.Offset;
                    decoded = null;
                    lzma = null;
                    if (next.Mode == 1) lzma = new WorldCompression.Lzma(file, next.Packed, next.Size, token);
                    else if (next.Mode != 0) decoded = Unpack(next.Mode, next.Packed, next.Size);
                }
                var block = blocks[current];
                int local = checked((int)(offset - block.Start));
                int take = Math.Min(count, block.Size - local);
                if (lzma != null) lzma.Read(local, output, start, take);
                else if (decoded != null) Buffer.BlockCopy(decoded, local, output, start, take);
                else {
                    file.Position = block.Offset + local;
                    WorldCompression.ReadExact(file, output, start, take);
                }
                count -= take; offset += take; start += take;
            }
        }

        static string Identify(string id, HashSet<string> f)
        {
            if (f.Contains("spawns") && f.Contains("spawnOrder") && f.Contains("ReferenceCamera") && f.Contains("RespawnHeightY")) {
                if (id == "968355895766B3CC5A266B8893136300") return "SDK2 scene descriptor";
                if (id == "1C74E2DC62CFA415F1B5EF70F03220C6") return "SDK3 scene descriptor";
            }
            if (f.Contains("Triggers") && f.Contains("TriggerType") && f.Contains("BroadcastType") && f.Contains("Events")
                && f.Contains("ParameterString") && f.Contains("ParameterObject")) return "SDK2 VRC_Trigger";
            if (f.Contains("serializedProgramAsset") && f.Contains("serializedPublicVariablesBytesString")
                && f.Contains("publicVariablesUnityEngineObjects")) return "SDK3 UdonBehaviour";
            if (f.Contains("serializedProgramBytesString") && f.Contains("programUnityEngineObjects")
                && f.Contains("serializationDataFormat")) return "SDK3 serialized Udon program";
            return null;
        }

        void InspectNode(Node node)
        {
            var bytes = new byte[48];
            if (node.Size < 20) throw new InvalidDataException("Truncated serialized file");
            Read(node.Start, bytes, 0, 20);
            var h = new Cursor(bytes);
            uint metadata = h.U32();
            long size = h.U32();
            int version = h.Count(22);
            long data = h.U32();
            int endian = h.Byte();
            int header = version == 22 ? 48 : 20;
            if (version < 17 || endian > 1 || node.Size < header) throw new InvalidDataException("Unsupported serialized header");
            if (version == 22) {
                Read(node.Start + 20, bytes, 20, 28);
                h.Pos = 20;
                metadata = h.U32();
                size = h.I64();
                data = h.I64();
            }
            if (size != node.Size || data > size || data < header || metadata > data - header
                || metadata > 128 * MiB || (remainingMetadata -= metadata) < 0)
                throw new InvalidDataException("Invalid or oversized serialized metadata");
            var buffer = new byte[(int)metadata];
            Read(node.Start + header, buffer, 0, buffer.Length);
            var r = new Cursor(buffer) { Little = endian == 0 };
            r.Text();
            uint target = r.U32();
            windows &= target == 5 || target == 19;
            int tree = r.Byte();
            if (tree > 1) throw new InvalidDataException("Invalid TypeTree flag");
            var reasons = new string[r.Count(100000)];
            for (int i = 0; i < reasons.Length; i++) {
                token.ThrowIfCancellationRequested();
                bool behaviour = r.U32() == 114;
                r.Skip(3);
                string script = behaviour ? r.ScriptId() : null;
                r.Skip(16);
                if (tree == 0) continue;
                var fields = r.Fields(version, behaviour);
                if (behaviour) reasons[i] = Identify(script, fields);
                if (version >= 21) r.Skip(4 * r.Count(100000));
            }
            int count = r.Count(2000000);
            for (int i = 0; i < count; i++) {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                r.Skip((-r.Pos & 3) + 8);
                long offset = version >= 22 ? r.I64() : r.U32();
                uint length = r.U32();
                int type = r.Count(reasons.Length - 1);
                if (offset < 0 || offset > size - data - length) throw new InvalidDataException("Invalid object extent");
                string reason = reasons[type];
                if (reason == null) continue;
                if (!evidence.TryGetValue(reason, out var item)) {
                    string sdk = reason.Substring(0, 4);
                    sdk2 |= sdk == "SDK2";
                    sdk3 |= sdk == "SDK3";
                    evidence.Add(reason, item = new FACSSdkEvidence { sdk = sdk, reason = reason, node = node.Name });
                }
                item.count++;
            }
        }
    }
}
