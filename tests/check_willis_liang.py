"""Audit solved cases. Run in the source tree with the extracted evidence folder."""
import argparse
import csv
import json
import math
from pathlib import Path
import runpy

ROOT = Path(__file__).resolve().parents[1]
NODES = [28,27,24,23,30,29]
ARTERIES = ['RACA','LACA','RMCA','LMCA','RPCA','LPCA']
LEVELS = {'h100':(2,10000), 'h50':(2,20000), 'h25':(2,40000), 'm4':(4,20000), 'm1':(1,20000)}
CYCLIC = .001
MEAN_FLOW = .05
HELD_OUT = 5.0


def load(path):
    return json.loads(path.read_bytes())


def differences(a,b):
    if a.keys()!=b.keys():
        raise ValueError('unmatched probes')
    result = {}
    for key,y in b.items():
        x = a[key]
        den = math.fsum(v*v for v in y)
        if not den or len(x)!=len(y):
            raise ValueError('missing or inactive channel '+key)
        result[key] = math.sqrt(math.fsum((v-w)**2 for v,w in zip(x,y))/den)
    return result


def verify_variant(base, cfg, variant, width=.005, minimum=2, split=None):
    if len(base['config']['network'])!=33 or base['steps']!=2000 or base['duration']!=10:
        raise ValueError('expected 10-beat Willis33')
    model = json.loads(json.dumps(base))
    net = []
    for i,v in enumerate(model['config']['network'],1):
        if not v['label'].startswith(f'V{i}_'):
            raise ValueError('unexpected Willis numbering')
        if i in variant['Remove']:
            continue
        if i in variant['Reverse']:
            if v['Rp']!=v['Rd']:
                raise ValueError('unexpected taper')
            v['sn'],v['tn'] = v['tn'],v['sn']
        v['M'] = max(minimum, math.ceil(v['L']/width))
        net.append(v)
    model['config']['network'] = net
    if split:
        model['maxDt'] = .005/split
    if model!=cfg:
        raise ValueError('uncontrolled input change in '+variant['Id'])


def willis(folder, ref):
    with (folder/'ports.csv').open(newline='') as f:
        table = [{k:float(v) for k,v in row.items()} for row in csv.DictReader(f)]
    if len(table)!=2000 or any(abs(row['start_s']-i/200)>1e-10 or
        abs(row['end_s']-(i+1)/200)>1e-10 or not all(map(math.isfinite,row.values()))
        for i,row in enumerate(table)):
        raise ValueError('invalid pressure or flow history')
    keys = [k for k in table[0] if k.startswith('n')]
    if len(keys)!=36:
        raise ValueError('expected 12 ports with P/Q/U')
    changes, last = [], None
    for i in range(0,len(table),200):
        current = {k:[row[k] for row in table[i:i+200]] for k in keys}
        if last:
            changes.append(max(differences(last,current).values()))
        last = current
    means = [math.fsum(last[f'n{n}_m3_s'])*1e6/200 for n in NODES]
    if len(ref)!=6:
        raise ValueError('expected six efferent reference flows')
    errors = [m/t-1 for m,t in zip(means,ref)]
    return dict(mean_ml_s=dict(zip(ARTERIES,means)),relative=dict(zip(ARTERIES,errors)),
                volume_residual_m3=max(abs(row['volume_residual_m3']) for row in table),
                max_change=changes,stable_three=max(changes[-3:])<=CYCLIC,
                within_flow_limit=max(map(abs,errors))<=MEAN_FLOW),last


def audit(folder):
    rows = load(ROOT/'windows/Willis33.json')
    base = load(folder/'Willis/complete/waves.json')
    if len(rows)!=11 or len({r['Id'] for r in rows})!=11:
        raise ValueError('missing Willis cases')
    data, last = {}, {}
    for v in rows:
        name = v['Id']
        path = folder/'Willis'/name
        verify_variant(base,load(path/'waves.json'),v)
        data[name],last[name] = willis(path,v['MeanMlS'])
    for name,settings in [('dt2',(.005,2,208)),('dt3',(.005,2,250)),
                          ('coarse',(.010,2,250)),('fine',(.0025,3,250))]:
        path = folder/'Willis'/name
        verify_variant(base,load(path/'waves.json'),rows[0],*settings)
        data[name],last[name] = willis(path,rows[0]['MeanMlS'])
    checks = {a+'-'+b:differences(last[a],last[b]) for a,b in
              [('complete','dt2'), ('dt2','dt3'), ('coarse','dt3'), ('dt3','fine')]}
    tools = runpy.run_path(str(ROOT/'native/liang/reflection_report.py'))
    ref = tools['read'](ROOT/'native/liang/fig5.csv')
    study, grid = {}, {}
    for arm in ('open','closed'):
        history = {}
        study[arm] = {}
        for key,(spacing,steps) in LEVELS.items():
            path = folder/'Liang'/key/arm
            inp = 'liang_'+arm+'.yaml'
            expected = tools['model'](folder/'Liang'/inp,spacing,steps)
            if load(path/inp)!=expected or (path/'liang_flow.txt').read_bytes().splitlines()!=(
                    ROOT/'native/liang/fig5_inflow.txt').read_bytes().splitlines():
                raise ValueError('inconsistent arm protocol')
            study[arm][key],history[key] = tools['measure'](
                path/('results_'+arm)/'reflection.csv',arm,ref,steps)
        grid[arm] = {a+'-'+b:differences(history[a],history[b]) for a,b in
                     [('h100','h50'),('h50','h25'),('m4','h50'),('h50','m1')]}
    return dict(willis=data,willis_differences=checks,liang=study,liang_differences=grid)


if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('evidence',type=Path)
    result = audit(parser.parse_args().evidence)
    print(json.dumps(result,indent=2,allow_nan=False))
    if not all(v['stable_three'] and v['within_flow_limit'] for v in result['willis'].values()):
        raise SystemExit('Willis flow or periodicity failed')
    if not all(v['stable_three'] for cases in result['liang'].values() for v in cases.values()):
        raise SystemExit('arm periodicity failed')
    if any(v['nrmse_pct']>HELD_OUT for v in result['liang']['closed'].values()):
        raise SystemExit('held-out closed-arm pressure mismatch')
    for group in [result['willis_differences'],*result['liang_differences'].values()]:
        t1,t2,x1,x2 = (max(v.values()) for v in group.values())
        if not (t2<t1 and x2<x1):
            raise SystemExit('refinement did not reduce the largest difference')
