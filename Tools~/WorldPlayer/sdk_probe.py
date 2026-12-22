#!/usr/bin/env python3
"""Read serialized metadata only; SDK classification never uses engine version."""
import argparse, collections, contextlib, json, sys
from pathlib import Path
from unity_reader import Reader, bundle_nodes, tree, value
# Observed descriptor script identifiers; only accepted with descriptor structure when tree exists.
DESCRIPTORS={'968355895766b3cc5a266b8893136300':'SDK2','1c74e2dc62cfa415f1b5ef70f03220c6':'SDK3'}

def fields(t):
    if t is None:return set()
    result={t[1]}
    for child in t[4]:result.update(fields(child))
    return result

def marker(script, names):
    if {'spawns','spawnOrder','ReferenceCamera','RespawnHeightY'}<=names and script in DESCRIPTORS:
        return DESCRIPTORS[script], 'scene descriptor signature'
    if {'Triggers','TriggerType','BroadcastType','Events','ParameterString','ParameterObject'}<=names:
        return 'SDK2','VRC_Trigger structure'
    if {'serializedProgramAsset','serializedPublicVariablesBytesString','publicVariablesUnityEngineObjects'}<=names:
        return 'SDK3','UdonBehaviour structure'
    if {'serializedProgramBytesString','programUnityEngineObjects','serializationDataFormat'}<=names:
        return 'SDK3','serialized Udon program structure'
    return None

def script_marker(d):
    n=d.get('m_Namespace');c=d.get('m_ClassName');a=d.get('m_AssemblyName','')
    if isinstance(n,str) and isinstance(c,str):
        if n.startswith('VRC.SDK3') or n.startswith('VRC.Udon'):
            if c == 'VRCSceneDescriptor':
                return 'SDK3',n+'.'+c
        if (n=='VRCSDK2' or n.startswith('VRCSDK2.')) and c == 'VRC_SceneDescriptor':
            return 'SDK2',n+'.'+c
    return None

def detect(path):
    evidence=[]; nodes=0; targets=set(); formats=set(); errors=[]
    path=Path(path).resolve(); before=path.stat()
    with contextlib.redirect_stdout(sys.stderr):
        for name,d in bundle_nodes(path):
            nodes+=1
            try:
                r=Reader(d[:20]);ms,sz,v,off=[r.u32() for _ in range(4)];e=r.read('B');r.take(3)
                if v not in (17,18,19,20,21,22):raise ValueError('unsupported serialized format '+str(v))
                if v>=22:
                    r=Reader(d[:48]);r.pos=20;ms=r.u32();sz=r.read('q');off=r.read('q');r.take(8)
                h=r.pos
                if e not in (0,1) or sz!=len(d) or not h<=off<=sz:raise ValueError('invalid serialized header')
                r=Reader(d[:off]);r.pos=h;r.endian='<' if e==0 else '>';r.cstring();targets.add(r.i32());formats.add(v);has_tree=r.read('B');ts=[]
                for _ in range(r.count(100000)):
                    cl=r.i32();r.read('B');r.read('h');script=r.take(16).hex() if cl==114 else '';r.take(16)
                    t=tree(r,v) if has_tree else None
                    if has_tree and v>=21:r.take(4*r.count(100000))
                    ts.append((cl,script,t))
                counts=collections.Counter(); scripts=[]
                for _ in range(r.count()):
                    r.align();pid=r.read('q');o=r.read('q') if v>=22 else r.u32();s=r.u32();ti=r.i32()
                    if not 0<=ti<len(ts) or o<0 or off+o+s>sz:raise ValueError('invalid object extent')
                    counts[ti]+=1
                    if ts[ti][0]==115 and ts[ti][2] is not None:scripts.append((pid,o,s,ti))
                for pid,o,s,ti in scripts:
                    rr=Reader(d[off+o:off+o+s],r.endian)
                    try:
                        info=value(rr,ts[ti][2]); hit=script_marker(info) if rr.pos==s else None
                    except Exception:hit=None
                    if hit:evidence.append(dict(sdk=hit[0],reason=hit[1],script="MonoScript",count=1,node=name))
                for ti,count in counts.items():
                    cl,script,t=ts[ti]
                    if cl!=114:continue
                    hit=marker(script,fields(t))
                    # No guessing from type hash alone for stripped data.
                    if hit:evidence.append(dict(sdk=hit[0],reason=hit[1],script=script,count=count,node=name))
            except Exception as ex:errors.append(name+': '+str(ex))
    after=path.stat()
    if (before.st_size,before.st_mtime_ns)!=(after.st_size,after.st_mtime_ns):raise ValueError('bundle changed during inspection')
    kinds={x['sdk'] for x in evidence if x['script']!='MonoScript'}
    sdk='UNKNOWN' if errors or not kinds else 'MIXED' if len(kinds)>1 else next(iter(kinds))
    return dict(sdk=sdk,platform='WINDOWS' if targets and targets<={5,19} else 'UNKNOWN_OR_UNSUPPORTED',serialized_formats=sorted(formats),nodes=nodes,evidence=evidence,errors=errors,size=after.st_size)

def main():
    p=argparse.ArgumentParser();p.add_argument('bundle');a=p.parse_args()
    try:print(json.dumps(detect(a.bundle),ensure_ascii=True))
    except Exception as e:print(json.dumps(dict(sdk='UNKNOWN',platform='UNKNOWN_OR_UNSUPPORTED',evidence=[],errors=[str(e)])));return 2
    return 0
if __name__=='__main__':sys.exit(main())
