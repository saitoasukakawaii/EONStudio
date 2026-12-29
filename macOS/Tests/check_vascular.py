"""Cross the actual, isolated CTA → C# graph boundary. Only deterministic phantoms."""
import hashlib
import json
import math
from pathlib import Path
import subprocess
import sys
import tempfile

runtime, branch, dual = (Path(p).resolve() for p in sys.argv[1:4])
host = runtime / 'dotnet/dotnet'
sys.path.insert(0,str(runtime/'modules/lib'))
import numpy as np


def worker(name, *, refuse=False, **params):
    folder = root / name
    folder.mkdir()
    (folder/'request.json').write_text(json.dumps(params), encoding='utf-8')
    task = subprocess.run([sys.executable, '-I', '-B', '-X', 'utf8', runtime/'SuiteWorker.py'],
                          cwd=folder, capture_output=True, text=True, timeout=150)
    if refuse:
        assert task.returncode and task.stderr and 'Traceback' not in task.stderr, task
        assert not any((folder/f).exists() for f in ('tree1d.json', 'study.json', 'result.eonview', 'strip.json'))
        print('PASS refused', name, task.stderr.strip()[:95], flush=True)
    else:
        assert not task.returncode, task.stderr
    return folder


def engine(action, *, refuse=False, **params):
    task = subprocess.run([host, runtime/'Cardio.dll'], text=True, capture_output=True, timeout=180,
                          input=json.dumps(dict(action=action, root=str(root), **params))+'\n')
    assert task.stdout, task.stderr
    msg = json.loads(task.stdout.splitlines()[-1])
    if refuse:
        assert task.returncode and msg['failure']
        return
    assert not task.returncode, msg.get('failure')
    return msg['result']


def read(file):
    return json.loads(file.read_bytes())


def verify_cpr(folder, which):
    """Check rotated acquisition coordinates without relying on the CPR code for the reference."""
    record = read(folder/'study.json')
    rows = record['branches'][which-1]['sections']
    meta = record['spatial']
    volume = np.fromfile(folder/'volume.bin', dtype='u1').reshape(2, *record['shape'])
    digest = hashlib.sha256((folder/'study.json').read_bytes()).hexdigest()
    request = dict(module='branch_cpr', source=str(folder), studyDigest=digest, branch=which)
    def run(mode, thickness):
        out = worker(folder.name+'-'+mode, projection=mode, thickness=thickness, **request)
        doc = read(out/'strip.json')
        assert doc['study']==digest and doc['projection']==mode and doc['thickness']==thickness
        assert doc['sections']==[s['id'] for s in rows] and doc['length']==rows[-1]['s']
        assert doc['angles']==[0,45,90,135] and doc['sampling']=='display-gray8' and not doc['affine']
        assert doc['overlayAt']==('peak' if mode in ('mip','minip') else 'center')
        assert doc['hash']==hashlib.sha256((out/'strip.bin').read_bytes()).hexdigest()
        return np.fromfile(out/'strip.bin', dtype='u1').reshape(4,129,1025,2)
    plane = run('single',0)
    for i in (0, -1):
        p = np.linalg.solve(np.array(meta['direction']) @ np.diag(meta['spacing']),
                            np.array(rows[i]['point'])-meta['origin'])
        lo = np.floor(np.clip(p,0,np.array(record['shape'])-1)).astype(int)
        hi = np.minimum(lo+1,np.array(record['shape'])-1)
        frac = p-lo
        gray = 0
        for delta in np.ndindex(2,2,2):
            key = tuple(np.where(delta,hi,lo))
            gray += volume[0][key]*np.prod(np.where(delta,frac,1-frac))
        assert np.all(np.abs(plane[:,64,i,0].astype(float)-gray)<=.500001)
        assert np.all(plane[:,64,i,1]==volume[1][tuple(np.floor(p+.5).astype(int))])
    if record['dual']:
        assert {1,2}<=set(np.unique(plane[...,1]))
        low, avg, high = run('minip',4),run('mean',4),run('mip',4)
        ok = plane[...,1]!=255
        assert np.all(low[...,0][ok] <= plane[...,0][ok]) and np.all(plane[...,0][ok] <= high[...,0][ok])
        assert np.all(low[...,0][ok] <= avg[...,0][ok]) and np.all(avg[...,0][ok] <= high[...,0][ok])
        assert np.array_equal(avg[...,1][ok],plane[...,1][ok])
        worker('cpr-stale',refuse=True,projection='single',thickness=0,**dict(request,studyDigest='0'*64))
        worker('cpr-range',refuse=True,projection='mip',thickness=32,**request)
    print('PASS',folder.name,'four CPR angles, LPS endpoint gray and label, dual',record['dual'],flush=True)


