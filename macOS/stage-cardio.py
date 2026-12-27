"""Stage a relocatable macOS engine. Node is used only to generate preset data."""
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

studio = Path(__file__).resolve().parents[1]
pack = studio / 'packaging'
liang = studio / 'native/liang'
sys.path[:0] = [str(pack),str(liang)]
from stage_editors import stage, stage_profiles
from mixed_boundaries import compiler
from install import digest

def run(*args, **kwargs):
    subprocess.run(args,check=True,**kwargs)

def py(script,*args,**kwargs):
    run(sys.executable,'-E','-s','-B',script,*args,**kwargs)

def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()

def isolate(binary):
    # Distribute the libraries against which this precise build was linked.
    lines = subprocess.check_output(['otool','-L',binary],text=True).splitlines()
    for dependency in lines[1:]:
        library = dependency.strip().split(' (compatibility')[0]
        if library.startswith(('/usr/lib/', '/System/', '@')):
            continue
        path = Path(library)
        if not path.name.startswith(('libyaml-cpp.', 'libjsoncpp.')):
            raise ValueError(f'Unexpected non-system library {path}')
        local = binary.parent / path.name
        if not local.exists():
            shutil.copyfile(path,local)
            run('install_name_tool','-id','@loader_path/'+path.name,local)
            run('codesign','-f','-s','-',local)
        run('install_name_tool','-change',library,'@loader_path/'+path.name,binary)
    commands=subprocess.check_output(['otool','-l',binary],text=True)
    for prefix in set(re.findall(r'cmd LC_RPATH\s+cmdsize \d+\s+path (.*?) \(offset',commands)):
        if not prefix.startswith(('@loader_path','@executable_path','/usr/lib/','/System/')):
            run('install_name_tool','-delete_rpath',prefix,binary)
    run('codesign','-f','-s','-',binary)

def install_python(target):
    from importlib.metadata import distribution
    import yaml
    base = Path(sys.base_prefix)
    std = 'python%d.%d' % sys.version_info[:2]
    (target/'bin').mkdir(parents=True)
    shutil.copy2(Path(sys.executable).resolve(),target/'bin/python3')
    lib = target/'lib'/std
    shutil.copytree(base/'lib'/std,lib,ignore=shutil.ignore_patterns(
        'site-packages','__pycache__','*.pyc','test','tests','tkinter','idlelib','_tkinter*','turtle*','config-*','ensurepip'))
    (lib/'site-packages').mkdir()
    shutil.copytree(Path(yaml.__file__).parent,lib/'site-packages/yaml',ignore=shutil.ignore_patterns('__pycache__','*.so'))
    shutil.copy2(base/'lib'/std/'LICENSE.txt',target/'LICENSE.txt')
    for name in distribution("PyYAML").files:
        if 'LICENSE' in name.name:
            shutil.copyfile(name.locate(),target/'PyYAML-LICENSE.txt')
    run(target/'bin/python3','-I','-B','-c',
        'import sys,yaml,json,ctypes; assert str(sys.prefix)==sys.argv[1] and yaml.safe_load("v: 3")["v"]==3',target)

