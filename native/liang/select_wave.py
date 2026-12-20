from pathlib import Path
from sb_path import model
from score import traces,metrics
from inspect_wave import score
from analysis_nl import write,read
import sys,json,hashlib,numpy as np
def collect(data,raw,out,plan):
    rows=[]
    for key,kw in plan.items():
        folder=raw/key
        info=folder/'model.json'
        if json.loads(info.read_bytes())!=model(data,**kw):raise ValueError(key)
        receipt=json.loads((folder/'out/complete.json').read_bytes())
        if receipt['status']!='completed':raise ValueError(key)
        rest=kw['kind']=='rest'
        pulse=[None]*14 if rest else [float(z) if np.isfinite(z) else None for z in score(folder,read(out,'fig8ab'))]
        baseline=metrics(*traces(folder),read(out,'fig11')[::4,-1]) if rest else [None]*10
        rows.append([key,'rest' if rest else 'short',receipt['accepted_steps'],hashlib.sha256(info.read_bytes()).hexdigest(),*pulse,*baseline])
    write(out,'screening','case protocol steps sha256 level sb_mm pressure pp t1_ms t2_ms dt_ms BAIx change dV prox_max prox_min prox_mean fig8_rmse SBP DBP MAP fig11_rmse peak_ms av_max av_time av_duration stroke last_change',rows)
if __name__=='__main__':
    root=Path(sys.argv[1])
    allcases={}
    for f in sys.argv[2:]:allcases.update(json.loads(Path(f+'.json').read_bytes()))
    (root/'design/screening.json').write_text(json.dumps(allcases,indent=2))
    collect(root/'cases',Path('jobs'),root/'results',allcases)

