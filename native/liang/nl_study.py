"""Run selected pressure-dependent tissue experiments in a new results directory."""
import argparse,datetime,json,concurrent.futures,shutil
from pathlib import Path
from nonlinear_report import NAMES,LEVELS,render
from figure11_13 import PRESSURES
from edge_study import run
from experiments import make
from bp import run as simulate
from score import metrics,traces
from peakscore import observable
from analysis_nl import read,write
from operating_pressure import command
import numpy as np

def verify(base):
    plan=json.loads((base/'design/validation.json').read_bytes())
    template=base/'cases'
    if set(plan)!=set(NAMES)-{'zero3'}:raise ValueError("incomplete design")
    for k,kw in plan.items():
        if make(template,**kw)!=json.loads((template/(k+'.json')).read_bytes()):raise ValueError(k)
    target=json.loads(Path(__file__).with_name('nonlinear_defaults.json').read_bytes())
    if plan['K4L0']!=target:raise ValueError("inconsistent preset")
    dv=[-.85,-1.64,-2.35,-3.18,-3.9,-4.45,-4.94,-5.08,-5.14,-5.17]
    for p,v in zip(reversed(PRESSURES),dv):
        if command(p,target['gas'],v)!=plan['q'+str(p)]['peak']:raise ValueError(p)
    print("Frozen validation design and pressure commands verified")

def main(base):
    groups={'all':NAMES,'stiffness':LEVELS,'K4':LEVELS[:6],'K8':LEVELS[6:],
        'refine':['K10L0','K12L0','K12L5'], 'heart':['free4','free8','LVonly','loadOnly','restDelta'],
        'pressure':['q'+str(p) for p in PRESSURES],
        'slow':['ramp4','ramp8','rampPaper','rampConstant'],'path':['path0','path5'],'transfer':['etaHigh','etaRamp'],'tissue':['linearOld','constant','publishedWidth','K4L0','half4']}
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('cases',nargs='+',choices=[*NAMES,*groups,'check','report','screen'])
    p.add_argument('--workers',type=int,default=1)
    a=p.parse_args()
    if a.workers<1:p.error("expected a positive number of workers")
    verify(base)
    if a.cases==['check']:return
    folder=base/'runs'/datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f')
    out=folder/'results'
    out.mkdir(parents=True,exist_ok=False)
    print("Output",folder,flush=True)
    cases=list(dict.fromkeys(k for name in a.cases if name not in ('report','screen','check')
                         for k in groups.get(name,[name])))
    if 'report' in a.cases and cases and not set(NAMES)<=set(cases):
        p.error("use report alone to regenerate from saved data, or run all")
    if 'report' in a.cases or set(NAMES)<=set(cases):
        for f in (base/'results').iterdir():
            if not f.is_file():continue
            if f.stem.split('_')[0] in ['prev4','prev8','baseline','priorSlow4','priorSlow8',
                 'fig6c','fig9c10b','fig13','fig11','paper'] or (not cases and f.suffix in ('.json','.csv')):
                shutil.copyfile(f,out/f.name)
    with concurrent.futures.ThreadPoolExecutor(a.workers) as pool:
        if 'screen' in a.cases:
            screen=json.loads((base/'design/selection.json').read_bytes())
            ref=read(base/'results','fig11')[::4,-1]
            def pilot(key):
                kw=screen[key]
                m=make(base/'cases',**kw)
                job=folder/'screen'/key
                simulate(base/'native/eon-multiscale.exe',job,m)
                if kw.get('kind')=='pilot':
                    return [key,*([None]*10),*observable(job)[0]]
                return [key,*metrics(*traces(job),ref),*([None]*8)]
            rows=list(pool.map(pilot,screen))
            write(out,'replay_screen','case SBP DBP MAP ref_rmse peak_time_ms peak_flow_ml_s flow_peak_ms duration_ms stroke_ml change_mmhg pressure pp t1_s t2_s dt_s BAIx change deltaV',rows)
        list(pool.map(lambda k:run(base,folder,k),cases))
    if 'report' in a.cases or set(NAMES)<=set(cases):render(out)
if __name__=='__main__':main(Path(__file__).resolve().parents[3])

