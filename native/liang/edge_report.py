"""Measure temporal, spatial and model errors separately. No phase or amplitude fitting."""
from pathlib import Path
import json,csv,sys,math
import numpy as np
from paper12 import peaks
from edge_study import GROUPS,NAMES
from edge_static import study

def render(folder):
    def arr(name):
        return np.loadtxt(folder/(name+".csv"),skiprows=1,delimiter=",",ndmin=2)
    def read(name):
        with (folder/(name+".csv")).open(encoding="utf8",newline="") as f:return list(csv.DictReader(f))
    def write(name,headers,rows):
        with (folder/(name+".csv")).open("w",encoding="utf8",newline="") as f:
            w=csv.writer(f);w.writerow(headers.split());w.writerows(rows)
    def fmt(x):
        if x is None:return "—"
        if isinstance(x,str):return x
        if 0<abs(x)<.001:return f'{x:.3g}'
        return f'{x:.4f}'.rstrip('0').rstrip('.')
    def table(headers,rows):
        body="".join("<tr>"+''.join("<td>"+fmt(v)+"</td>" for v in row)+"</tr>" for row in rows)
        return '<div class="scroll"><table><thead><tr>'+''.join("<th>"+v+"</th>" for v in headers.split("|"))+'</tr></thead><tbody>'+body+'</tbody></table></div>'
    def line(label,a,y=1,x=0):
        return [label,np.array(a)[:,[x,y]].round(8).tolist()]
    plots=[]
    def plot(group,title,x,y,*curves):
        plots.append([group,title,x,y,*curves])
    study(folder)
    d={k:json.loads((folder/(k+'.json')).read_bytes()) for k in NAMES}
    waves={k:arr(k+"_beat31") for k in d if "beat31_pp" in d[k]}
    def rms(x):return float(np.sqrt(np.mean(x*x)))
    refs=arr("paper_traces")
    span=refs[:,0]
    fine=GROUPS['edge'][-1]
    def diff(a,b):
        if not np.array_equal(waves[a][:,0],waves[b][:,0]):raise ValueError("unaligned samples")
        return waves[a][:,1]-waves[b][:,1]
    def metrics(k):
        y=d[k];pair=y["beat31_peaks"]
        fields=arr(k+"_profile")
        return [k,len(fields),22.5/int(k.split("_")[-1]),y["beat31_pp"],
             1000*pair[2] if pair else None,pair[3] if pair else None,
             100*max(fields[:,4])/sum(fields[:,4]),rms(diff(k,fine)),y["last_cycle_change"]]
    grid=[metrics(k) for k in GROUPS["edge"]]
    gridhead="case cells edge_dx_mm pp_mmhg dt_ms BAIx_pct cell_share_pct rmse_finest_mmhg cycle_change_mmhg"
    write("grid",gridhead,grid)
    def change(a,b):
        e=diff(a,b)
        return [a,b,abs(d[a]["beat31_pp"]-d[b]["beat31_pp"]),rms(e),
                100*rms(e)/rms(waves[b][:,1]),max(abs(e)),
                d[a]["final_arm_ml"],d[b]["final_arm_ml"]]
    pairs=[("pulse_4","half_4"),("hll_4","pulse_4"),("global_2","pulse_4"),("pulse_4","global_8"),
           ("global_8","pulse_8"),("pulse_2","pulse_4"),("pulse_4","pulse_8"),("pulse_6","pulse_12"),
           ("pulse_8","pulse_10"),("pulse_10","pulse_12")]
    changes=[change(a,b) for a,b in pairs]
    write('grid_changes','a b abs_delta_pp_mmhg rmse_mmhg relative_l2_pct linf_mmhg a_last_arm_ml b_last_arm_ml',changes)
    orders=[]
    for label,abc in (("全肱动脉",GROUPS["whole"]),("仅过渡区",("pulse_2","pulse_4","pulse_8"))):
        u,v=diff(*abc[:2]),diff(*abc[1:])
        orders.append([label,rms(u),rms(v),math.log2(rms(u)/rms(v)),float(u@v/np.linalg.norm(u)/np.linalg.norm(v))])
    write("observed_orders","series coarse_difference_mmhg fine_difference_mmhg log2_ratio cosine",orders)
    plot(1,"超收缩压振荡 · 31–32 s","拍内时间 / s","mmHg",*[line(f"K = {j}",waves[f"pulse_{j}"]) for j in (4,8,12)])
    plot(1,"袖带振荡峰峰值","每半个过渡带的单元数 K","mmHg",
         ["边缘加密",[[j,r[3]] for j,r in zip(range(2,13,2),grid)]],
         ["全肱动脉加密",[[n,d[k]["beat31_pp"]] for n,k in zip((2,4,8),GROUPS["whole"])]])
    def edge(k):
        a=arr("pulse_"+str(k)+"_profile")
        a[:,0]*=1000
        return line(f"K = {k}",a[(a[:,0]>-100)&(a[:,0]<-50)],4)
    plot(1,"近端边缘 · 各单元容积极差","距中心 / mm","mL",edge(4),edge(8),edge(12))
    plot(1,"同一网格的通量与时间步对照","拍内时间 / s","mmHg",line("阻力修正",waves['pulse_4']),
         line("普通 HLL",waves["hll_4"]),line("半宏步",waves["half_4"]))
    stiff=[]
    for j,k in enumerate(GROUPS["stiffness"]):
        p=d[k]["beat31_peaks"]
        stiff.append([j,d[k]["beat31_mean"],d[k]["beat31_pp"],1000*p[2] if p else None,p[3] if p else None,
               d[k]["beat31_pearson"],d[k]["beat31_calibrated_rmse"],d[k]['last_cycle_change']])
    write("stiffness","level operating_mmhg pp_mmhg dt_ms BAIx_pct near_r calibrated_rmse_mmhg cycle_change_mmhg",stiff)
    pulseRows=[]
    pr=peaks(span,refs[:,3])
    pulseRows.append(["图 7c",np.ptp(refs[:,3]),1000*pr[2],pr[3],None,None])
    for name in ('pulse_4','pulse_8','pulse_12'):
        signal=waves[name]
        ref=np.interp(signal[:,0],span,refs[:,3])
        p=d[name]["beat31_peaks"]
        pulseRows.append([name,np.ptp(signal[:,1]),1000*p[2] if p else None,p[3] if p else None,
            rms(signal[:,1]-ref),float(np.corrcoef(signal[:,1],ref)[0,1])])
    write("figure7c","trace pp_mmhg dt_ms BAIx_pct unaligned_rmse_mmhg unaligned_r",pulseRows)
    plot(2,"2013 图 7c · 原始时间轴","拍内时间 / s","mmHg",line("论文",refs,3),line("K = 12",waves[fine]))
    plot(2,"体内压力与校准袖带波 · K = 12","拍内时间 / s","mmHg",line("近端肱动脉",waves[fine],2),line("校准后",waves[fine],3))
    for col,title,unit in ((3,"双峰间隔","ms"),(4,"肱动脉增强指数","%")):
        plot(2,title,"局部壁律等级",unit,["K = 4",[[r[0],r[col]] for r in stiff if r[col]!=None]])
    release=[]
    env=[]
    figure=arr('fig6c_beats')
    sbp,map_ref,dbp=arr('fig6c_markers')[0]
    a_ref=figure[figure[:,4].argmax()]
    targets=np.array([sbp,dbp])
    ref_ratios=np.interp(targets,figure[::-1,1],figure[::-1,5])
    aligned=[["图 6c 读图",*ref_ratios,0.,0.]]
    for n,k in enumerate(GROUPS["release"],2):
        z=d[k]
        release.append([k,z['pre_sbp'],z['pre_dbp'],z['pre_mean'],z['envelope_peak_at'],z['maximum_pp'],z['sys_ratio'],z['dia_ratio']])
        a=arr(k+"_beats")[20:91][::-1]
        predicted=np.interp(figure[:,1],a[:,1],a[:,2])
        raw=rms(predicted-figure[:,4])
        rel=rms(predicted/max(a[:,2])-figure[:,5])
        aligned.append([k,*np.interp(targets,a[:,1],a[:,2]/max(a[:,2])),raw,rel])
        a[:,2]/=max(a[:,2])
        env.append(line(f"K = {n}",a,2,1))
    write('release','case sbp dbp mean peak_position_mmhg maximum_pp_mmhg systolic_ratio diastolic_ratio',release)
    write('figure6_errors','case ratio_at_ref_sbp ratio_at_ref_dbp amplitude_rmse_mmhg normalized_rmse',aligned)
    release.append(["图 6c 读图",sbp,dbp,map_ref,a_ref[1],a_ref[4],*ref_ratios])
    fitted=arr("slow_4_beats")[20:91][::-1]
    plot(3,"2013 图 6c · 同压比较","实际袖带压 / mmHg","峰峰值 / mmHg",
        line("论文图线",figure[::-1],4,1),line("K = 4",fitted,2,1))
    plot(3,"2013 图 6c · 同压归一化比较","实际袖带压 / mmHg","幅值比",
        line("论文图线",figure[::-1],5,1),env[-1])
    plot(3,"放气包络 · 各网格按自身峰值归一化","实际袖带压 / mmHg","幅值比",*env)
    a=arr("slow_4_beats")
    plot(3,"袖带中心通过量 · K = 4","时间 / s","mL / 拍",line("每拍净通过量",a,12))
    plot(3,"左肱动脉近端压力 · K = 4","时间 / s","mmHg",line("收缩压",a,4),line("舒张压",a,3),line("袖带工作压",a,1))
    plot(3,"体循环动脉树收支 · K = 4","时间 / s","mL / 拍",line("根部",a,13),line("末端合计",a,14))
    # Closed trace is held out from inlet inference.
    er=[]
    for k in ("reference","paper12_closed","estimate12_closed"):
        t,y=(span,refs[:,1]) if k=="reference" else arr(k)[:,0:2].T
        p=peaks(t,y)
        er.append([k,max(y),1000*p[2],p[3],rms(np.interp(span,t,y)-refs[:,1])])
    write("reflection","trace peak_mmhg dt_ms BAIx_pct rmse_mmhg",er)
    sensitivity=[]
    for key in ('Lda','Lbr','RT','T'):
        m=[r for r in read("paper_markers") if r['variable']==key]
        z=[r for r in read("estimate12_sweep") if r['variable']==key]
        if len(m)!=12 or len(z)!=12 or any(abs(float(a["value"])-float(b["value"]))>1.e-5 for a,b in zip(m,z)):
            raise ValueError(key)
        valid=[(a,b) for a,b in zip(m,z) if b["dt_s"]]
        error=lambda c:float(np.mean([abs(float(a[c])-float(b[c])) for a,b in valid]))
        sensitivity.append([key,len(valid),error("dt_s")*1000,error("BAIx_pct")])
    write("sensitivity","variable resolved mae_dt_ms mae_BAIx_points",sensitivity)
    plot(4,"2012 图 5 · 闭塞端压力","拍内时间 / s","mmHg",line("图线",refs,1),
         line("估计入口",arr('estimate12_closed')[::10]),line("合成入口",arr("paper12_closed")[::10]))
    g=arr('paper12_gaussian')
    plot(4,"2012 图 6 · 高斯脉冲","时间 / s","mmHg",line("末端",g[::4]),line("中段",g[::4],3))
    records=read("balance")
    selected=[r for r in records if r["case"]=="pulse_4" and r["level"]=="0" and r["cuff_mmhg"]=="180"]
    q={r["dual_resistance"]:float(r["ratio"]) for r in selected}
    auditkeys="case seconds accepted rejected local_steps drift_ml max_interface_residual_ml displacement_error_ml"
    audit=[[r[k] for k in auditkeys.split()] for r in d.values()]
    write("audit",auditkeys,audit)
    values=dict(
        panels=json.dumps(plots,ensure_ascii=False,separators=(',',':'),allow_nan=False),
        grid=table("算例|单元总数|边缘步长 / mm|峰峰值|Δt / ms|BAIx / %|最大单元占比 / %|相对 K12 的 RMSE|末两拍最大差",grid),
        changes=table("A|B|峰峰值差|波形 RMSE|相对 L² / %|最大绝对差|A 末拍净流量|B 末拍净流量",changes),
        orders=table("加密范围|2→4 波形差|4→8 波形差|差值比的 log₂|两差向量余弦",orders),
        paper=table("超收缩压试验|峰峰值|Δt / ms|BAIx / %|波形 RMSE|相关系数",pulseRows),
        stiffness=table("刚度等级|工作压|峰峰值|Δt / ms|BAIx / %|近端相关|校准 RMSE|末两拍最大差",stiff),
        ratios=table("算例|SBP|DBP|MAP|包络峰位置|最大峰峰值|收缩压比|舒张压比",release+[["论文正文",None,None,None,None,None,.53,.82]]),
        aligned=table("算例|118.30 时幅值比|81.16 时幅值比|峰峰值 RMSE|归一化 RMSE",aligned),
        slowValues=" → ".join(fmt(d['slow_4'][key]) for key in ("pre_arm_ml","plateau_arm_ml","return_arm_ml")),
        reflection=table("入口|峰压|Δt / ms|BAIx / %|闭塞端 RMSE",er),
        sensitivity=table("参数|可辨识点数|Δt 平均绝对误差 / ms|BAIx 平均绝对误差 / 百分点",sensitivity),
        audit=table("算例|秒|接受步|拒步|1D 子步|总血量漂移 / mL|接口残差 / mL|气囊排量误差 / mL",audit),
        balance=fmt(max(float(r['flux_error_ml_s']) for r in records)),n=len(records),
        stiffRatio=fmt(q['1']),hllRatio=fmt(q['0']),drift=fmt(max(r["drift_ml"] for r in d.values())),
        lastDelta=fmt(changes[-1][4]),timeDelta=fmt(changes[0][4]),
        systolic=fmt(release[2][-2]),diastolic=fmt(release[2][-1]),
        finepp=fmt(pulseRows[-1][1]),fineDt=fmt(pulseRows[-1][2]))
    shared=Path(__file__).with_name("loop_report.html").read_text("utf8")
    body=Path(__file__).with_name("edge_report.html").read_text("utf8")
    page=shared.split("<header>")[0].replace("袖带加载与闭环血流","边缘网格与强塌陷通量")+body+"<script>"+shared.split("<script>")[1]
    for k,v in values.items():page=page.replace("@@"+k+"@@",str(v))
    if "@@" in page:raise ValueError("unresolved placeholder")
    (folder/"report.html").write_text(page,encoding="utf8")

if __name__=='__main__':render(Path(sys.argv[1]))

