"""Recreate Studio's patched solver trees from the locked Git objects, off-line."""
from pathlib import Path
import hashlib, json, shutil, subprocess, sys, tempfile

workspace, studio = map(Path, sys.argv[1:])
pins = studio / 'packaging/modules.json'
sources = dict(EONCardio0D='upstream-cardio0d', EONCardio1D='upstream-cardio1d',
               EONCardioCoupling='coupling', EONOpt='opt', EONWaveAnalysis='wave')
recipes = [studio / 'native/liang/install.py',
           *(studio / 'packaging' / (name + '.py') for name in ('zero_boundaries', 'mixed_boundaries', 'smalltree'))]
files = [Path(__file__), pins, *recipes, *sorted((studio / 'native/liang').glob('*.patch')),
         studio / 'packaging/regulated_domains.py', *sorted((studio / 'native/regulation').glob('*.hpp')),
         *sorted((studio / 'native').glob('studio_*.hpp')),
         *sorted((studio / 'native/smalltree').glob('*.*')), studio / 'native/liang/liang.hpp']
stamp = hashlib.sha256(b''.join(f.read_bytes() for f in files if f.is_file())).hexdigest()
receipt = Path('.cardio-source')
if receipt.exists() and receipt.read_text() == stamp and all(Path(d).is_dir() for d in sources.values()):
    sys.exit(0)
with tempfile.TemporaryDirectory(dir='.',prefix='src-') as temp:
    temp = Path(temp).absolute()
    def run(*args):
        subprocess.run(args,cwd=temp, check=True)
    for repo, folder in sources.items():
        revision = json.loads(pins.read_text())[repo]
        run('git','clone','--quiet','--local','--no-checkout',workspace/repo,folder)
        run('git','-C',folder,'checkout','--quiet','--detach',revision)
    zero, one, coupling, *_ = sources.values()
    for script, args in zip(recipes, [(zero,one,coupling), (zero,), (coupling,one), (one,coupling)]):
        run(sys.executable,'-B',script,*args)
    for folder in sources.values():
        dest = Path(folder)
        if dest.exists():
            if not receipt.exists() or dest.is_symlink():
                raise ValueError(f'Unmanaged staging folder {dest}')
            dest.rename(temp/('old-'+folder))
        (temp/folder).rename(dest)
    receipt.write_text(stamp)