def exercise(folder, kind):
    meta = read(folder/'tree1d.json')
    assert meta['review_required'] and meta['geometry_units']=='mm' and meta['solver_units']=='m'
    assert all(0 < row[k] < 0.1 for row in meta['segments'] for k in ('L', 'Rp', 'Rd'))
    graph = engine('ctaTree', folder=str(folder))
    state = graph['state']
    assert graph['route']=='tree' and engine('validate', state=state)['route']=='tree'
    project = str(root/f'{kind} 测试.eon')
    engine('save', state=state, path=project)
    assert engine('open', path=project)['state']==state
    run = engine('run', state=state, title=kind)
    assert len(run['traces'])>=len(meta['ports'])
    assert all(t['count'] and math.isfinite(t['mean']) for t in run['traces'])
    replay = engine('replay', folder=run['folder'])
    assert replay['output']==run and replay['workspace']['state']==state
    print('PASS', kind, len(meta['segments']), 'segments', len(meta['ports']),
          'ends', len(run['traces']), 'traces and replay', flush=True)
    return meta, state


with tempfile.TemporaryDirectory(prefix='CTA 复核 ') as tmp:
    root = Path(tmp)
    verify_cpr(branch/'review', 2)
    verify_cpr(dual/'dicom-review', 1)
    y, _ = exercise(branch/'model', 'bifurcation')
    assert len(y['ports'])==3 and set(y['edits'])=={'3'} and y['tetrahedra']>0
    # An area edit changes both adjacent end radii. Length remains in metres.
    original = read(branch/'review/study.json')['branches'][0]['sections']
    edited = math.sqrt(original[3]['area']/math.pi)*1.04e-3
    assert math.isclose(y['segments'][2]['Rd'], edited, rel_tol=1e-8)
    assert math.isclose(y['segments'][3]['Rp'], edited, rel_tol=1e-8)
    assert math.isclose(y['segments'][2]['L'], (original[3]['s']-original[2]['s'])/1000)
    d, _ = exercise(dual/'model', 'dual')
    assert d['cycles']==2 and d['approved']==[1,2] and d['tetrahedra']>0
    assert d['study_sha256']==hashlib.sha256((dual/'move/study.json').read_bytes()).hexdigest()
    data = worker('blind', module='image', source='', dual=True, loop_example=True,
                  blind_example=True, low=180, high=900, sigma=.22, seed='0,0,39.2', false_seed='12.6,0,39.2')
    study = worker('extract', module='sections', source=str(data), dual=True, closing=0, interval=3, spur=2)
    s = read(study/'study.json')
    ends = [n for n in s['nodes'] if n['degree']==1]
    assert len(ends)==3 and len(s['contacts'])==1
    closed = max(ends, key=lambda n:n['point'][0])['id']
    entrance = min(ends, key=lambda n:n['point'][2])['id']
    digest = hashlib.sha256((study/'study.json').read_bytes()).hexdigest()
    params = dict(module='reconstruct', source=str(study), inlet=entrance, edits={}, mesh=True,
                  step=1., approved=[1], blind=[closed], studyDigest=digest)
    model = worker('blind-export', **params)
    tree, state = exercise(model, 'blind')
    assert [p['node'] for p in tree['ports'] if p['closed']]==[closed]
    assert next(p for p in tree['ports'] if p['closed'])['tag']==3
    assert 'm³/s' in json.dumps(state, ensure_ascii=False)
    worker('unconfirmed', refuse=True, **dict(params, approved=[]))
    worker('mismatched-frame', refuse=True, **dict(params, studyDigest='0'*64))
    worker('bad-radii', refuse=True, **dict(params, edits={'3':[-1]*24}))
    worker('no-exit', refuse=True, **dict(params, blind=[n['id'] for n in ends if n['id']!=entrance]))
    worker('move-outside', refuse=True, module='move_center', source=str(study), studyDigest=digest,
           section=1, point=[500.,0.,0.])
    # Check the same model without a reference mesh and with reversed flow orientation.
    downstream = next(n['id'] for n in ends if n['id'] not in (closed, entrance))
    reverse = worker('reverse', **dict(params, mesh=False, inlet=downstream))
    assert not (reverse/'eonmesh.json').exists()
    assert read(reverse/'tree1d.json')['inlet']==downstream
    engine('ctaTree', folder=str(reverse))
    tree['solver_units']='mm'
    (model/'tree1d.json').write_text(json.dumps(tree))
    engine('ctaTree', folder=str(model), refuse=True)
    # Keep a valid study digest but change the backing grayscale stack.
    p = study/'sections.bin'
    p.write_bytes(bytes(p.stat().st_size))
    worker('altered-pixels', refuse=True, **params)
    print('PASS dual approvals, blind port, reversal, geometry, units and binary integrity')
