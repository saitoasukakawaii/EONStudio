"""Network invariants, nominal reflection limits and consistent mixed initial states."""
from pathlib import Path
from reflection import model,characteristic,junction,load,UNIT
from cases import area_ratio
import json,math,sys
import numpy as np
def inventory(c):
    z,n=(q['config'] for q in c['domains'])
    sub,v=n['network'][18],n['network'][20]
    r=np.asarray(v.get('cuff_radius_factors',[1.]*(1+v['M'])))
    area=math.pi*v['R0']**2*area_ratio(80,v['liang_level'])
    dv=area*(np.diff(v['cuff_faces_m'])@(r[:-1]**2+r[:-1]*r[1:]+r[1:]**2))/3
    return sum(u.get('Vinit',0.) for u in z['modules'])+1e6*(dv+math.pi*sub['L']*sub['R0']**2)
def test(root):
    data=root/'cases'
    ref=inventory(model(data))
    for g in (-.55,-.2,0,.23,.6):
        tau=.01
        z=.052
        dc=.06
        mode,a,b,x=load(dc,z,g,tau)
        for w in (0,.01,1,30,100,1000,1.e14):
            s=1j*w
            Z=a+b/(1+s*b*x) if mode=='RC' else a*(b+s*x)/(a+b+s*x)
            assert Z.real>0 and abs((Z-z)/(Z+z))<1
            assert abs(Z-(a+(dc-a)/(1+s*tau)))<1.e-11
        assert abs((Z-z)/(Z+z)-g)<1.e-10
    assert load(.05,.05,0,.01)==('R',.05,0.,0.)
    for kw in [dict(gamma_sb=-.9999),dict(gamma_sb=1.),dict(transfer=[1.,.5,0]),dict(branch=-1.),
               dict(taper=[.9]),dict(taper=[1,0]),dict(gamma=1.),dict(gamma=-.8,tau=100)]:
        try:model(data,**kw)
        except ValueError:continue
        raise AssertionError(kw)
    for g in (-.35,.5):
        for k in (4,8,12):
            for level in range(6):
                c=model(data,k=k,level=level,gamma=g,tau=.008,gamma_sb=-.79,taper=[1.15,.91])
                assert abs(inventory(c)-ref)<1.e-8
                assert abs(junction(c)[2]+.79)<1.e-12
    count=0
    for tag in ('main','screening'):
        p=root/'design'/(tag+'.json')
        if not p.exists():continue
        design=json.loads(p.read_bytes())
        for key,params in design.items():
            c=model(data,**params)
            assert abs(inventory(c)-ref)<1.e-8,key
            if tag=='main':
                assert c==json.loads((data/(key+'.json')).read_bytes()),key
                assert not (params.get('quick') or params.get('warm'))
            count+=1
        if tag=='main':
            for prefix in ('N8L','J8L'):
                if prefix+'0' not in design:continue
                u=[{k:v for k,v in design[prefix+str(i)].items() if k!='level'} for i in range(6)]
                assert all(d==u[0] for d in u)
                assert all(design[prefix+str(i)]['level']==i for i in range(6))
            for a,b in [('Release8','Release12'),('Joint8','Joint12')]:
                if a in design:assert dict(design[a],k=12)==design[b]
    print('RC/RL passivity, DC and fast limits, arch load, volumes, manifests:',count)
if __name__=='__main__':test(Path(sys.argv[1]))

