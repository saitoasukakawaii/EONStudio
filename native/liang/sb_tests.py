"""Fast consistency tests of geometry, peak picking and blood volume compensation."""
from pathlib import Path
import json,math,sys
import numpy as np
from sb_path import model
from cases import area_ratio
from wave_signal import foot,pwv
from analysis_nl import read
from paper12 import peaks

def test(base):
    def inventory(c):
        z,a=(q['config'] for q in c['domains'])
        arm=a['network'][20];sub=a['network'][18]
        return sum(u.get('Vinit',0.) for u in z['modules'])+1e6*math.pi*(arm['L']*arm['R0']**2*area_ratio(80,arm['liang_level'])+sub['L']*sub['R0']**2)
    data=base/'cases'
    reference=inventory(model(data))
    for k in (4,8,12):
        for l in range(6):
            cfg=model(data,k=k,level=l,sub=.065,sb=.231,csub=6.,rsub=.0049,rad=1.05)
            assert abs(inventory(cfg)-reference)<1.e-9
            a=cfg['domains'][1]['config']['network'][20]
            s=np.array(a['cuff_faces_m'])+a['cuff_offset_m']
            assert np.min(abs(s))<1e-12 and np.min(abs(s-.16))<1e-12
            assert abs(s[a['M']//2]-.08)<1e-12 and np.all(np.diff(s)>0)
    for kw in [dict(subcells=0),dict(rad=-1),dict(sb=.064),dict(sb=.26),dict(field_dt=.0033),dict(sub=.23,sb=.18),dict(rsub=.15),dict(k=0)]:
        try:model(data,**kw)
        except ValueError:pass
        else:raise AssertionError(kw)
    t=np.arange(401)/400
    y=lambda s:np.tanh((t-s)/.008)
    assert abs(foot(t,y(.135))-foot(t,y(.120))-.015)<1.e-10
    assert all(pwv(i+1,90)>pwv(i,90) for i in range(5))
    a=read(base/'results','fig8ab')
    for q,row in zip([1,3],read(base/'results','fig9c10b')[[0,5]]):
        pair=peaks(a[:,0],a[:,q])
        assert abs(pair[2]*1000-row[1])<2 and abs(pair[3]-row[2])<.5
    for name in ('main','screening'):
        path=base/'design'/(name+'.json')
        if path.exists():
            for key,kwargs in json.loads(path.read_bytes()).items():
                c=model(data,**kwargs)
                assert abs(inventory(c)-reference)<1.e-8
                if name=='main':assert c==json.loads((data/(key+'.json')).read_bytes())
    print('SB geometry, units, validation cases, initial volume, foot and Fig.8 checks passed')
if __name__=='__main__':test(Path(sys.argv[1]))

