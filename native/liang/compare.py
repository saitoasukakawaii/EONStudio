"""Compare solver waveforms to the supplied 2012/2013 figure samples, offline."""
from pathlib import Path
import json,csv,sys
import numpy as np
from paper12 import peaks
from loop_cases import NAMES
from oscillations import highpass

root=Path(sys.argv[1])
def load(key):
    return json.loads((root/(key+".json")).read_bytes())
def array(key):
    return np.loadtxt(root/(key+".csv"),delimiter=",",skiprows=1,ndmin=2)
def read(key):
    with (root/(key+".csv")).open(newline="") as f:return list(csv.DictReader(f))
def save(name,head,data):
    with (root/(name+".csv")).open("w",newline="",encoding="utf8") as f:
        w=csv.writer(f);w.writerow(head);w.writerows(data)
refinement=("mesh41","mesh61","mesh81","halfstep")
cases={k:load(k) for k in (*NAMES,*refinement)}
reference=array("paper_traces")
sweep=[]
for key,title in zip(("Lda","Lbr","RT","T"),("降主动脉长","肱动脉长","末端反射系数","心动周期")):
    target=[r for r in read("paper_markers") if r["variable"]==key]
    model=[r for r in read("estimate12_sweep") if r["variable"]==key]
    assert len(target)==len(model)==12
    for a,b in zip(target,model):
        assert abs(float(a['value'])-float(b['value']))<1e-5
    valid=[(a,b) for a,b in zip(target,model) if b['dt_s']]
    mae=lambda col:float(np.mean([abs(float(a[col])-float(b[col])) for a,b in valid]))
    sweep.append([title,len(valid),mae("dt_s")*1000,mae("BAIx_pct")])
save("sensitivity_errors",["variable","resolved","mae_ms","mae_BAIx_points"],[[k,*r[1:]] for k,r in zip(("Lda","Lbr","RT","T"),sweep)])
tracks=[]
for k,y,ref in (("paper12_closed",array("paper12_closed"),1),("estimate12_closed",array("estimate12_closed"),1),
                *((k,array(k+"_beat31"),3) for k in ("level0",*refinement))):
    x=reference[:,0];z=reference[:,ref]
    r=peaks(x,z);s=peaks(y[:,0],y[:,1])
    # Quantify raw amplitude and timing, without phase alignment or peak matching.
    ye=np.interp(x,y[:,0],y[:,1])
    tracks.append([k,np.ptp(z),np.ptp(y[:,1]),r[2]*1000,s[2]*1000 if s else None,r[3],s[3] if s else None,
                   np.sqrt(np.mean((z-ye)**2)),np.corrcoef(z,ye)[0,1]])
save("waveform_errors",["case","paper_pp_mmhg","model_pp_mmhg","paper_dt_ms","model_dt_ms","paper_BAIx_pct",
     "model_BAIx_pct","unaligned_rmse_mmhg","unaligned_pearson"],tracks)
lev=[]
for k in [*("level"+str(i) for i in range(6)),*refinement]:
    m=cases[k]
    p=m["beat31_peaks"]
    lev.append([k,m["beat31_mean"],m["beat31_pp"],p[2]*1000 if p else None,p[3] if p else None,
                m["beat31_pearson"],m["beat31_calibrated_rmse"],m["last_cycle_change"]])
save("stiffness",["case","operating_mmhg","pp_mmhg","dt_ms","BAIx_pct","proximal_r","calibrated_rmse_mmhg","last_cycle_max_delta_mmhg"],lev)
keys=["case","arteries","seconds","accepted","rejected","peak_mmhg","drift_ml","max_interface_residual_ml","max_interval_residual_ml","displacement_error_ml"]
audit=[[m[k] for k in keys] for m in cases.values()]
save("validation",keys,audit)
panels=[]
def plot(group,title,x,y,*lines):
    panels.append([group,title,x,y,*lines])
