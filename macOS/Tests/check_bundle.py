"""Verify packaged receipts, binary architectures, loader paths and version floor."""
import hashlib,json,plistlib,re,subprocess,sys
from pathlib import Path

app=Path(sys.argv[1]).resolve(strict=True)
contents=app/'Contents'
root=contents/'Resources/Cardio'
files=[p for p in app.rglob("*") if p.is_file()]
assert (contents/'Resources/PORTING.md').read_bytes()==(Path(__file__).resolve().parents[1]/'PORTING.md').read_bytes()
info=plistlib.loads((contents/'Info.plist').read_bytes())
types={d['UTTypeIdentifier']:d['UTTypeTagSpecification']['public.filename-extension'] for d in info['UTExportedTypeDeclarations']}
assert types['org.eonstudio.cta-review']==['eoncta']
assert any('org.eonstudio.cta-review' in d.get('LSItemContentTypes',[]) for d in info['CFBundleDocumentTypes'])
def version(s):
    return tuple(int(i) for i in (s+'.0.0').split('.')[:3])
floor=version(info['LSMinimumSystemVersion'])
assert all(not p.is_symlink() for p in app.rglob("*"))
assert not any(p.suffix in ('.pdb','.pyc') or p.name in ('.DS_Store','.env') for p in files)
def verify(path,digest):
    if not path.is_relative_to(root):raise ValueError(path)
    assert path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest()==digest.lower(),path
for key in ('engine','modules','solver'):
    data=root/key
    if key=='solver':
        meta=json.loads((data/'manifest.json').read_bytes())
        index={n:v['sha256'] for n,v in meta['provenance'].items()}
    else:
        index=json.loads((data/'files.json').read_bytes())
    assert index
    if key=='modules':
        for name in ('cta','cta_mesh','cta_network','series','studio_cpr'):
            relative='lib/eonmedimage/vascular/'+name+'.py'
            assert relative in index,relative
            assert (data/relative).read_bytes()==(Path(__file__).resolve().parents[1]/'vascular'/(name+'.py')).read_bytes()
        assert {'lib/eonmedimage/vascular/cpr.py','lib/eonmedimage/slab.py'}<=index.keys()
        print('PASS eoncta registration, five vascular adapters and pinned CPR modules')
    for name,value in index.items():verify((data/name).resolve(),value)
    print('PASS',key,len(index),'verified files')
manifest=json.loads((root/'modules/sources.json').read_bytes())
verify(root/'SuiteWorker.py',manifest['worker_sha256'])
verify(root/'libeonmesh_sdk.dylib',manifest['mesh_sdk_sha256'])

def run(*args):
    return subprocess.check_output(args,text=True,stderr=subprocess.STDOUT)
macho={b'\xcf\xfa\xed\xfe',b'\xca\xfe\xba\xbe',b'\xca\xfe\xba\xbf'}
total=0
highest=(0,0,0)
for path in files:
    with path.open('rb') as f:
        if f.read(4) not in macho:continue
    total+=1
    assert 'arm64' in run('/usr/bin/lipo','-archs',path).split(),path
    header=run('/usr/bin/otool','-arch','arm64','-l',path)
    for minimum in re.findall(r'^\s*minos ([\d\.]+)',header,re.M):
        v=version(minimum)
        highest=max(highest,v)
        assert v<=floor, (path,minimum,info['LSMinimumSystemVersion'])
    # LC_ID_DYLIB is metadata about this file, not a runtime dependency.
    for item in re.split(r'Load command \d+',header):
        if not re.search(r'\bcmd LC_(?:LOAD_(?:WEAK_)?DYLIB|REEXPORT_DYLIB|RPATH)\b',item):continue
        dep=re.search(r'\b(?:path|name) (.+?) \(offset \d+\)',item)
        assert dep is not None,(path,item)
        name=dep[1]
        assert name.startswith(('/usr/lib/','/System/','@loader_path','@executable_path','@rpath/')), (path,name)
        if name.startswith('@loader_path/'):
            actual=(path.parent/name.split('/',1)[1]).resolve()
            assert actual.is_relative_to(app), (path,name)
            if 'LC_RPATH' not in item and 'LC_LOAD_WEAK_DYLIB' not in item:assert actual.is_file(),(path,name)
assert total>=70 and 'arm64' in run('/usr/bin/lipo','-archs',contents/'MacOS/EONStudio')
print('PASS',total,'Mach-O files contain Apple Silicon code, maximum minos','.'.join(map(str,highest)))
print('PASS',info['CFBundleShortVersionString'],info['CFBundleIdentifier'],len(files),'files')
siblings={'EONCardio':'cardio','EONMedImage':'image','EONMesh':'mesh','EONSim':'sim'}
if any((app.parent/(name+".app")).is_dir() for name in siblings):
    icons={(contents/'Resources/AppIcon.icns').read_bytes()}
    for name,area in siblings.items():
        other=app.parent/(name+".app")
        run("/usr/bin/codesign","--verify","--deep","--strict",other)
        base=other/"Contents"
        cfg=plistlib.loads((base/"Info.plist").read_bytes())
        assert cfg["CFBundleIdentifier"]==info["CFBundleIdentifier"]+"."+area
        assert cfg["EONPrimaryWorkspace"]==area and cfg["CFBundleExecutable"]==name
        assert cfg["CFBundleVersion"]==info["CFBundleVersion"]
        assert "CFBundleDocumentTypes" not in cfg
        icons.add((base/"Resources/AppIcon.icns").read_bytes())
        assert (base/"Frameworks/libEONWebP.dylib").read_bytes()==(contents/"Frameworks/libEONWebP.dylib").read_bytes()
        # Signing each copy changes its code signature. Compare the text section.
        def text_segment(path):
            section=re.search(r'sectname __text\s+segname __TEXT\s+addr \S+\s+size (0x\w+)\s+offset (\d+)',
                              run('/usr/bin/otool','-l',path))
            assert section, path
            with path.open('rb') as f:
                f.seek(int(section[2]))
                return hashlib.sha256(f.read(int(section[1],16))).hexdigest()
        assert text_segment(base/"MacOS"/name)==text_segment(contents/'MacOS/EONStudio')
    assert len(icons)==5
    print('PASS four separately signed workspace applications and distinct icons')
