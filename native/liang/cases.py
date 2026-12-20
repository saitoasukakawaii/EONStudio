"""Liang cuff benchmarks. Generate YAML as JSON (a YAML subset). SI for 1D."""
import json
import math
from pathlib import Path

MM = 133.322
SLOPES = [.5,1,2,3,4,5]
BENDING = [.39,1.54,6.17,13.89,24.69,38.58]
POWERS = [1.36,.9,.55,.39,.29,.22]

def area_ratio(p,level):
    lo,hi=1e-8,20.
    for _ in range(75):
        r=(lo+hi)/2
        if wall(r,level)[0]<p: lo=r
        else: hi=r
    return (lo+hi)/2

def wall(r,level):
    s,b,c=SLOPES[level],BENDING[level],POWERS[level]
    return (13.51*math.expm1(s*(r-1))+b*(1-r**(-c)),
            13.51*s*math.exp(s*(r-1))+c*b*r**(-c-1))

def matched(radius,beta,pd,level=0,cut=60.):
    """Match tube value and derivative at cut (mmHg). No fitted human data."""
    tangent=(beta/MM+cut-pd/MM)/2
    if not (0<cut<tangent and radius>0 and beta>0 and 0<=level<=5):
        raise ValueError("No positive arterial matching state")
    def error(r):
        p,d=wall(r,level)
        return r*d*cut/p-tangent
    # Larger root keeps an extended nonlinear inflation region.
    hi=1+20/SLOPES[level]
    if error(hi)<=0: raise ValueError("Matching state outside supported range")
    lo=hi
    while lo>1.00001 and error(lo)>0:
        hi,lo=lo,1+(lo-1)*.97
    if error(lo)>0: raise ValueError("No tangency for this artery. Lower cut_mmhg.")
    for _ in range(70):
        r=(lo+hi)/2
        if error(r)<0:lo=r
        else:hi=r
    return dict(R0=radius*(1+(cut*MM-pd)/beta)/math.sqrt(r),
                join_ratio=r,wall_scale=cut/wall(r,level)[0],relaxation=False)

def schedule(peak=160.,slow=False):
    return dict(start_s=1,inflate_s=5 if slow else 2,hold_s=2 if slow else 1,
                deflate_s=peak/2.5 if slow and peak else 3,peak_mmhg=peak,bladder="liang2013")

def network(name,cycles,monitor=True,cfl=.38):
    return dict(project_name=name,outputDir="results_"+name,write_results=["A","P","Q","C"],
        blood=dict(rho=1060,mu=.004),solver=dict(Ccfl=cfl,Period=1,cycles=cycles,
        outputCycles=0,OUTPUTNSTEP=6,junctionRiemann=True,cuffMonitor=monitor))

def reflection(rt):
    cfg=network("closed" if rt else "open",5,False)
    cfg["blood"]["mu"]=1060*4.5e-6
    cfg["solver"]["junctionRiemann"]=False
    cfg["solver"]["reflectionMonitor"]=True
    def tube(name,s,t,l,r,m):
        return dict(label=name,sn=s,tn=t,L=l,M=m,R0=r,E=397500,hR=.1,Pd=80*MM,
                    Pinit=80*MM,gamma_profile=2,viscoelastic=True)
    cfg["network"]=[dict(tube("proximal",1,2,.09,.01246,18),inlet="Q",**{"inlet file":"liang_flow.txt"}),
        dict(tube("descending",2,3,.448,.01246,90),outletType="reflection",RT=.37,reflection_about_pd=True),
        dict(tube("brachial",2,4,.25,.00425,50),outletType="reflection",RT=rt,reflection_about_pd=True)]
    return cfg

def arm(level=0,peak=160.,style="liang",slow=False,m=41,cfl=.38):
    protocol=schedule(peak,slow)
    cycles=math.ceil(sum(protocol[x+"_s"] for x in ("start","inflate","hold","deflate"))+1)
    cfg=network(style,cycles,style!="reference",cfl)
    pd=95*MM
    radius=.00155*math.sqrt(area_ratio(95,0))
    def tube(label,s,t,l,n):
        return dict(label=label,sn=s,tn=t,L=l,M=n,R0=radius,E=500000,hR=.1,
                    Pd=pd,Pinit=pd,gamma_profile=2,wellBalancedArtery=True)
    center=tube("brachial",2,3,.205,m)
    if style!="reference":
        cfg["Cuff"]=protocol
        cfg["solver"]["cuffIterate"]=True
        if slow:cfg["outputDir"]="results_slow"
        center=dict(label="brachial",sn=2,tn=3,L=.205,M=m,R0=.00155,vesselType="cuff",
                    Pinit=pd,liang_level=level,transmission=1,gamma_profile=2,
                    cuff_length_m=.16,delta_m=.0225,cuff_offset_m=-.0225)
        if style=="matched":center.update(matched(radius,50000/.75,pd,level))
    cfg["network"]=[dict(tube("proximal",1,2,.10,20),inlet="P",**{"inlet file":"liang_pressure.txt"}),
                    center,dict(tube("distal",3,4,.1,20),outletType="resistance",R1=6.e9,Pout=666.61)]
    return cfg

