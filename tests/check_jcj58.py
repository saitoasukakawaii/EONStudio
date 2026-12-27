"""JCJ58 12-beat verification. Supply five solve folders, or --solve EXE INPUT NEW_DIR."""
import argparse
import csv
import json
import math
from pathlib import Path
import subprocess


def load(path):
    return json.loads(Path(path).read_bytes())


def modified(body, split, scale):
    doc = json.loads(json.dumps(body))
    if split:
        doc['maxDt'] = .005/split
    for v in doc['config']['network']:
        v['M'] = max(2, round(v['M']*scale))
    return doc


LEVELS = [('base',0,1), ('middle',24,1), ('half',32,1), ('coarse',32,.5), ('fine',32,2)]


def rerun(exe, source, root):
    exe = Path(exe).resolve()
    body = load(source)
    paths = []
    for name, split, scale in LEVELS:
        folder = Path(root)/name
        folder.mkdir(parents=True,exist_ok=False)
        (folder/'waves.json').write_text(json.dumps(modified(body,split,scale)),encoding='utf-8')
        with (folder/'solver.log').open('wb') as log:
            subprocess.run([exe],cwd=folder,check=True,stdout=log,stderr=subprocess.STDOUT)
        paths.append(folder)
    return paths


def relative(a,b):
    if not any(b):
        raise ValueError('inactive port')
    return math.sqrt(math.fsum((x-y)**2 for x,y in zip(a,b))/math.fsum(y*y for y in b))


def worst(a,b):
    if a.keys()!=b.keys():
        raise ValueError('port mismatch')
    result = {}
    for unit in ('Pa','m3_s','m_s'):
        error, name = max((relative(a[k],v),k) for k,v in b.items() if k.endswith('_'+unit))
        result[unit] = dict(relative=error,port=name)
    return result


def study(paths):
    if len(paths)!=5:
        raise ValueError('need base, middle, half, coarse and fine')
    base = load(paths[0]/'waves.json')
    if (base['duration']!=12 or base['steps']!=2400 or 'maxDt' in base or
            len(base['config']['network'])!=58 or sum(w['kind']=='singleTree' for w in base['waves'])!=28):
        raise ValueError('expected 12-beat JCJ58 preset')
    runs, last = {}, {}
    for (name, split, scale),folder in zip(LEVELS,paths):
        doc = load(folder/'waves.json')
        if doc!=modified(base,split,scale):
            raise ValueError('changed inputs in '+name)
        with (folder/'ports.csv').open(newline='') as f:
            reader = csv.DictReader(f)
            table = [{k:float(v) for k,v in row.items()} for row in reader]
        if len(table)!=2400 or len(table[0])!=90 or any(
                abs(row['start_s']-i/200)>1e-10 or abs(row['end_s']-(i+1)/200)>1e-10
                or not all(map(math.isfinite,row.values())) for i,row in enumerate(table)):
            raise ValueError('invalid output grid in '+name)
        beats = []
        previous = None
        for i in range(0,len(table),200):
            signals = {k:[r[k] for r in table[i:i+200]] for k in table[0] if k.startswith('n')}
            change = worst(previous,signals) if previous else None
            p = [x/133.322387415 for x in signals['n1_Pa']]
            beats.append(dict(beat=i//200+1,mean_mmhg=math.fsum(p)/200,min_mmhg=min(p),max_mmhg=max(p),
                              worst=change))
            previous = signals
        stable = all(z['relative']<=1e-3 for b in beats[-3:] for z in b['worst'].values())
        runs[name] = dict(cells=sum(v['M'] for v in doc['config']['network']), max_dt_s=doc.get('maxDt'),
                          stable_three=stable, max_residual_m3=max(abs(r['volume_residual_m3']) for r in table),
                          beats=beats)
        last[name] = previous
    time = [worst(last['base'],last['middle']),worst(last['middle'],last['half'])]
    space = [worst(last['coarse'],last['half']),worst(last['half'],last['fine'])]
    return dict(runs=runs,time=time,space=space)


if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--solve',nargs=3,metavar=('EXE','INPUT','NEW_DIR'))
    parser.add_argument('folders',nargs='*',type=Path)
    args = parser.parse_args()
    data = study(rerun(*args.solve) if args.solve else args.folders)
    print(json.dumps(data,indent=2,allow_nan=False))
    if not all(run['stable_three'] for run in data['runs'].values()):
        raise SystemExit('periodic convergence failed')
    for axis in ('time','space'):
        a,b = data[axis]
        if any(b[k]['relative'] >= a[k]['relative'] for k in a):
            raise SystemExit('maximum port difference did not decrease in '+axis)
