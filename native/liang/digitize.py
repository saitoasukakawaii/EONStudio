"""Read plot coordinates from pdftocairo SVGs of the supplied PDFs, no bitmaps."""
import re,sys,csv
import xml.etree.ElementTree as ET
from pathlib import Path
import numpy as np
def xy(p):
    return np.array([float(n) for n in re.findall(r"-?\d+\.?\d*",p.get("d",""))]).reshape(-1,2)
def path(f):
    return ET.parse(f).findall(".//{*}path")
def extract(pdf12,pdf13,markers,dest):
    a=path(pdf12); b=path(pdf13)
    raw=[xy(a[275]),np.concatenate([xy(a[276]),xy(a[277])]),np.concatenate([xy(b[315]),xy(b[316])])]
    t=np.linspace(0,1,401)
    out=[t]
    for i,z in enumerate(raw):
        x,y=z.T
        x=(x-136.437423)/(378.352169-136.437423) if i!=2 else (x-361.496094)/(518.34375-361.496094)
        y=80+60*(y-531.365261)/(605.999533-531.365261) if i!=2 else (y-494.679688)/115.015625
        assert x[0]<.003 and x[-1]>.997 and np.min(np.diff(x))>=-1.e-6
        out.append(np.interp(t,x,y))
    np.savetxt(dest/"paper_traces.csv",np.column_stack(out),delimiter=",",fmt="%.6f",
               header="phase_s,fig5_closed_mmhg,fig5_open_mmhg,fig7c_mmhg",comments="")
    a=path(markers)
    with (dest/"paper_markers.csv").open("w",newline="") as f:
        w=csv.writer(f);w.writerow(["variable","value","dt_s","BAIx_pct"])
        for name,k,left,right,lo,hi in [
           ("Lda",359,.278,.498,512.547235,607.666507),("Lbr",417,.17,.28,513.349418,608.120425),
           ("RT",475,.21,.485,358.226899,453.686609),("T",533,.60,1.15,358.234725,453.698349)]:
            def norm(y):return ((694.093362-y)/.998253-lo)/(hi-lo)
            for i,v in enumerate(np.linspace(left,right,12)):
                square=xy(a[k+2*i]);circ=xy(a[k+25+2*i])
                assert len(square)==5 and len(circ)>8
                bai=110*norm(square[:4,1].mean())-100
                dt=.09+.10*norm(circ[0,1])
                w.writerow([name,round(v,5),round(dt,5),round(bai,2)])
if __name__=='__main__':
    extract(*sys.argv[1:4],Path(sys.argv[4]))
