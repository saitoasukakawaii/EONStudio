"""Make conservative two-domain mixed cuff manifests. Units follow the original engines."""
import argparse,csv,json,math
from pathlib import Path
from cases import area_ratio,arm,split
from cuff_grid import fit

def regional(data,duration=8,peak=160,hr=60,mesh=17,step=.0025,level=0):
    z=json.loads((data/'liang_biv.json').read_bytes())
    z.update(hr=hr,integrator='rk4')
    m={x['name']:x for x in z['modules']}
    # dedicate part of the upper body bed to one arm
    m['Q_ART_U']['R']=2.35
    z["modules"] += [dict(type='Pressure',name='prox',P=74),dict(type='Pressure',name='dist',P=74),
         {'type':'R','name':'feed','from':'ART_U','to':'prox','R':.65},
         {'type':'R','name':'bed','from':'dist','to':'VEN_U','R':34}]
    n=arm()
    T=60/hr
    n['solver']=dict(Period=T,Ccfl=.45,couplingConservativeJunctions=True,junctionRiemann=True,cuffMonitor=True,cuffIterate=True)
    a,b,c=n['network']
    del a['inlet file'],c['R1'],c['Pout']
    a.update(inlet='external',M=6,L=.12)
    c.update(outletType='external',M=4,L=.08)
    b.update(M=mesh,liang_level=level)
    for x in (a,b,c):x.update(Pinit=74*133.322)
    n['Cuff'].update(start_s=2,inflate_s=2,hold_s=1,deflate_s=2,peak_mmhg=peak)
    dom=[dict(dimension='0d',config=z,ports=['prox','dist']),dict(dimension='1d',config=n,ports=[1,4])]
    settings=dict(hr=hr,duration_s=duration,macro_dt_s=step,max_0d_dt_s=.0004,cfl=.45,field_stride=round(.0025/step),coupling=dict(abs_flow_tol_m3_s=1e-12,rel_flow_tol=1e-9))
    j=[dict(name=k,initial_pressure_pa=74*133.322,ports=[dict(model=i,port=p) for i in [0,1]]) for p,k in enumerate(['prox','dist'])]
    return dict(version=1,settings=settings,domains=dom,junctions=j)

def full(data,end,dt,peak,start=3.,inflate=2.,hold=1.,release=3.,m=21):
    cfg=regional(data,end,peak,step=dt)
    z,o=cfg['domains']
    n=o['config']
    n['solver'].update(Ccfl=.75,junctionRiemann=False)
    n['Cuff'].update(start_s=start,inflate_s=inflate,hold_s=hold,deflate_s=release)
    s=cfg['settings'];s.update(cfl=.75,max_0d_dt_s=.00025,field_stride=round(.01/dt))
    c=z["config"]
    h=[x for x in c["modules"] if x['name'] in ('LV','RV','RA','LA','PA','PC','PV','AO','VEN_U','VEN_L','SVC','IVC','AV','TV','PValve','MV','Q_PA','Q_PC','Q_PV','Q_SVC','Q_IVC','Q_VEN_L','Q_VEN_U')]
    for t in h:
        if t["name"]=='AO':t.update(C=.32,Vinit=.32*80)
        if t["type"]=='Chamber':t.pop("Slope",None)
    c['modules']=h
    a=list(csv.DictReader((data/'arteries.csv').read_text().splitlines()))
    loads={int(r['id']):r for r in csv.DictReader((data/'loads.csv').read_text().splitlines())}
    f=n['network'][1].copy()
    n['network']=[]
    ports=[]
    for r in a:
        i=int(r["id"]);L=float(r["length_m"]);A=float(r["area_m2"]);vel=float(r["c_m_s"])
        v=dict(label='art'+str(i),sn=int(r['from'])+1,tn=int(r['to'])+1,L=L,M=max(1,round(L/.04)),R0=math.sqrt(A/math.pi),Pd=80*133.322,Pinit=80*133.322,E=2*1060*vel**2*.75/.1,hR=.1,gamma_profile=2)
        if i==21:
            f.update(label='LeftBrachial',sn=v['sn'],tn=v['tn'],L=L,M=m,cuff_offset_m=(.16-L)/2,Pinit=v['Pinit'])
            v=f
        if i==1:
            v.update(inlet='external')
            ports.append((1,'arch',.035,1060*vel/A))
            h.append({'type':'R','name':'root_R','from':'AO','to':'arch','R':.035})
        if i in loads:
            v.update(outletType='external')
            Z=1060*vel/A
            R=float(loads[i]['r_pa_s_m3'])
            rp=min(.9*R,Z)
            k=str(i)
            cap=float(loads[i]['c_m3_pa'])*133322000
            h.extend([dict(type='C',name='CAP'+k,C=cap,Vinit=cap*(80-(80-7)*rp/R)),
                {'type':'R','name':'Rprox'+k,'from':'port'+k,'to':'CAP'+k,'R':rp/133322000},
                {'type':'R','name':'Rdist'+k,'from':'CAP'+k,'to':'VEN_U' if i<=25 else 'VEN_L','R':(R-rp)/133322000}])
            ports.append((v['tn'],'port'+k,rp/133322000,Z))
        n['network'].append(v)
    ports.sort()
    h.extend(dict(type='Pressure',name=x[1],P=80) for x in ports)
    z.update(ports=[x[1] for x in ports],port_admittance_m3_pa_s=[1/(133322000*x[2]) for x in ports])
    o.update(ports=[x[0] for x in ports],port_admittance_m3_pa_s=[1/x[3] for x in ports])
    cfg['junctions']=[dict(name=x[1],initial_pressure_pa=80*133.322,ports=[dict(model=i,port=k) for i in [0,1]]) for k,x in enumerate(ports)]
    return cfg

