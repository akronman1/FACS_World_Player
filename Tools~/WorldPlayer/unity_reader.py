"""Read-only UnityFS and embedded type trees. Native path: formats 17, 21, 22; optional UnityPy fallback."""
import struct, lzma
from pathlib import Path
import lz4.block

MAX_BYTES = 2 * 1024**3
class Reader:
    def __init__(self, data, endian='>'):
        self.data, self.pos, self.endian = data, 0, endian
    def take(self, n):
        if n < 0 or self.pos+n > len(self.data): raise ValueError('truncated data')
        out = self.data[self.pos:self.pos+n]; self.pos += n; return out
    def read(self, fmt): return struct.unpack(self.endian+fmt, self.take(struct.calcsize(fmt)))[0]
    def u32(self): return self.read('I')
    def i32(self): return self.read('i')
    def cstring(self):
        end = self.data.find(b'\0', self.pos)
        if end < 0: raise ValueError('unterminated string')
        return self.take(end-self.pos+1)[:-1].decode('utf-8', 'replace')
    def align(self, n=4): self.take((-self.pos)%n)
    def count(self, limit=2_000_000):
        n=self.i32()
        if not 0 <= n <= limit: raise ValueError(f'array length out of range: {n}')
        return n

def decompress(data, size, mode):
    if not 0 <= size <= MAX_BYTES: raise ValueError('decompression limit')
    if mode == 0: out = data
    elif mode in (2,3): out=lz4.block.decompress(data, uncompressed_size=size)
    elif mode == 1:
        if len(data)<5: raise ValueError('invalid LZMA header')
        p=data[0]; dictionary=int.from_bytes(data[1:5], 'little')
        if p>=225 or dictionary>MAX_BYTES: raise ValueError('invalid LZMA properties')
        dec=lzma.LZMADecompressor(format=lzma.FORMAT_RAW,filters=[dict(id=lzma.FILTER_LZMA1,dict_size=dictionary,lc=p%9,lp=(p//9)%5,pb=p//45)])
        out=dec.decompress(data[5:], max_length=size+1)
    else: raise ValueError(f'unsupported compression {mode}')
    if len(out)!=size: raise ValueError(f'decompression size mismatch {len(out)} != {size}')
    return out

def bundle_nodes(path):
    """Memory map compressed input, decompress only blocks intersecting requested ranges."""
    import mmap, bisect
    from functools import lru_cache
    size=Path(path).stat().st_size
    if not 0<size<=MAX_BYTES: raise ValueError('bundle size outside native limit')
    with open(path,'rb') as f, mmap.mmap(f.fileno(),0,access=mmap.ACCESS_READ) as data:
        r=Reader(data);sig=r.cstring();version=r.u32();engine=r.cstring();revision=r.cstring()
        if sig!='UnityFS' or version not in (6,7,8):raise ValueError(f'unsupported bundle {sig} v{version}')
        declared=r.read('q');cs=r.u32();us=r.u32();flags=r.u32()
        if declared!=size:raise ValueError('bundle size mismatch')
        if version>=7:r.align(16)
        info=data[-cs:] if flags&0x80 else r.take(cs)
        m=Reader(decompress(info,us,flags&63));m.take(16)
        blocks=[(m.u32(),m.u32(),m.read('H')) for _ in range(m.count())]
        nodes=[(m.read('q'),m.read('q'),m.u32(),m.cstring()) for _ in range(m.count())]
        if flags&0x200:r.align(16)
        starts=[0];compressed=[];pos=r.pos
        for u,c,mode in blocks:
            if not u or pos+c>size-(cs if flags&0x80 else 0):raise ValueError('invalid block extent')
            compressed.append(pos);pos+=c;starts.append(starts[-1]+u)
        if starts[-1]>MAX_BYTES:raise ValueError('bundle expanded size limit')
        visited=set();decoded=0
        @lru_cache(maxsize=8)
        def block(i):
            nonlocal decoded
            u,c,mode=blocks[i];off=compressed[i];visited.add(i);decoded+=u
            return decompress(data[off:off+c],u,mode&63)
        class Node:
            def __init__(self,offset,length):self.offset=offset;self.length=length
            def __len__(self):return self.length
            def __getitem__(self,key):
                if not isinstance(key,slice) or key.step not in (None,1):raise ValueError('unsupported node access')
                a,b,_=key.indices(self.length);a+=self.offset;b+=self.offset;parts=[]
                while a<b:
                    i=bisect.bisect_right(starts,a)-1;stop=min(b,starts[i+1]);parts.append(block(i)[a-starts[i]:stop-starts[i]]);a=stop
                return b''.join(parts)
        for offset,length,flag,name in nodes:
            if offset<0 or length<0 or offset+length>starts[-1]:raise ValueError('invalid bundle node')
            if flag&4:yield name,Node(offset,length)
        print(f'UnityFS selective read: {len(visited)}/{len(blocks)} unique blocks; {sum(blocks[i][0] for i in visited)}/{starts[-1]} uncompressed bytes touched; {decoded} bytes decoded incl. cache misses',flush=True)

# Unity's shared type-tree string identifiers; unknown identifiers remain explicit.
COMMON={86:'ColorRGBA',263:'MonoBehaviour',349:'m_Enabled',374:'m_GameObject',490:'m_Script',741:'Quaternionf',49:'Array',55:'Base',76:'bool',81:'char',106:'data',117:'double',155:'first',161:'float',222:'int',231:'long long',241:'map',387:'m_Index',427:'m_Name',519:'m_Type',543:'pair',688:'PPtr<Texture>',778:'second',789:'short',795:'size',800:'SInt16',807:'SInt32',814:'SInt64',821:'SInt8',840:'string',894:'TypelessData',907:'UInt16',914:'UInt32',921:'UInt64',928:'UInt8',934:'unsigned int',947:'unsigned long long',966:'unsigned short',981:'vector',988:'Vector2f',997:'Vector3f',1006:'Vector4f'}
PRIMITIVES={'bool':'B','char':'B','SInt8':'b','UInt8':'B','short':'h','SInt16':'h','UInt16':'H','unsigned short':'H','int':'i','SInt32':'i','unsigned int':'I','UInt32':'I','SInt64':'q','long long':'q','UInt64':'Q','unsigned long long':'Q','float':'f','double':'d'}

def tree(r, version=17):
    n=r.count(100000); size=r.count(10_000_000)
    rows=[struct.unpack(r.endian+'hBBIIiii'+('Q' if version>=19 else ''), r.take(32 if version>=19 else 24))[:8] for _ in range(n)]; buf=r.take(size)
    def st(i):
        if i&0x80000000:return COMMON.get(i&0x7fffffff,'common_'+str(i&0x7fffffff))
        return buf[i:buf.index(b'\0',i)].decode('utf-8','replace')
    root=[]; stack=[(-1,root)]
    for _,lev,_,t,name,sz,_,flag in rows:
        while stack[-1][0]>=lev:stack.pop()
        node=(st(t),st(name),sz,flag,[]);stack[-1][1].append(node);stack.append((lev,node[4]))
    return root[0] if root else None

def value(r,node):
    t,name,sz,flag,ch=node
    if t=='string':
        n=r.count(64*1024**2); val=r.take(n).decode('utf-8','replace');r.align()
    elif t=='TypelessData': val=r.take(r.count(512*1024**2)); r.align()
    elif t in PRIMITIVES: val=r.read(PRIMITIVES[t])
    elif t=='Array' or (ch and ch[0][0]=='Array'):
        a=node if t=='Array' else ch[0]; elem=a[4][1]; n=r.count(512*1024**2 if elem[0] in ('UInt8','char') else 2_000_000)
        if elem[0] in ('UInt8','char') and not elem[3]&0x4000: val=r.take(n)
        else: val=[value(r,elem) for _ in range(n)]
        if a[3]&0x4000:r.align()
    elif ch: val={c[1]:value(r,c) for c in ch}
    elif sz>=0:val=r.take(sz)
    else: raise ValueError(f'unknown variable type {t} ({name})')
    if flag&0x4000:r.align()
    return val

def native_objects(path):
    for filename,d in bundle_nodes(path):
        r=Reader(d[:20]); ms,sz,version,offset=[r.u32() for _ in range(4)]; e=r.read('B');r.take(3)
        if version not in (17,21,22):raise ValueError(f'{filename}: serialized format {version} unsupported')
        if version>=22:
            r=Reader(d[:48]);r.pos=20;ms=r.u32();sz=r.read('q');offset=r.read('q');r.take(8)
        header_size=r.pos
        if sz!=len(d) or offset>sz or offset<20:raise ValueError('invalid serialized header')
        r=Reader(d[:offset]);r.pos=header_size
        r.endian='<' if e==0 else '>'; unity=r.cstring(); platform=r.i32(); has_tree=r.read('B');types=[]
        if not has_tree:raise ValueError('stripped type tree; try --reader unitypy')
        for _ in range(r.count(100000)):
            cl=r.i32();r.read('B');r.read('h')
            if cl==114:r.take(16)
            r.take(16);types.append((cl,tree(r,version)))
            if version>=21:r.take(4*r.count(100000))
        for _ in range(r.count()):
            r.align();pid=r.read('q');o=r.read('q') if version>=22 else r.u32();s=r.u32();ti=r.i32();cl,tr=types[ti]
            if cl not in (21,48):continue
            if offset+o+s>len(d):raise ValueError('object outside file')
            raw=d[offset+o:offset+o+s]; rr=Reader(raw,r.endian)
            try:
                val=value(rr,tr)
                if rr.pos!=len(raw):raise ValueError(f'type tree consumed {rr.pos}/{len(raw)} bytes')
                yield filename,pid,cl,unity,platform,val,None
            except Exception as ex:yield filename,pid,cl,unity,platform,None,str(ex)

def unitypy_objects(path):
    import UnityPy
    env=UnityPy.load(str(path))
    for obj in env.objects:
        cl=int(obj.type.value)
        if cl not in (21,48):continue
        file=obj.assets_file
        try:
            val=obj.read_typetree(); yield file.name,obj.path_id,cl,str(file.unity_version),str(file.target_platform),val,None
        except Exception as ex:yield file.name,obj.path_id,cl,str(file.unity_version),str(file.target_platform),None,str(ex)