def line(name,a,x,y,step=1):
    p=a[::step][:,[x,y]]
    return [name,p.round(7).tolist()]
f=array("tree_slow_beats")
c=array("tree_slow_cuff")
sensitivity=[]
for source,bp in [("加载前 7–10 s",f[7:10]),("无加载 37–40 s",array("tree_rest_beats")[-3:])]:
    pressure=bp.mean(axis=0)[[4,3]]
    for cutoff in (.1,.15,.25,.4):
        hp=np.array(highpass(c[:,1].tolist(),400,cutoff)).reshape(-1,400)
        pp=np.ptp(hp,axis=1)[20:91][::-1]
        x=f[20:91,1][::-1]
        ratios=np.interp(pressure,x,pp/pp.max())
        sensitivity.append([source,cutoff,*pressure,*ratios,x[pp.argmax()]])
assert np.allclose(sensitivity[1][4:6],[cases['tree_slow']['sys_ratio'],cases['tree_slow']['dia_ratio']],atol=1e-6)
save("signal_sensitivity",["reference","cutoff_hz","sbp","dbp","sys_ratio","dia_ratio","peak_at"],sensitivity)
plot(1,"加载、放气与卸压","时间 / s","mmHg",line("实际压力",c,0,1,12),line("指令",c,0,5,12))
plot(1,"左肱动脉袖带中心","每拍起点 / s","mL / 拍",line("净通过量",f,0,12))
for col,title,unit in ((2,"放气期袖带振荡包络","峰峰值 / mmHg"),(7,"中心截面搏动","面积极差 / cm²")):
    plot(1,title,"平均袖带压 / mmHg",unit,*[line(label,array(k+"_beats")[20:91][::-1],1,col)
            for label,k in (("55 段","tree_slow"),("3 段","slow"))])
v=array("tree_slow_fields")
plot(1,"左右心室容积","时间 / s","mL",line("左室",v[900:1801],0,8),line("右室",v[900:1801],0,9))
plot(1,"体循环动脉树收支","每拍起点 / s","mL / 拍",line("根部流入",f,0,13),line("外周流出",f,0,14))
h=array('level0_beat31')
plot(2,"2013 图 7c · 超收缩压振荡","拍内时间 / s","mmHg",line("图中曲线",reference,0,3),line("21 单元",h,0,1),line("41 单元",array('mesh41_beat31'),0,1))
plot(2,"压力校准 · 31–32 s","拍内时间 / s","mmHg",line("近端肱动脉",h,0,2),line("校准后袖带",h,0,3))
plot(2,"空间加密 · 超收缩压振荡","拍内时间 / s","mmHg",*[line(k[4:]+" 单元",array(k+"_beat31"),0,1) for k in refinement[:3]])
plot(2,"空间加密 · 峰峰值","肱动脉单元数","mmHg",["0 级",[[n,r[2]] for n,r in zip([21,41,61,81],[lev[0],*lev[6:9]])]],
     ["图 7c",[[n,float(np.ptp(reference[:,3]))] for n in [21,81]]])
profiles=[]
for k in ("level0","mesh41","mesh61","mesh81"):
    a=array(k+"_profile")
    dv=a[:,4]
    i=np.argmax(dv)
    profiles.append([len(a),422/len(a),cases[k]["covered_cells"],a[i,0]*1000,dv[i],100*dv[i]/dv.sum(),
                     cases[k]["beat31_pp"]])
save("spatial_check",["cells","dx_mm","covered","largest_at_mm","largest_pp_ml","share_of_sum_of_ranges_pct","pp_mmhg"],profiles)
for i,name,unit in [(3,"双峰间隔","ms"),(4,"肱动脉增强指数","%")]:
    plot(2,name,"局部刚度等级",unit,["固定全身参数",[[j,round(t[i],4)] for j,t in enumerate(lev[:6]) if t[i]!=None]])