NAMES=("quick","dt","retry","contact","lumped","long3","long7","rest","high","slow",
       "tree_rest","tree_cycle","tree_high","tree_slow",*("level"+str(i) for i in range(6)))

def model(data,name):
    if name not in NAMES:raise ValueError("unknown case")
    if name.startswith("level"):
        k=int(name[-1])
        cfg=full(data,40,.0025,195,16,.25,30,5)
        # Match the initial area at 80 mmHg when comparing stiffness levels.
        cfg["domains"][1]["config"]["network"][20].update(
            liang_level=k,R0=.00155*math.sqrt(area_ratio(80,0)/area_ratio(80,k)))
        return cfg
    if name=="tree_cycle":return full(data,12,.00125,180,4,2,1,3)
    if name=="tree_slow":return full(data,100,.0025,190,10,5,0,80)
    if name in ("tree_high","tree_rest"):
        return full(data,40,.00125,180 if name=="tree_high" else 0,16,.25,30,5)
    cfg=regional(data,step=.00125 if name=="dt" else .0025)
    z,n=[d['config'] for d in cfg['domains']]
    if name in ("lumped","long3","long7"):
        # Move the 16 cm load into the feed branch. Retain 4.5 cm of uncovered artery.
        q=n.pop('Cuff')
        n['solver'].pop('cuffMonitor')
        n['solver'].pop('cuffIterate')
        n['network'][1]=dict(n['network'][0],label='brachial',sn=2,tn=3,M=3,L=.045)
        n['network'][1].pop('inlet')
        z['modules'].insert(0,dict(q,type='Cuff',adaptive_rtol=1e-6))
        b=next(u for u in z['modules'] if u.get('name')=='feed')
        b.update(type='CuffSegment',V0=math.pi*.00155**2*.16*1e6,Pinit=74,liang_level=0,transmission=1)
        split(b,7 if name=="long7" else 3)
        if name!="lumped":
            cfg["settings"]["duration_s"]=22
    elif name=="contact":n['network'][1].update(contact_ratio=.15,open_ratio=.23,contact_face=8)
    elif name=="retry":n['solver']['cuffAreaFraction']=.018
    elif name=="slow":
        cfg["settings"]["duration_s"]=100
        n['Cuff'].update(start_s=10,inflate_s=5,hold_s=0,deflate_s=80,peak_mmhg=190)
    elif name in ("rest","high"):
        cfg["settings"]["duration_s"]=40
        n['Cuff'].update(start_s=16,inflate_s=.25,hold_s=30,deflate_s=5,peak_mmhg=180 if name=="high" else 0)
    return cfg

def calibrated_tree(cfg,parameters):
    """Use the fitted 55-vessel model. Change neither the grid nor the schedule."""
    z,o=(d["config"] for d in cfg["domains"])
    h={u["name"]:u for u in z["modules"]}
    if len(o["network"])!=55 or o["network"][20]["label"]!="LeftBrachial":
        raise ValueError("calibration expects the 55-vessel Liang tree")
    c=parameters["C_AO_ml_mmhg"]
    h["AO"].update(C=c,Vinit=c*80.)
    for name,module in h.items():
        if name.startswith("Rdist"):
            module["R"]*=parameters["Rdist_factor"]
    o["network"][20]["transmission"]=parameters["transmission"]
    o["Cuff"].update(parameters["bladder"])
    return cfg

