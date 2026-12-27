"""Extend the staged solver with pinned, independently runnable native modules."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import os

sys.path.insert(0, str(Path('staging/tools/windows').resolve()))
from stage_native_candidate import dependency_closure, sha

prefix = Path(sys.argv[1])
native = Path('mixed-payload')
cases = Path('module-data')
cases.mkdir()
subprocess.run([sys.executable, '-B', 'native/liang/cases.py', str(cases)], check=True)
shutil.copyfile('upstream-cardio0d/examples/liang_biv.json',cases/'liang_biv.json')
sys.path.insert(0, str(Path('native/liang').resolve()))
from install import digest as liang_digest
(native/'liang-overlay.json').write_text(json.dumps(liang_digest(),sort_keys=True))
shutil.copyfile('native/liang/oscillations.py',native/'oscillations.py')
sources = dict(EONCardio0D='upstream-cardio0d', EONCardio1D='upstream-cardio1d',
               EONCardioCoupling='coupling', EONOpt='opt', EONWaveAnalysis='wave', EONMesh='mesh-source')
pins = json.loads(Path('packaging/modules.json').read_text())
for name, directory in sources.items():
    actual = subprocess.check_output(['git', '-C', directory, 'rev-parse', 'HEAD'], text=True).strip()
    if actual != pins[name]:
        raise ValueError(f'{name} revision mismatch')
executables = {
    'build-mixed-win': ['eon-transient', 'eon-cardio0d', 'HREATS-TFBLAB', 'eon-micro', 'eon-outlets'],
    'wave-build': ['eon-wave', 'eon-heart', 'eon-periodic', 'eon-track', 'eon-pwdb', 'eon-lesion', 'eon-infer'],
    'opt-build': ['eonopt_cli', 'eonopt_windkessel', 'eon-rc-fit'],
}
for folder, names in executables.items():
    for name in names:
        binary, = list(Path(folder).rglob(name + '.exe'))
        deps, _ = dependency_closure(binary, prefix, Path(os.environ['SystemRoot'])/'System32', prefix/'objdump.exe')
        for source in [binary, *deps]:
            target = native/source.name
            if target.exists() and sha(target) != sha(source):
                raise ValueError('DLL collision ' + source.name)
            shutil.copyfile(source, target)
for file in native.iterdir():
    if file.suffix.lower() not in (".exe", ".dll"):
        continue
    binary = file.read_bytes().lower()
    for marker in (b"fftw3", b"libquadmath", b"libgfortran", b"_gfortran_", b"quadmath_snprintf", b"impedance_driver_"):
        if marker in binary or marker in file.name.lower().encode():
            raise ValueError(f"Legacy numerical runtime in {file.name}: {marker!r}")
for folder, names in {
    'upstream-cardio0d/examples/cuff': ['cuff_arm.yaml', 'cuff_wrist.yaml'],
    'upstream-cardio1d/examples': ['pairedTree.yaml', 'multiWK.yaml', 'singleTree.yaml', 'pairedMultiWK.yaml'],
    'upstream-cardio1d/input/cuff': ['arm.yaml', 'wrist.yaml', 'branch.yaml', 'pressure.txt'],
    'wave/examples/alastruey2009': ['arteries.csv', 'loads.csv', 'tree.csv'],
    'wave/examples/aramburu2024': ['heart.csv'],
}.items():
    for name in names:
        shutil.copyfile(Path(folder)/name, cases/name)
subprocess.run([sys.executable, '-B', 'native/liang/loop_cases.py', str(cases),str(cases)], check=True)
for name in ("loop_fig7c.json", "fig7c.csv", "fig5.csv", "fig5_inflow.txt"):
    shutil.copyfile(Path("native/liang")/name, cases/name)
shutil.copyfile("native/liang/hold_report.py", native/"hold_report.py")
shutil.copyfile("native/liang/reflection_report.py", native/"reflection_report.py")
with (cases/'q.csv').open('wb') as out:
    subprocess.run([sys.executable, '-B', 'wave/examples/alastruey2009/inflow.py'], stdout=out, check=True)
for directory, name in [('wave','stenosis'), ('wave','lesion'), ('wave','heart'), ('wave','periodic'), ('wave','tracking'),
                        ('upstream-cardio0d','cuff'), ('upstream-cardio1d','cuff'),
                        ('upstream-cardio1d','junction-riemann'), ('upstream-cardio1d','microcirculation')]:
    shutil.copyfile(Path(directory)/'docs'/(name+'.md'), cases/(directory+'-'+name+'.md'))
for license_file in Path('build-mixed-win/cardio0d/licenses').glob('*.txt'):
    shutil.copyfile(license_file, cases/license_file.name)
shutil.copyfile('opt/tools/calibration.py', native/'calibration.py')
from stage_editors import stage_profiles
stage_profiles(Path('opt'), native)
shutil.copyfile('upstream-cardio1d/scripts/cuff_response.py', native/'cuff_response.py')
shutil.copyfile('packaging/modules.json', native/'modules.json')
shutil.copyfile('packaging/lab.py', native/'lab.py')
(native/'SHA256SUMS').write_text(''.join(sha(p)+'  '+p.name+'\n' for p in sorted(native.iterdir())
                                      if p.name != 'SHA256SUMS'), encoding='ascii')
