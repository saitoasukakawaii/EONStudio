"""Compile and run the two editor-generated, synthetic arterial geometries."""
import csv
import json
import math
from pathlib import Path
import subprocess
import sys

root, compiler, solver = map(Path, sys.argv[1:])
for name in ('stenosis', 'aneurysm'):
    manifest=root/(name+'.json')
    output=root/(name+'-result')
    subprocess.run([sys.executable,compiler,root/(name+'.eon'),'--out',manifest],check=True)
    subprocess.run([solver,manifest,output],check=True,timeout=45)
    with (output/'fields.csv').open() as stream:
        data=list(csv.DictReader(stream))
    assert (output/'complete.json').is_file()
    assert all(math.isfinite(float(r[key])) for r in data for key in ('area_m2','flow_m3_s','pressure_pa'))
    assert all(float(r['area_m2'])>0 for r in data)
    assert math.isclose(float(data[-1]['time_s']),.004)
    first=[r for r in data if float(r['time_s'])==0]
    assert len(first)==20 and len({r['vessel'] for r in first})==4
    ref=math.pi*.003**2
    ratios=[float(r['area_m2'])/ref for r in first]
    if name=='stenosis':
        assert min(ratios)<.6
    else:
        assert max(ratios)>1.5
    print(name,'initial area / reference',min(ratios),max(ratios))
