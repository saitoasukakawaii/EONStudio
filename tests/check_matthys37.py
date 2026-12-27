"""Audit the 37-artery elastic model, including the separate nominal-pump controls."""
import argparse
import csv
import json
import math
from pathlib import Path

# Matthys et al., J Biomech 2007, section 2 and equation 5 (Pa s/m³).
TOTAL_R = 2.37e8
PARALLEL_R = 2.25e8
MMHG = 133.322387415
LEVELS = ('measured','middle','short','coarse','fine')
CONTROLS = ('nominal','nominal16','sourcePd','backPressure')


def read(path):
    return json.loads(path.read_bytes())


def errors(a,b):
    if set(a)!=set(b):
        raise ValueError('inconsistent signals')
    return {k:math.sqrt(math.fsum((x-y)**2 for x,y in zip(a[k],v))/math.fsum(y*y for y in v))
            for k,v in b.items()}


def check_model(doc,base,nominal,key):
    if key in LEVELS:
        reference = json.loads(json.dumps(base))
        if key!='measured':
            reference['maxDt'] = (.827/200)/(150 if key=='middle' else 200)
        if key in ('coarse','fine'):
            for vessel in reference['config']['network']:
                vessel['M'] = max(2,round(vessel['M']*(2/3 if key=='coarse' else 1.5)))
        if doc!=reference:
            raise ValueError('unexpected refinement input '+key)
    else:
        reference = json.loads(json.dumps(nominal))
        if key=='sourcePd':
            for vessel in reference['config']['network']:
                vessel['Pd'] = 0
        if key=='backPressure':
            for w in reference['waves'][1:]:
                w['params']['Pout'] = 3.2*MMHG
        if key=='nominal16':
            reference.update(duration=16*nominal['duration']/12,steps=3200)
            old,new = nominal['waves'][0]['samples'],doc['waves'][0]['samples']
            if len(new)<len(old) or any(abs(t-u)>1e-10 or abs(y-z)>1e-14
                                        for (t,y),(u,z) in zip(old,new)):
                raise ValueError('nominal inlet changed in first twelve beats')
            reference['waves'][0]['samples'] = doc['waves'][0]['samples']
        if doc!=reference:
            raise ValueError('unexpected control input '+key)
    if doc['config']['network'][23]['L']!=.12:
        raise ValueError('review left renal length')
    waves = doc['waves'][0]['samples']
    beats = doc['steps']//200
    period = doc['config']['solver']['Period']
    n = (len(waves)-1)//beats
    if len(waves)!=n*beats+1 or abs(doc['duration']-period*beats)>1e-10:
        raise ValueError('invalid input duration')
    for i,(t,y) in enumerate(waves):
        x,z = waves[i%n]
        if abs(t-x-period*(i//n))>1e-10 or abs(y-z)>1e-14:
            raise ValueError('inlet is not periodic')


def evaluate(folder,doc):
    outlets = doc['waves'][1:]
    p0 = outlets[0]['params']['Pout']
    if len(outlets)!=16 or not all(w['kind']=='R' and w['params']['Pout']==p0 for w in outlets):
        raise ValueError('expected 16 pure resistances with a common back pressure')
    parallel = 1/math.fsum(1/w['params']['R'] for w in outlets)
    count = doc['steps']
    h = doc['duration']/count
    with (folder/'ports.csv').open(newline='') as f:
        table = [{k:float(v) for k,v in r.items()} for r in csv.DictReader(f)]
    if len(table)!=count or any(abs(r['start_s']-i*h)>1e-9 or abs(r['end_s']-(i+1)*h)>1e-9 or
            not all(map(math.isfinite,r.values())) for i,r in enumerate(table)):
        raise ValueError('incomplete history')
    columns = [k for k in table[0] if k.startswith('n')]
    if len(columns)!=51:
        raise ValueError('expected all 17 port traces')
    beats = []
    previous = None
    for i in range(0,count,200):
        data = {k:[r[k] for r in table[i:i+200]] for k in columns}
        p = math.fsum(data['n1_Pa'])/200
        q = math.fsum(data['n1_m3_s'])/200
        flow_out = math.fsum(math.fsum(data[f"n{w['node']}_m3_s"]) for w in outlets)/200
        R = (p-p0)/q
        beats.append(dict(beat=i//200+1,inlet_ml_s=q*1e6,outlet_ml_s=flow_out*1e6,
                          stroke_ml=q*h*200e6,mean_mmhg=p/MMHG,total_R=R,
                          relative_R=R/TOTAL_R-1,change=max(errors(previous,data).values()) if previous else None))
        previous = data
    return dict(beats=beats,parallel_R=parallel,parallel_relative=parallel/PARALLEL_R-1,
                cells=sum(v['M'] for v in doc['config']['network']),
                stable_three=max(b['change'] for b in beats[-3:])<=.001,
                max_volume_residual_m3=max(abs(r['volume_residual_m3']) for r in table)),previous


def audit(folder):
    base = read(folder/'measured/waves.json')
    nominal = read(folder/'nominal/waves.json')
    data,signals = {},{}
    for name in LEVELS+CONTROLS:
        path = folder/name
        doc = read(path/'waves.json')
        check_model(doc,base,nominal,name)
        data[name],signals[name] = evaluate(path,doc)
    diff = {a+'-'+b:errors(signals[a],signals[b]) for a,b in
            [('measured','middle'),('middle','short'),('coarse','short'),('short','fine')]}
    return dict(cases=data,differences=diff)


if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    result = audit(parser.parse_args().folder)
    print(json.dumps(result,indent=2,allow_nan=False))
    for key in LEVELS:
        case = result['cases'][key]
        if not case['stable_three'] or abs(case['beats'][-1]['relative_R'])>.05:
            raise SystemExit('periodicity or resistance failed in '+key)
    t1,t2,x1,x2 = (max(v.values()) for v in result['differences'].values())
    if not (t2<t1 and x2<x1):
        raise SystemExit('largest difference did not decrease on refinement')
