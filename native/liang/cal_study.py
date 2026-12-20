"""Run a fresh native case or rebuild the Liang calibration and report."""
import argparse,concurrent.futures,datetime,json,shutil,sys
from pathlib import Path
from cal_report import NAMES,REST,RAW,CAL,PULSE,OP,render
from edge_study import run

def fit(out):
    from cal_fit import pressure,tissue,calibrate
    from cal_select import select
    from fixed_bp import solve
    bp=pressure(out)
    print("BP",bp)
    fixed=solve(out/'pilots')
    print("fixed blood inventory",fixed)
    if fixed!=[.868669,1.123896]:raise ValueError("constant inventory fit changed")
    print("sheath",calibrate(out))
    print("tissue",tissue(out))
    defaults,settings=select(out)
    ref=json.loads(Path(__file__).with_name('cal_defaults.json').read_bytes())
    import numpy as np
    for k in ('C_AO_ml_mmhg','Rdist_factor','transmission'):
        if abs(ref[k]-defaults[k])>2.e-5:raise ValueError(k)
    for k in ('C_AO_ml_mmhg','Rdist_factor'):
        if abs(ref[k]-bp[k])>1.e-6:raise ValueError(k)
    for k,v in defaults['bladder'].items():
        if not np.isclose(ref['bladder'][k],v,rtol=2e-5):raise ValueError(k)
    print("parameter check passed")

def sweep(base,folder,workers):
    """Repeat the native pilot design under a new directory before refitting."""
    from bp import model,summary,run as simulate
    from fixed_bp import case,DESIGN
    from forward import setup
    from cal_fit import import_pilots
    def design(name):return json.loads((base/'design'/(name+'.json')).read_bytes())
    data=base/'cases'
    jobs=folder/'jobs'
    out=folder/'results'
    (out/'pilots').mkdir()
    plans={key:model(data,*v) for key,*v in design('bp0')+design('bp1')}
    plans.update({f'v{i}':case(data,x) for i,x in enumerate(DESIGN)})
    plans.update({k:setup(data,**a) for k,a in design('tissue').items() if k.startswith('t')})
    def trial(key):
        w=jobs/key
        simulate(base/'native/eon-multiscale.exe',w,plans[key])
        if not key.startswith('t'):
            v=plans[key]['domains'][0]['config']['modules']
            ao=next(x['C'] for x in v if x['name']=='AO')
            params=DESIGN[int(key[1:])] if key.startswith('v') else next(
                row[1:] for row in design('bp0')+design('bp1') if row[0]==key)
            if params[0]!=ao:raise ValueError(key)
            path=out/'pilots'/(key+'.json')
            path.write_text(json.dumps(dict(params=params,beats=summary(w).tolist()),indent=2))
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:list(pool.map(trial,plans))
    import_pilots(jobs,out)

def main(base):
    groups={'grid':RAW,'calibrated':CAL,'rest':REST,'pulse':PULSE,'operating':OP,'all':NAMES}
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('case',nargs='+',choices=(*groups,*NAMES,'fit','report','sweep','quick'))
    p.add_argument('--workers',type=int,default=1)
    a=p.parse_args()
    if a.workers<1:p.error("expected positive --workers")
    jobs=tuple(dict.fromkeys(k for m in a.case if m not in ('fit','report','sweep') for k in groups.get(m,(m,))))
    if 'report' in a.case and jobs and not set(jobs)>=set(NAMES):
        p.error("report requires all main cases or no solver cases")
    folder=base/'runs'/datetime.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    folder.mkdir(exist_ok=False,parents=True)
    print("Output",folder,flush=True)
    out=folder/'results'
    out.mkdir()
    for k in ('fig3_curve.csv','fig3_data.csv','fig3_fit.csv','fig6c_beats.csv','fig6c_markers.csv',
              'paper_traces.csv','fig11.csv','fig13.csv','gas.json','tissue.json','tissue_prediction.csv'):
        if any(m in a.case for m in ('report','fit','sweep','all')):
            shutil.copyfile(base/'results'/k,out/k)
    if 'sweep' in a.case:
        sweep(base,folder,a.workers)
        fit(out)
    elif 'fit' in a.case or 'all' in a.case:
        shutil.copytree(base/'results'/'pilots',out/'pilots')
        fit(out)
    with concurrent.futures.ThreadPoolExecutor(a.workers) as pool:
        list(pool.map(lambda k:run(base,folder,k),jobs))
    if set(jobs)>=set(NAMES) or 'report' in a.case:
        if not set(jobs)>=set(NAMES):
            for k in NAMES:
                for suffix in ('.json','_cuff.csv','_beats.csv','_fields.csv','_beat31.csv'):
                    f=base/'results'/(k+suffix)
                    if f.exists():shutil.copyfile(f,out/f.name)
        render(out)
if __name__=="__main__":main(Path(__file__).resolve().parents[3])