def prepare(dest):
    engine=dest/'engine'
    native=engine/'native'
    cases=engine/'cases'
    native.mkdir(parents=True)
    cases.mkdir()
    for folder, names in {
        'mixed': 'eon-multiscale eon-transient eon-cardio0d HREATS-TFBLAB eon-micro eon-outlets',
        'wave-build': 'eon-wave eon-heart eon-periodic eon-track eon-pwdb eon-lesion eon-infer',
        'opt-build': 'eonopt_cli eonopt_windkessel eon-rc-fit',
    }.items():
        for name in names.split():
            binary, = Path(folder).rglob(name)
            shutil.copy2(binary,native/name)
            isolate(native/name)
    shutil.copy2('core/libeon_studio.dylib',dest)
    for name in ('pulse.eon','fork.eon'):
        shutil.copyfile(studio/'examples'/name, dest/name)
    py(liang/'cases.py',cases)
    shutil.copyfile('upstream-cardio0d/examples/liang_biv.json',cases/'liang_biv.json')
    (native/'liang-overlay.json').write_text(json.dumps(digest(),sort_keys=True))
    for folder, names in {
        'upstream-cardio0d/examples/cuff': 'cuff_arm.yaml cuff_wrist.yaml',
        'upstream-cardio1d/examples': 'pairedTree.yaml multiWK.yaml singleTree.yaml pairedMultiWK.yaml',
        'upstream-cardio1d/input/cuff': 'arm.yaml wrist.yaml branch.yaml pressure.txt',
        'wave/examples/alastruey2009': 'arteries.csv loads.csv tree.csv',
        'wave/examples/aramburu2024': 'heart.csv',
    }.items():
        for name in names.split():
            shutil.copyfile(Path(folder)/name, cases/name)
    py(liang/'loop_cases.py',cases,cases)
    with (cases/'q.csv').open('wb') as stream:
        py('wave/examples/alastruey2009/inflow.py',stdout=stream)
    for directory, names in [('wave','stenosis lesion heart periodic tracking'),('upstream-cardio0d','cuff'),
                             ('upstream-cardio1d','cuff junction-riemann microcirculation')]:
        for name in names.split():
            shutil.copyfile(Path(directory)/'docs'/(name+'.md'), cases/(directory+'-'+name+'.md'))
    for source in [liang/'oscillations.py', 'coupling/tools/multiscale_graph.py', 'opt/tools/calibration.py',
                   'upstream-cardio1d/scripts/cuff_response.py',pack/'modules.json',pack/'lab.py']:
        shutil.copyfile(source, native/Path(source).name)
    stage_profiles(Path('opt'), native)
    for version in range(18,11,-1):
        if compiler_path := shutil.which('g++-'+str(version)):
            os.environ.setdefault("EON_REFLECT_CXX",compiler_path)
            break
    stage(Path('upstream-cardio0d'),engine)
    compiler(native/'multiscale_graph.py')
    run('node',pack/'native_trees.mjs',engine)
    py(pack/'native_models.py',engine)
    shutil.copyfile(engine/'gui/static/multiscale-catalog.json',dest/'catalog.json')
    for file in engine.rglob('*'):
        if file.is_file() and (file.name=='serve.py' or file.suffix in {'.html','.js','.mjs','.css','.pyc'}):
            file.unlink()
    install_python(engine/'python')
    for lib in ['yaml-cpp','jsoncpp','nlohmann-json']:
        root=Path(os.getenv("HOMEBREW_PREFIX","/opt/homebrew"))/"opt"/lib
        for path in root.glob('LICENSE*'):
            if path.is_file(): shutil.copyfile(path,cases/(lib+'-'+path.name))
    for repo in ('wave','opt','upstream-cardio1d','upstream-cardio0d','coupling'):
        for f in Path(repo).glob('LICENSE*'):
            if f.is_file(): shutil.copyfile(f,cases/(repo+'-'+f.name))
    files={str(p.relative_to(engine)):sha(p) for p in sorted(engine.rglob('*')) if p.is_file()}
    (engine/'files.json').write_text(json.dumps(files,indent=2))
    print(len(files),'engine files',len(json.loads((engine/'native-models.json').read_text())['examples']),'0D models',
          len(json.loads((engine/'native-trees.json').read_text())['trees']),'vascular networks')
    run(native/'eon-multiscale','--studio-variable-version')

if __name__=='__main__':
    with tempfile.TemporaryDirectory(dir=Path.cwd(),prefix='staged-') as tmp:
        dest=Path(tmp)/'cardio'
        prepare(dest)
        final=Path('runtime')
        final.mkdir(exist_ok=True)
        for file in dest.iterdir():
            current=final/file.name
            if current.exists():
                current.rename(Path(tmp)/file.name)
            file.rename(current)
