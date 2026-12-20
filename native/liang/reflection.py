"""Passive, frequency-selective root load and geometry for the 55-vessel tree."""
from pathlib import Path
import sys,json,math,concurrent.futures
from cases import area_ratio
RHO=1060.
UNIT=133322000.
def characteristic(v):
    c=math.sqrt(v['E']*v['hR']/(1.5*RHO))
    return RHO*c/(math.pi*v['R0']**2)/UNIT
def load(Rdc,Zc,gamma,tau):
    # Frozen AO pressure. Match DC resistance and the prescribed short-wave limit.
    if not (Rdc>0 and Zc>0 and -1<gamma<1 and tau>0 and all(map(math.isfinite,[Rdc,Zc,tau]))):
        raise ValueError('Invalid load')
    fast=Zc*(1+gamma)/(1-gamma)
    if math.isclose(fast,Rdc,rel_tol=1.e-8):return ('R',Rdc,0.,0.)
    if fast<Rdc:
        slow=Rdc-fast
        return 'RC',fast,slow,tau/slow
    branch=Rdc*fast/(fast-Rdc)
    return 'RL',fast,branch,tau*(branch+fast)
def boundary(c,gamma,tau):
    z,o=c['domains']
    h=z['config']['modules']
    root=next(u for u in h if u['name']=='root_R')
    if root['to']!='arch' or z['ports'][0]!='arch':raise ValueError('Expected arch port')
    mode,fast,slow,x=load(root['R'],characteristic(o['config']['network'][0]),gamma,tau)
    if mode=='R':return
    if mode=='RC':
        # Move a part of the existing AO storage to the interface. DC
        # resistance, initial pressure and total proximal compliance unchanged.
        ao=next(u for u in h if u['name']=='AO')
        if x>=ao['C'] or x*fast*slow/(fast+slow)<c['settings']['max_0d_dt_s']:
            raise ValueError('Unresolved or oversized interface compliance')
        ao['C']-=x
        ao['Vinit']-=80*x
        root['from']='SB_inlet'
        h.extend([dict(type='C',name='SB_inlet',C=x,Vinit=80*x),
                  {'type':'R','name':'SB_series','from':'AO','to':'SB_inlet','R':slow}])
    else:
        if tau<c['settings']['max_0d_dt_s']:raise ValueError('Unresolved reflection time')
        h.append({'type':'RL','name':'SB_branch','from':'AO','to':'arch','R':slow,'L':x})
    root['R']=fast
    z['port_admittance_m3_pa_s'][0]=1./(UNIT*fast)
def junction(c):
    # Incident from art19 into the aortic arch at the reference state.
    art=c['domains'][1]['config']['network']
    left,right,sub=(art[i] for i in (13,17,18))
    if not left['tn']==right['sn']==sub['sn']:raise ValueError('Expected SB junction')
    z=characteristic(sub)
    shunt=1/(1/characteristic(left)+1/characteristic(right))
    series=sub.get('R_proximal',0.)/UNIT
    return z,shunt,(shunt+series-z)/(shunt+series+z)
def model(data,taper=None,transfer=None,gamma=None,tau=.012,branch=0.,gamma_sb=None,**kw):
    from sb_path import model as base
    return apply(base(data,**kw),taper,transfer,gamma,tau,branch,gamma_sb)
def apply(c,taper=None,transfer=None,gamma=None,tau=.012,branch=0.,gamma_sb=None):
    """Apply once to a fresh balanced SB tree. Desktop generation needs no NumPy."""
    z,n=[d['config'] for d in c['domains']]
    a,v=n['network'][18],n['network'][20]
    if taper is not None:
        # Dimensionless radius factors at equally spaced anatomical landmarks.
        if len(taper)<2 or not all(math.isfinite(y) and y>0 for y in taper):raise ValueError('Invalid taper')
        def factor(s):
            x=s/v['L']*(len(taper)-1)
            j=min(int(x),len(taper)-2)
            return taper[j]+(x-j)*(taper[j+1]-taper[j])
        faces=v['cuff_faces_m']
        f=[factor(x) for x in faces]
        v['cuff_radius_factors']=f
        extra=math.fsum((b-a)*((l*l+l*r+r*r)/3-1) for a,b,l,r in zip(faces,faces[1:],f,f[1:]))
        ven=next(u for u in z['modules'] if u['name']=='VEN_L')
        ven['Vinit']-=1e6*math.pi*v['R0']**2*area_ratio(80,v['liang_level'])*extra
        if ven['Vinit']<=0:raise ValueError('Insufficient venous reserve')
    if transfer is not None:
        lo,hi,knee=transfer
        if not (0<lo<=1 and 0<hi<=1 and math.isfinite(knee) and knee>0):raise ValueError('Invalid transfer')
        v['transmission']=lo
        n['Cuff'].update(transmission_high=hi,transmission_knee_mmhg=knee)
    if gamma_sb is not None:
        z0,shunt,bare=junction(c)
        if not bare<=gamma_sb<1:raise ValueError('Requested SB load would need a negative or unbounded series resistance')
        a['R_proximal']=UNIT*max(0.,z0*(1+gamma_sb)/(1-gamma_sb)-shunt)
    if gamma is not None:boundary(c,gamma,tau)
    if not (math.isfinite(branch) and branch>=0):raise ValueError('Invalid junction resistance')
    if branch:
        # Extra passive loss at the subclavian-brachial junction in units
        # of the upstream characteristic impedance. No external mass flux.
        v['R_proximal']=branch*characteristic(a)*UNIT
    return c
def batch(data,exe,params,workers):
    from bp import run
    def go(item):
        k,v=item
        run(exe,Path('jobs')/k,model(data,**v))
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:
        results=[pool.submit(go,item) for item in params.items()]
        bad=[]
        for r in concurrent.futures.as_completed(results):
            try:r.result()
            except Exception as e:bad.append(str(e));print(e,flush=True)
        if bad:raise ValueError(len(bad))
if __name__=='__main__':batch(Path(sys.argv[1]),Path(sys.argv[2]),json.loads(Path(sys.argv[3]).read_bytes()),int(sys.argv[4]))

