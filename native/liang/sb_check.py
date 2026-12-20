from pathlib import Path
import sys,json
import numpy as np
from loop_audit import check
from wave_signal import capture,columns
from analysis_nl import write
def verify(job,out):
    check(job,out)
    cfg=json.loads((job/'model.json').read_bytes())
    p=cfg['domains'][1]['config']
    summary=json.loads((out/(job.name+'.json')).read_bytes())
    if abs(summary['inventory_m3']*1.e6-1781.995714582218)>1e-7:raise ValueError('initial blood volume')
    if cfg['settings']['duration_s']==55 and p['Cuff']['peak_mmhg']:
        r=capture(job,out)
        write(out,job.name+'_path',columns,[r])
        print(r,flush=True)
if __name__=='__main__':
    out=Path(sys.argv[1])
    for job in sys.argv[2:]:verify(Path(job),out)