def wk3(**options):
    cfg=arm(**options)
    cfg["network"][-1].update(outletType="wk3",R1=2.e8,R2=5.8e9,Cc=1.5e-10,Pc_init=95*MM)
    cfg["outputDir"]="results_wk3"
    return cfg

def lumped(level=0,peak=160.,slow=False):
    proto=schedule(peak,slow)
    proto["adaptive_rtol"]=1e-6
    v0=math.pi*.00155**2*.16*1e6
    area=v0*1e-6/.16*area_ratio(95,level)
    resistance=8*math.pi*.004*.16/area**2/MM/1e6
    return dict(title="Liang 2013 reduced arm",hr=60,integrator="rk4",steps_per_cycle=2000,
            max_cycles=math.ceil(sum(proto[x+"_s"] for x in ("start","inflate","hold","deflate"))+5),
            modules=[dict(type="Cuff",**proto),dict(type="Pressure",name="reservoir",P=95),
            dict(type="R",name="feed",R=1,to="pulse",**{"from":"reservoir"}),
            dict(type="Chamber",name="pulse",activation="cosine",Vinit=9.5,Ep=10,Ea=.01,Pactive=40,start=0,rise=.15,fall=.4),
            dict(type="CuffSegment",name="brachial",V0=v0,Pinit=95,R=resistance,liang_level=level,
                 transmission=1,to="distal",**{"from":"pulse"}),
            dict(type="Junction",name="distal"),
            dict(type="R",name="bed",R=6.e9/1e6/MM,to="palm",**{"from":"distal"}),
            dict(type="Pressure",name="palm",P=5)])

def split(segment,cells):
    """Distribute the existing 16 cm segment. V0 and R remain totals."""
    if type(cells)!=int or cells<3 or cells>63 or cells%2==0:
        raise ValueError("Expected an odd cell count in [3,63]")
    r=area_ratio(segment["Pinit"]-segment.get("Pext",0),segment["liang_level"])
    area=segment["V0"]*1e-6*r/.16
    segment.update(cells=cells,edge_ratio=.0225/.16,inertance=1060*.16/area/MM/1e6)

def segmented(level=0,peak=160.,cells=7,slow=False):
    cfg=lumped(level,peak,slow)
    split(cfg["modules"][4],cells)
    return cfg

def closure(segment,thresholds):
    closed,opened=thresholds
    if not 0<closed<opened<1:
        raise ValueError("Expected 0 < contact_ratio < open_ratio < 1")
    segment.update(contact_ratio=closed,open_ratio=opened,contact_face=segment["M"]//2)

def contact(m=42,thresholds=(.15,.23),**kwargs):
    cfg=arm(m=m,**kwargs)
    cfg["outputDir"]="results_contact"
    closure(cfg["network"][1],thresholds)
    return cfg

def write(folder):
    folder=Path(folder)
    folder.mkdir(parents=True,exist_ok=True)
    for name,cfg in [("open",reflection(0)),("closed",reflection(1)),("liang",arm()),
                     ("matched",arm(style="matched")),("reference",arm(style="reference")),
                     ("wk3",wk3()),("lumped",lumped()),("slow",arm(slow=True)),
                     ("segmented",segmented()),("contact",contact())]:
        (folder/("liang_"+name+".yaml")).write_text(json.dumps(cfg,indent=2),encoding="utf8")
    (folder/"liang_flow.txt").write_text("".join(f"{i/400:g} {4e-4*math.sin(math.pi*i/132)**2 if i<132 else 0:.13g}\n" for i in range(401)))
    (folder/"liang_pressure.txt").write_text("0 11998.98\n0.08 14665.42\n0.16 15998.64\n0.32 13465.522\n0.42 13865.488\n0.65 12665.59\n1 11998.98\n")

if __name__=="__main__":
    import sys
    write(sys.argv[1])

