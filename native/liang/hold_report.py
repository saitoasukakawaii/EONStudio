"""Fixed 55-beat Liang/J8L0 calibration check. Standard library only."""
import csv
import json
import math
from pathlib import Path

CYCLE = .001
CHANNELS = {('AO','pressure_pa'): 'aorta', ('LV','volume_m3'): 'lv',
            ('RV','volume_m3'): 'rv', ('AV','flow_m3_s'): 'aortic_valve'}


def rows(path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        yield from csv.DictReader(f)


def number(x):
    x = float(x)
    if not math.isfinite(x):
        raise ValueError("nonfinite hold data")
    return x


def phase_index(t, rate):
    i = round(t*rate)
    if abs(t*rate-i) > 1e-6:
        raise ValueError("inconsistent sampling grid")
    return i


def change(x, y):
    # All selected channels carry a nonzero physiological signal in this case.
    if len(x) != len(y) or not any(y):
        raise ValueError("missing or inactive channel")
    return math.sqrt(math.fsum((a-b)**2 for a,b in zip(x,y))/math.fsum(b*b for b in y))


def centered(samples):
    avg = math.fsum(samples[1:-1]+[.5*(samples[0]+samples[-1])])/(len(samples)-1)
    return avg, [x-avg for x in samples[:-1]]


def compare(signal, ref):
    if len(signal) != len(ref):
        raise ValueError("invalid reference length")
    pp = max(signal)-min(signal)
    target = max(ref)-min(ref)
    mse = math.fsum((x-y)**2 for x,y in zip(signal,ref))/len(ref)
    def demean(v):
        avg = math.fsum(v)/len(v)
        return [x-avg for x in v]
    a, b = demean(signal), demean(ref)
    cov = math.fsum(x*y for x,y in zip(a,b))
    scale = math.sqrt(math.fsum(x*x for x in a)*math.fsum(x*x for x in b))
    if not scale or not target:
        raise ValueError("flat cuff trace")
    return dict(nrmse_pct=100*math.sqrt(mse)/target, correlation=cov/scale,
                peak_s=signal.index(max(signal))/len(ref), peak_to_peak_mmhg=pp,
                target_mmhg=target, amplitude_error_pct=100*(pp/target-1))


def assess(folder, trace):
    path = Path(folder)
    out = path/'output'
    cfg = json.loads((path/'model.json').read_bytes())['settings']
    rate = round(1/cfg['macro_dt_s'])
    stride = cfg['field_stride']
    complete = json.loads((out/'complete.json').read_bytes())
    if (complete.get('status') != 'completed' or complete['accepted_steps'] != 55*rate
            or cfg['hr'] != 60 or rate % 400 or rate % stride):
        raise ValueError("expected a complete 55-beat hold")
    raw = list(rows(trace))
    if len(raw)!=400 or any(phase_index(number(r['phase_s']),400)!=i for i,r in enumerate(raw)):
        raise ValueError("invalid Fig. 7c trace")
    ref = [number(r['fig7c_mmhg']) for r in raw]
    cuff = [None]
    for row in rows(out/'cuff.csv'):
        if phase_index(number(row['time_s']),rate)!=len(cuff):
            raise ValueError("missing or duplicate cuff interval")
        cuff.append(number(row['cuff_mmhg']))
    if len(cuff)!=55*rate+1:
        raise ValueError("truncated cuff record")
    loop = {k:[] for k in CHANNELS.values()}
    for row in rows(out/'lumped.csv'):
        key = CHANNELS.get((row['name'],row['quantity']))
        if not key:
            continue
        if phase_index(number(row['time_s']),rate//stride)!=len(loop[key]):
            raise ValueError("inconsistent sampling in "+key)
        loop[key].append(number(row['value_si']))
    if any(len(v)!=55*(rate//stride)+1 for v in loop.values()):
        raise ValueError("truncated circulation data")
    ledger = max(abs(number(r['residual_m3'])) for r in rows(out/'ledger.csv'))
    beats = []
    previous = None
    # The command becomes constant at 31.25 s. Start at the next whole beat.
    for beat in range(33,56):
        start = (beat-1)*rate
        avg, osc = centered(cuff[start:start+rate+1])
        sample = osc[::rate//400]
        channels = {k:v[start//stride:(start+rate)//stride] for k,v in loop.items()}
        channels['oscillation'] = osc
        if previous:
            delta = {k:change(previous[k],v) for k,v in channels.items()}
            beats.append(dict(beat=beat, mean_mmhg=avg, **compare(sample,ref),
                              max_change=max(delta.values()), **delta))
        previous = channels
    last = beats[-1]
    stable = all(r['max_change']<=CYCLE for r in beats[-3:])
    close = last['nrmse_pct']<=10 and abs(last['amplitude_error_pct'])<=5
    summary = dict(last=last, stable_three=stable, calibration_in_range=close,
                   max_ledger_residual_m3=ledger, independent_validation=False)
    overlay = [dict(t=i/400,model=y,reference=ref[i],error=y-ref[i]) for i,y in enumerate(sample)]
    return summary, beats, overlay


def report(folder, trace, plot):
    summary, beats, overlay = assess(folder, trace)
    path = Path(folder)
    (path/'hold-summary.json').write_text(json.dumps(summary,allow_nan=False,indent=2),encoding='utf8')
    for name, table in [('hold-beats',beats),('hold-comparison',overlay)]:
        with (path/(name+'.csv')).open('w',newline='') as f:
            w = csv.DictWriter(f,fieldnames=table[0])
            w.writeheader()
            w.writerows(table)
    plot('第 55 拍袖带振荡',overlay,'t','model','Time [s]','Pressure [mmHg]',1,1,
         'reference','模拟  /  图 7c 数字化校准线')
    plot('逐点偏差',overlay,'t','error','Time [s]','Error [mmHg]')
    plot('相邻周期最大相对变化',beats,'beat','max_change','Beat','Relative L2 [%]',1,100)
    plot('波形归一化均方根误差',beats,'beat','nrmse_pct','Beat','NRMSE [%]')
    last = summary['last']
    gate = '连续三拍达标' if summary['stable_three'] else '周期未达标'
    return (f"校准对照  ·  实际均压 {last['mean_mmhg']:.2f} mmHg  ·  NRMSE {last['nrmse_pct']:.2f}%"
            f"  ·  峰峰值偏差 {last['amplitude_error_pct']:+.2f}%  ·  {gate}")