for k,j,label in (("open",2,"开放端 · 用于估计入口"),("closed",1,"闭塞端 · 独立预测")):
    plot(3,"2012 图 5 · "+label,"拍内时间 / s","mmHg",line("图中曲线",reference,0,j),
        line("估计入口",array("estimate12_"+k),0,1,10),line("正弦平方入口",array("paper12_"+k),0,1,10))
g=array("paper12_gaussian")
plot(3,"2012 图 6 · 高斯脉冲","时间 / s","mmHg",line("肱动脉末端",g,0,1,3),line("中部",g,0,3,3))
plot(3,"2012 图 7 · 心动周期扫描","心动周期 / s","峰间隔 / ms",*[[label,[[float(r["value"]),1000*float(r["dt_s"])]
     for r in read(k) if r["variable"]=="T" and r["dt_s"]]] for label,k in (("论文标记","paper_markers"),("估计入口","estimate12_sweep"))])
for k,title in (("long3","三腔"),("long7","七腔")):
    a=array(k+"_cells")
    plot(4,"0D "+title+" · 充盈与复张","时间 / s","V / Vb",line("近端",a,0,1,5),
         line("中心",a,0,a.shape[1]//2,5),line("远端",a,0,-1,5))
def fmt(x):
    if x is None:return "—"
    if isinstance(x,(str,int)):return str(x)
    return f"{x:.3g}" if abs(x)<.001 else f"{x:.4f}".rstrip("0").rstrip(".")
def table(header,rows):
    return ('<div class="scroll"><table><thead><tr>'+''.join("<th>"+a+"</th>" for a in header.split("|"))+
            "</tr></thead><tbody>"+''.join('<tr>'+''.join("<td>"+fmt(x)+"</td>" for x in row)+"</tr>" for row in rows)+"</tbody></table></div>")
m=cases["tree_slow"]
ratios=[["Liang 2013","—","—","—","—",.53,.82]]
for k in ("tree_slow","slow"):
    q=cases[k]; ratios.append([k,q["pre_sbp"],q["pre_dbp"],q["pre_mean"],q["envelope_peak_at"],q["sys_ratio"],q["dia_ratio"]])
values={
    "panels":json.dumps(panels,ensure_ascii=False,allow_nan=False,separators=(',',':')),
    "ratios":table("模型|SBP|DBP|MAP|包络峰所在压力|收缩压比|舒张压比",ratios),
    "filters":table("参考窗口|截止频率 / Hz|SBP|DBP|收缩压比|舒张压比|包络峰所在压力",sensitivity),
    "levels":table("算例|工作压|峰峰值|Δt / ms|BAIx / %|近端相关系数|校准 RMSE|末两拍最大压差",lev),
    "wave":table("算例|论文峰峰值|模拟峰峰值|论文 Δt / ms|模拟 Δt / ms|论文 BAIx / %|模拟 BAIx / %|RMSE|相关系数",tracks),
    "sweep":table("变量|可识别点数 / 12|Δt 平均绝对误差 / ms|BAIx 平均绝对误差 / 百分点",sweep),
    "audit":table("算例|血管段|秒|接受步|拒步|实际峰压|血量漂移 / mL|接口残差 / mL|区间残差 / mL|排量误差 / mL",audit),
    "spatial":table("单元数|步长 / mm|袖带内单元|最大波动位置 / mm|单元容积极差 / mL|占各单元极差之和 / %|袖带峰峰值",profiles),
    "fd":fmt(load("predictor")["pressure_pa"]),"drift":fmt(m["drift_ml"]),
    "arm":" → ".join(fmt(m[key]) for key in ("pre_arm_ml","plateau_arm_ml","return_arm_ml")),
    "recovery":"、".join(fmt(cases[k]["distal_reopen_s"]) for k in ("long3","long7")),
}
html=Path(__file__).with_name("loop_report.html").read_text(encoding="utf8")
for key,value in values.items():html=html.replace("@@"+key+"@@",value)
assert "@@" not in html
(root/"report.html").write_text(html,encoding="utf8")