def nonlinear_tree(cfg,parameters):
    """Apply the V6 preset to a fresh tree, preserving its explicit initial inventory."""
    z,n=(d["config"] for d in cfg["domains"])
    h={u["name"]:u for u in z["modules"]}
    inventory=sum(u.get('Vinit',0.) for u in h.values())
    c=parameters['ao']
    h['AO'].update(C=c,Vinit=c*80)
    for name,u in h.items():
        if name.startswith("Rdist"):u['R']*=parameters['r']
        if name.startswith("CAP"):
            u['C']*=parameters['cap']
            u['Vinit']*=parameters['cap']
    h['VEN_L']['Vinit']+=inventory-sum(u.get('Vinit',0.) for u in h.values())
    t1,t2,m1,m2=parameters['hill']
    h['LV'].update(activation="two_hill",start=parameters['start'],tau1=t1,tau2=t2,m1=m1,m2=m2)
    n['Cuff'].update(parameters['gas'])
    arm=n['network'][20]
    arm.update(transmission=parameters['eta'],delta_m=parameters['delta'])
    fit(arm,parameters['k'])
    return cfg

def sb_tree(data,level,reflect=False):
    """SB presets on a 12-beat protocol. True selects V8, joint selects the additional fit."""
    if type(level)!=int or not 0<=level<=5:raise ValueError('Invalid brachial level')
    if reflect not in (False,True,'joint'):raise ValueError('Unknown cuff preset')
    name='joint_defaults.json' if reflect=='joint' else 'reflect_defaults.json' if reflect else 'sb_defaults.json'
    params=json.loads(Path(__file__).with_name(name).read_bytes())
    cfg=nonlinear_tree(model(data,'tree_cycle'),params)
    z,n=cfg['domains']
    root=next(m for m in z['config']['modules'] if m['name']=='root_R')
    root['R']*=params['root']
    z['port_admittance_m3_pa_s'][0]/=params['root']
    sub,arm=[n['config']['network'][i] for i in (18,20)]
    sub['M']=params['subcells']
    arm.update(cuff_offset_m=sub['L']-params['sb'],liang_level=level,relaxation=True,
               R0=.00155*math.sqrt(area_ratio(80,0)/area_ratio(80,level)))
    fit(arm,8)
    cfg['settings'].update(macro_dt_s=.0025,field_stride=1)
    if reflect:
        from reflection import apply
        return apply(cfg,taper=params['taper'],transfer=params['transfer'],gamma_sb=params['gamma_sb'])
    return cfg

def write(data,folder):
    folder.mkdir(exist_ok=True,parents=True)
    for level in range(6):
        (folder/f"loop_tree_joint{level}_nl.json").write_text(json.dumps(sb_tree(data,level,'joint'),indent=2,allow_nan=False),encoding="utf8")
        (folder/f"loop_tree_reflect{level}_nl.json").write_text(json.dumps(sb_tree(data,level,True),indent=2,allow_nan=False),encoding="utf8")
        (folder/f"loop_tree_sb{level}_nl.json").write_text(json.dumps(sb_tree(data,level),indent=2,allow_nan=False),encoding="utf8")
    for name in NAMES:
        (folder/("loop_"+name+".json")).write_text(json.dumps(model(data,name),indent=2,allow_nan=False),encoding="utf8")
    # Keep the original inputs as explicit controls. The desktop mixed jobs
    # use a fitted grid, with one face at each physical bladder edge.
    for name,index in (("quick",1),("tree_cycle",20)):
        cfg=model(data,name)
        fit(cfg['domains'][1]['config']['network'][index],4)
        (folder/("loop_"+name+"_fit.json")).write_text(json.dumps(cfg,indent=2,allow_nan=False),encoding="utf8")
        if name=="tree_cycle":
            params=json.loads(Path(__file__).with_name("cal_defaults.json").read_bytes())
            calibrated_tree(cfg,params)
            (folder/"loop_tree_cycle_cal.json").write_text(json.dumps(cfg,indent=2,allow_nan=False),encoding="utf8")
    params=json.loads(Path(__file__).with_name("nonlinear_defaults.json").read_bytes())
    for name in ("tree_cycle","long3","quick"):
        cfg=model(data,name)
        z,n=(d["config"] for d in cfg["domains"])
        if name=="tree_cycle":
            nonlinear_tree(cfg,params)
        elif name=="quick":
            n["Cuff"].update(params["gas"])
            n["network"][1]["transmission"]=params['eta']
            fit(n["network"][1],4)
        else:
            z["modules"][0].update(params["gas"])
            next(u for u in z["modules"] if u.get("name")=="feed")["transmission"]=params["eta"]
        (folder/("loop_"+name+"_nl.json")).write_text(json.dumps(cfg,indent=2,allow_nan=False),encoding="utf8")

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("data",type=Path)
    p.add_argument("folder",type=Path)
    a=p.parse_args()
    write(a.data,a.folder)
