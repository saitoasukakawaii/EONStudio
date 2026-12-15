"""Exercise the exported ABI and compile real Studio documents with the pinned upstream."""
import copy
import ctypes
import json
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[1]
lib = ctypes.CDLL(str(Path(sys.argv[1]).resolve()))
validate = lib.eon_validate_v2
validate.argtypes = [ctypes.c_char_p, ctypes.c_size_t, ctypes.c_char_p, ctypes.c_int]
validate.restype = ctypes.c_char_p
compiler = Path(sys.argv[2]).resolve() / 'tools/multiscale_graph.py'
catalog = (root / 'native/catalog.json').read_bytes()
assert json.loads(catalog) == json.loads(subprocess.check_output([sys.executable, compiler, '--catalog']))


def check(data, expected, strict=True):
    if not isinstance(data, bytes):
        data = json.dumps(data).encode()
    result = validate(data, len(data), catalog, strict)
    assert (result is None) == expected, (result, data[:80])


for path in sorted((root/'examples').glob('*.eon')):
    check(path.read_bytes(), True)
    with tempfile.TemporaryDirectory() as folder:
        output = Path(folder)/'manifest.json'
        subprocess.run([sys.executable, compiler, path, '--out', output], check=True)
        manifest = json.loads(output.read_text())
        assert manifest['junctions'] and len(manifest['domains']) >= 2

for name in ('artery','bifurcation','closed_loop','periodic_closed_loop','direct_storage','two_beat_closed_loop'):
    check((compiler.parents[1]/'examples/multiscale'/f'{name}.eon').read_bytes(), True)

graph = json.loads((root/'examples/pulse.eon').read_bytes())
check(b'{"version":2,"version":2,"nodes":[],"edges":[]}', False, False)
check(b'['*100+b']'*100, False)
check(b'x'*1048577, False)
for edit in [
    lambda g: g.update(version=1),
    lambda g: g['settings'].update(periodic=False),
    lambda g: g['settings'].update(macro_dt_s=0),
    lambda g: g['settings'].update(cfl=1.01),
    lambda g: g['nodes'][0].update(id='outlet'),
    lambda g: g['edges'][0]['a'].update(port='invalid'),
    lambda g: g['nodes'][2]['params'].update(M=2.5),
    lambda g: g['nodes'][2]['params'].update(R0=-1),
    lambda g: g['edges'].append(dict(a=g['edges'][0]['b'], b=g['edges'][0]['a'])),
    lambda g: g['nodes'][2].update(type='Network1D'),
]:
    doc = copy.deepcopy(graph)
    edit(doc)
    check(doc, False, False)
graph['edges'].pop()
check(graph, True, False)
check(graph, False)
print('Native contract, catalog and upstream compiler checks passed')

# Exercise both sides of each inclusive bound, with sparse settings.
bounds = {
    'periodic': {'phases': (2, 512), 'max_cycles': (1, 200), 'consecutive': (1, 20),
                 'relative': (0., .1)},
    'coupling': {'abs_flow_tol_m3_s': (1e-16, 1e-6), 'rel_flow_tol': (0., .01),
                 'max_iterations': (1, 100), 'max_backtracks': (1, 32),
                 'gmres_restart': (1, 128), 'gmres_max_iterations': (1, 2000),
                 'gmres_relative_tol': (1e-14, .01)}
}
sample = json.loads((root/'examples/pulse.eon').read_bytes())
for group, ranges in bounds.items():
    for key, (low, high) in ranges.items():
        for value in [low, high]:
            check(dict(sample, settings={group: {key: value}}), True)
        for value in [low-1, high+1, True, None, '1'] + ([2.5] if isinstance(low, int) else []):
            check(dict(sample, settings={group: {key: value}}), False, False)
    for invalid in [[], None, {'typo': 1}]:
        check(dict(sample, settings={group: invalid}), False, False)
for key in ['pressure_abs_pa', 'flow_abs_m3_s', 'volume_abs_m3', 'area_abs_m2']:
    for value in [False, 0, -1, '1']:
        check(dict(sample, settings={'periodic': {key: value}}), False)
check(dict(sample, settings={'coupling': {'linear_solver': 'gmres'}}), False)
for solver in ['dense', 'sparse_gmres']:
    settings = {'periodic': {'phases': 16, 'max_cycles': 2, 'relative': 0.0},
                'coupling': {'linear_solver': solver, 'gmres_restart': 12, 'rel_flow_tol': 0.0}}
    candidate = dict(sample, settings=settings)
    check(candidate, True)
    with tempfile.TemporaryDirectory() as folder:
        source, target = Path(folder)/'edited.eon', Path(folder)/'manifest.json'
        source.write_text(json.dumps(candidate))
        subprocess.run([sys.executable, compiler, source, '--out', target], check=True)
        compiled = json.loads(target.read_text())['settings']
        assert compiled['coupling'] == settings['coupling']
        assert all(compiled['periodic'][k] == v for k, v in settings['periodic'].items())
print('Periodic and coupling settings passed')
