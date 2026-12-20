from bp import model,run
import json,sys
from pathlib import Path
import concurrent.futures
def setup(data,k=4,protocol='slow',ao=.938445,res=1.072067,eta=1.,extra=None,iterate=True,step=.0025):
    stop={'slow':115,'pulse':55,'rest':40,'short':12}[protocol]
    c=model(data,ao=ao,res=res,k=k,stop=stop)
    n=c['domains'][1]['config'];v=n['network'][20]
    n['solver']['cuffIterate']=iterate
    c['settings'].update(macro_dt_s=step,field_stride=round(.01/step))
    v['transmission']=eta
    if protocol=='slow':n['Cuff'].update(start_s=25,peak_mmhg=190)
    if protocol=='pulse':n['Cuff'].update(start_s=31,inflate_s=.25,hold_s=30,deflate_s=5,peak_mmhg=189)
    if protocol=='short':n['Cuff'].update(start_s=2,inflate_s=2,hold_s=2,deflate_s=4,peak_mmhg=190)
    if extra:n['Cuff'].update(**extra)
    return c
def batch(data,exe,settings,workers):
    def trial(pair):
        key,params=pair
        f=Path("jobs")/key
        run(exe,f,setup(data,**params))
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:list(pool.map(trial,settings.items()))
if __name__=='__main__':
    batch(Path(sys.argv[1]),Path(sys.argv[2]),json.loads(Path(sys.argv[3]).read_bytes()),int(sys.argv[4]))

