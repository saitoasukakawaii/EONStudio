"""Drzewiecki points in Liang 2013 Fig 3. Volume in mL, pressure in mmHg."""
import numpy as np
import sys
from pathlib import Path
def digitize(svg,out):
    from digitize import path,xy
    a=path(svg)
    assert abs(xy(a[294])[0,0]-95.707031)<.01
    def coords(x,y):return (x-95.707031)*300/(281.90625-95.707031),(y-144.414062)*300/(270.363281-144.414062)
    pts=[coords(xy(a[i])[1,0],xy(a[i])[0,1]) for i in range(296,316)]
    pts.append(coords(xy(a[316])[1,0],xy(a[316])[2,1]))
    curve=np.column_stack(coords(*xy(a[295]).T))
    assert len(pts)==21 and abs(pts[-1][0]-300)<1 and abs(pts[-1][1]-271)<2
    np.savetxt(out/'fig3_data.csv',pts,delimiter=',',header="air_ml,pressure_mmhg",fmt="%.9g",comments="")
    np.savetxt(out/'fig3_curve.csv',curve,delimiter=',',header="air_ml,pressure_mmhg",fmt="%.9g",comments="")

if __name__=="__main__":digitize(Path(sys.argv[1]),Path(sys.argv[2]))
