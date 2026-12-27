"""Reproduce the Fig. 5 comparison with the inlet inferred from the open arm only."""
from bisect import bisect_left
from pathlib import Path
import csv
import json
import math
import shutil


def model(path, spacing_mm=2, steps=20000):
    cfg = json.loads(path.read_bytes())
    cfg['write_results'] = []
    cfg['solver'].update(nsteps=steps, cycles=6, OUTPUTNSTEP=steps//2000)
    for v in cfg['network']:
        v['M'] = round(v['L']*1000/spacing_mm)
    return cfg


def read(path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        return list(csv.DictReader(f))


def measure(path, arm, reference, steps):
    # Both outlets are sampled at the midpoint of every retained solver step.
    traces = {2:[], 3:[]}
    for row in read(path):
        vessel = int(row['vessel'])
        x = traces[vessel]
        t,p,q = (float(row[k]) for k in ('time_mid_s','pressure_pa','flux_m3_s'))
        if abs(t-((len(x)+1)/2000-.5/steps))>1e-9 or not all(map(math.isfinite,(t,p,q))):
            raise ValueError('invalid or missing reflection sample')
        x.append((t,p/133.322,q*1e6))
    if any(len(x)!=12000 for x in traces.values()):
        raise ValueError('expected six beats per outlet')
    changes = [0.]*5
    samples = {}
    for vessel, raw in traces.items():
        t,pressure,flow = zip(*raw)
        for label, y in [('P',pressure),('Q',flow)]:
            if label=='Q' and vessel==3 and arm=='closed':
                if max(map(abs,y))>1e-9:
                    raise ValueError('closed outlet leaked')
                continue
            # Relative L2 on all 2000 retained samples in a beat, per channel.
            for i in range(5):
                j = (i+1)*2000
                a,b = y[j-2000:j],y[j:j+2000]
                norm = math.fsum(v*v for v in b)
                if not norm:
                    raise ValueError('unexpected inactive signal')
                err = math.sqrt(math.fsum((u-v)**2 for u,v in zip(a,b))/norm)
                changes[i] = max(changes[i],err)
            signal = []
            for i in range(400):
                target = 5+i/400
                j = bisect_left(t,target)
                signal.append(y[j-1]+(y[j]-y[j-1])*(target-t[j-1])/(t[j]-t[j-1]))
            samples[label+str(vessel)] = signal
    if len(reference)!=400 or any(float(row['phase_s'])!=i/400 for i,row in enumerate(reference)):
        raise ValueError('invalid reference phase')
    ref = [float(row[arm]) for row in reference]
    p = samples['P3']
    rmse = math.sqrt(math.fsum((u-v)**2 for u,v in zip(p,ref))/400)
    summary = dict(rmse_mmhg=rmse,nrmse_pct=100*rmse/(max(ref)-min(ref)),
                   peak_error_mmhg=max(p)-max(ref),max_change=changes,
                   stable_three=max(changes[-3:])<=.001,used_for_inlet=(arm=='open'))
    return summary,samples


def report(cases,run,plot):
    shutil.copyfile(cases/'fig5_inflow.txt','liang_flow.txt')
    ref = read(cases/'fig5.csv')
    table = [dict(t=i/400) for i in range(400)]
    results = {}
    for arm,title in [('open','开放端 · 入口重建'),('closed','全反射端 · 留出对照')]:
        name = 'liang_'+arm+'.yaml'
        cfg = model(cases/name)
        Path(name).write_text(json.dumps(cfg),encoding='utf8')
        run('HREATS-TFBLAB','-i',name,timeout=None)
        stats,samples = measure(Path(cfg['outputDir'])/'reflection.csv',arm,ref,cfg['solver']['nsteps'])
        results[arm] = stats
        for i,row in enumerate(table):
            row[arm] = samples['P3'][i]
            row[arm+'_ref'] = float(ref[i][arm])
            row[arm+'_err'] = row[arm]-row[arm+'_ref']
        plot(title,table,'t',arm,'Time [s]','Pressure [mmHg]',1,1,arm+'_ref','模拟  /  图 5 数字化曲线')
    plot('肱动脉端压误差',table,'t','open_err','Time [s]','Error [mmHg]',1,1,'closed_err','开放  /  全反射')
    trend = [dict(beat=i+2,**{k:s['max_change'][i]*100 for k,s in results.items()}) for i in range(5)]
    plot('相邻周期最大相对变化',trend,'beat','open','Beat','Relative L2 [%]',1,1,'closed','开放  /  全反射')
    with Path('fig5-comparison.csv').open('w',newline='') as f:
        writer = csv.DictWriter(f,fieldnames=table[0])
        writer.writeheader()
        writer.writerows(table)
    Path('fig5-summary.json').write_text(json.dumps(results,indent=2,allow_nan=False),encoding='utf8')
    status = '连续三拍达标' if all(v['stable_three'] for v in results.values()) else '周期未收敛'
    return (f"图 5 端压 NRMSE  ·  开放端重建 {results['open']['nrmse_pct']:.2f}%"
            f"  ·  全反射端留出 {results['closed']['nrmse_pct']:.2f}%  ·  {status}")
