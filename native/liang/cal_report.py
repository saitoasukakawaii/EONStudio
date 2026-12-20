"""Independent comparisons on physical pressure, time and spatial refinement axes."""
import csv,json,sys,html,math
from pathlib import Path
import numpy as np
from paper12 import peaks
from figure11_13 import PRESSURES

REST=('original','unloaded','u3','u4','samevolume','fixed')
RAW=('slow_4','slow_8','slow_12')
CAL=('cal2','cal4','cal8','cal12')
SLOW=RAW+('pressure2','pressure4','gas2','gas4','fixedcal4')+CAL+('calhalf4',)
PULSE=('prpulse4','gaspulse4','etapulse4','calpulse4','calpulse8')
OP=tuple(f'p{k}' for k in PRESSURES)
NAMES=REST+SLOW+PULSE+OP
def rms(a):return float(np.mean(a*a)**.5)
def rel(a,b):return 100*rms(a-b)/rms(b)
def order(y):
    a,b,c=y
    p,q=a-b,b-c
    ratio=rms(p)/rms(q)
    cos=float(p@q/np.linalg.norm(p)/np.linalg.norm(q))
    def f(s):return math.expm1(s*math.log(2))/(-math.expm1(s*math.log(2/3)))
    lo,hi=1.e-5,10.
    observed=None
    if cos>.95 and f(lo)<ratio<f(hi):
        for i in range(45):
            m=(lo+hi)/2
            if f(m)<ratio:lo=m
            else:hi=m
        observed=(lo+hi)/2
    return [rms(p),rms(q),cos,observed]
def render(folder):
    def load(name):return json.loads((folder/(name+'.json')).read_bytes())
    def arr(name):return np.loadtxt(folder/(name+'.csv'),skiprows=1,delimiter=',',ndmin=2)
    def write(name,head,rows):
        with (folder/(name+'.csv')).open('w',newline='',encoding='utf8') as f:
            w=csv.writer(f);w.writerow(head.split());w.writerows(rows)
    def fmt(x):
        if x is None:return '—'
        if isinstance(x,str):return html.escape(x)
        if 0<abs(x)<.001:return f'{x:.3g}'
        return f'{x:.4f}'.rstrip('0').rstrip('.')
    def table(head,rows):
        body=''.join('<tr>'+''.join('<td>'+fmt(v)+'</td>' for v in row)+'</tr>' for row in rows)
        return '<div class="scroll"><table><thead><tr>'+''.join('<th>'+v+'</th>' for v in head.split('|'))+'</tr></thead><tbody>'+body+'</tbody></table></div>'
    panels=[]
    def plot(group,title,x,y,*lines):
        panels.append([group,title,x,y,*lines])
    def line(name,x,y):
        return [name,np.column_stack((x,y)).round(8).tolist()]
    d={key:load(key) for key in NAMES}
    B={k:arr(k+'_beats') for k in NAMES}
    gas=load('gas');tissue=load('tissue')
    sbp,mean,dbp=arr('fig6c_markers')[0]
    bp=[]
    for k in REST:
        u=B[k]
        high,low,avg=u[-3:,[4,3,5]].mean(axis=0)
        bp.append([k,high,low,avg,high-sbp,low-dbp,avg-mean,max(abs(u[-1,3:6]-u[-2,3:6])),
                   d[k]['inventory_m3']*1.e6,u[-3:,13].mean()*60/1000])
    write('bp','case SBP DBP MAP dSBP dDBP dMAP final_change initial_ml tree_L_min',bp)
    plot(1,'无加载闭环 · 最后一拍','拍内时间 / s','肱动脉压 / mmHg',
        *[line(title,m[-101:,0]-39,m[-101:,2]) for title,m in
            [('原参数',arr('original_fields')),('调压后',arr('unloaded_fields')),('等血量',arr('samevolume_fields'))]])
    plot(1,'无加载 · 逐拍稳定过程','时间 / s','mmHg',
         *[line(title,B['unloaded'][:,0],B['unloaded'][:,j]) for title,j in [('收缩压',4),('舒张压',3),('平均压',5)]])
    gg=arr('fig3_fit')
    plot(2,'图 3 · 注气量与静压','注气量 / mL','mmHg',*[line(t,gg[:,0],gg[:,i]) for i,t in enumerate(['图中数据','表 2','重新拟合'],1)])
    plot(2,'图 3 · 模型减去图中数据','注气量 / mL','压力差 / mmHg',line('表 2',gg[:,0],gg[:,2]-gg[:,1]),
         line('重新拟合',gg[:,0],gg[:,3]-gg[:,1]),line('留验',gg[gg[:,4]==0,0],(gg[:,3]-gg[:,1])[gg[:,4]==0]))
    ref=arr('fig6c_beats')
    x,y=ref[:,1],ref[:,4]
    hold=np.arange(len(x))%3==1
    pred=arr('tissue_prediction')
    if not (np.allclose(pred[:,0],x) and np.array_equal(pred[:,2],~hold)):raise ValueError('wrong partition')
    sweep={}; metrics=[]; errrows=[]; timewave={}; grid={}
    for k in SLOW:
        lag=int(d[k]['seconds']-100)
        a=B[k][20+lag:91+lag][::-1]
        p,amp=a[:,1:3].T
        if not (np.all(np.diff(p)>0) and p[0]<min(x) and p[-1]>max(x)):raise ValueError(k)
        sweep[k]=(p,amp)
        r=d[k]
        q=np.interp(x,p,amp)
        i=amp.argmax()
        error=q-y
        ratios=np.interp([sbp,dbp],p,amp)/max(amp)
        metrics.append([k,p[i],amp[i],r['sys_ratio'],r['dia_ratio'],*ratios,rms(error[~hold]),rms(error[hold]),
            rms(error),rms(q/amp[i]-ref[:,5]),r['pre_sbp'],r['pre_dbp'],r['pre_mean'],r['plateau_arm_ml'],r['return_arm_ml']])
        errrows.extend([k,xi,yi,int(tr),z,z-yi] for xi,yi,tr,z in zip(x,y,~hold,q))
        w=arr(k+'_cuff')[(35+lag)*400:(70+lag)*400]
        if not np.allclose(w[:,0],np.arange(1,14001)/400+35+lag,atol=1.e-7,rtol=0):raise ValueError(k)
        timewave[k]=w[:,2]
        grid[k]=np.interp(np.linspace(51.1,134.9,839),p,amp)
    write('fig6c_errors','case peak_at_mmhg peak_pp_mmhg sys_ratio dia_ratio sys_ref dia_ref train_rmse holdout_rmse all_rmse normalized_rmse SBP DBP MAP initial_deflation_ml final_arm_ml',metrics)
    write('fig6c_predictions','case pressure_mmHg paper_pp_mmHg is_training model_pp_mmHg error_mmHg',errrows)
    def curve(k,normal=False):
        p,amp=sweep[k]
        return line(k,p,amp/max(amp) if normal else amp)
    plot(3,'图 6c · 标定步骤的影响','实际袖带压 / mmHg','峰峰值 / mmHg',*[curve(k) for k in ['slow_4','pressure4','gas4']])
    plot(3,'图 6c · 原始振荡幅值','实际袖带压 / mmHg','峰峰值 / mmHg',line('图 6c',x[::-1],y[::-1]),curve('cal4'),curve('cal12'))
    plot(3,'图 6c · 归一化包络','实际袖带压 / mmHg','峰峰值比',line('图 6c',x[::-1],y[::-1]/max(y)),curve('pressure4',True),curve('cal12',True))
    plot(3,'13 个留验压力点 · 模型减去论文','实际袖带压 / mmHg','误差 / mmHg',
         *[line(k,x[hold][::-1],(np.interp(x,*sweep[k])-y)[hold][::-1]) for k in ['pressure4','cal2','cal12']])
    pairs=[]; orders=[]
    for seq in [RAW,CAL,('cal4','calhalf4')]:
        for i,j in zip(seq,seq[1:]):
            a,b=grid[i],grid[j];u,v=timewave[i],timewave[j]
            delta=lambda f:d[i][f]-d[j][f]
            pairs.append([i,j,rms(a-b),rel(a,b),max(abs(a-b)),rms(u-v),rel(u,v),max(abs(u-v)),
                          delta('maximum_pp'),delta('envelope_peak_at'),delta('sys_ratio'),delta('dia_ratio')])
        if len(seq)>2:
            for key,data in (('envelope',grid),('oscillation',timewave)):
                orders.append([seq[-1],key,*order([data[k] for k in seq[-3:]])])
    write('grid','coarse fine envelope_rmse envelope_rel_pct envelope_max osc_rmse osc_rel_pct osc_max dpp dpeak_at dsys ddia',pairs)
    write('grid_order','finest signal rms4_8 rms8_12 cosine conditional_p',orders)
    for seq,title in [(RAW,'原参数'),(CAL[-3:],'标定后')]:
        plot(4,title+' · 固定压力下的包络差','实际袖带压 / mmHg','幅值差 / mmHg',
             *[line(i+' − '+j,np.linspace(51.1,134.9,839),grid[i]-grid[j]) for i,j in zip(seq,seq[1:])])
    plot(4,'慢放气 · 同一拍的原始振荡','拍内时间 / s','振荡 / mmHg',
         *[line(k,np.arange(1,401)/400,timewave[k][19*400:20*400]) for k in CAL[-3:]])
    plot(4,'时间步与空间加密的影响','实际袖带压 / mmHg','幅值差 / mmHg',
         *[line(i+' − '+j,np.linspace(51.1,134.9,839),grid[i]-grid[j]) for i,j in [('cal4','calhalf4'),('cal8','cal12')]])
    seven=arr("paper_traces")
    t=seven[:,0];s=seven[:,3]
    peak=peaks(t,s)
    pulse=[["图 7c",None,np.ptp(s),1000*peak[2],peak[3],None,None,None]]
    waves=[]
    for k in PULSE:
        a=arr(k+'_beat31')
        b=np.interp(a[:,0],t,s)
        q=d[k];pk=q["beat31_peaks"]
        pulse.append([k,q["beat31_mean"],np.ptp(a[:,1]),1000*pk[2] if pk else None,pk[3] if pk else None,
                      rms(a[:,1]-b),np.corrcoef(a[:,1],b)[0,1],q["last_cycle_change"]])
        waves.append(line(k,a[:,0],a[:,1]))
    write("fig7c","case operating_mmhg pp_mmhg dt_ms BAIx_pct rmse_mmhg pearson final_cycle_change",pulse)
    plot(5,'图 7c · 未移动相位或缩放幅值','拍内时间 / s','振荡 / mmHg',line('论文',t,s),waves[0],waves[-1])
    plot(5,'同一 K4 网格 · 气囊、传压及有效顺应性','拍内时间 / s','振荡 / mmHg',*waves[1:4])
    a=arr('calpulse8_fields')
    m=(a[:,0]>=46)&(a[:,0]<=47)
    plot(5,'高压下的肱动脉压力','拍内时间 / s','mmHg',*[line(label,a[m,0]-46,a[m,i]) for i,label in [(2,'近端'),(3,'中心'),(4,'远端')]])
    # No peak aligning. Figure 11 was sampled on the original pressure ramp.
    fig11=arr('fig11')
    f11rows=[]
    for i,target in enumerate([177,91,11],start=1):
        curves=[line("图 11",fig11[:,0],fig11[:,i])]
        for k in ('slow_12','cal12'):
            lag=int(d[k]['seconds']-100)
            a=B[k][15+lag:95+lag]
            closest=a[np.argmin(abs(a[:,1]-target))]
            t0=int(closest[0])
            m=arr(k+'_fields')
            u=m[(m[:,0]>=t0)&(m[:,0]<=t0+1)]
            x=u[:,0]-t0;sim=u[:,2]
            paper=np.interp(x,fig11[:,0],fig11[:,i])
            f11rows.append([k,target,t0,closest[1],paper.max(),sim.max(),paper.min(),sim.min(),
                            rms(sim-paper),np.corrcoef(sim,paper)[0,1]])
            curves.append(line(k,x,sim))
        plot(6,f'图 11 · {target} mmHg 附近的近端动脉压','拍内时间 / s','mmHg',*curves)
    write('fig11_errors','case target_mmhg start_s mean_cuff_mmhg paper_max sim_max paper_min sim_min rmse pearson',f11rows)
    f13rows=[]
    ref13=arr('fig13')
    for i,k in enumerate(OP,start=1):
        q=d[k]
        w=arr(k+'_beat31')
        ref=np.interp(w[:,0],ref13[:,0],ref13[:,i]);sig=w[:,1]
        actual=q['beat31_mean']
        target=int(k[1:])
        f13rows.append([k,target,actual,actual-target,np.ptp(ref),np.ptp(sig),np.ptp(sig)-np.ptp(ref),
            rms(sig-ref),np.corrcoef(sig,ref)[0,1],q['beat31_pearson'],q['last_cycle_change']])
        if target in (180,120,90,60):
            plot(6,f'图 13 · 工作压 {target} mmHg','拍内时间 / s','mmHg',
                 line('图 13',w[:,0],ref),line(k,w[:,0],sig))
    write('fig13_errors','case target_mmhg mean_mmhg target_error paper_pp sim_pp delta_pp wave_rmse wave_pearson prox_pearson last_change',f13rows)
    op=np.array([v[1:] for v in f13rows][::-1])
    plot(6,'图 13 · 十个固定压力工况','工作压 / mmHg','峰峰值 / mmHg',
         line('图 13',op[:,0],op[:,3]),line('标定模型',op[:,1],op[:,4]))

    cols="case accepted rejected local_steps max_substeps drift_ml max_interval_residual_ml max_interface_residual_ml gas_error_ml displacement_error_ml"
    audit=[[d[k].get(v) for v in cols.split()] for k in NAMES]
    write('audit',cols,audit)
    high=max(d[k]["drift_ml"] for k in NAMES)
    nsteps=sum(d[k]["accepted"] for k in NAMES)
    same=bp[-2]
    fixed=bp[-1]
    if max(abs(row[8]-bp[0][8]) for row in (same,fixed))>1.e-6:raise ValueError("initial inventory changed")
    finer=pairs[-2]
    chosen=next(m for m in metrics if m[0]=='cal12')
    ref=arr('fig6c_beats')
    x,y=ref[:,1],ref[:,4]
    sb_ref,db_ref=np.interp([sbp,dbp],x[::-1],ref[::-1,5])
    templ=Path(__file__).with_name('loop_report.html').read_text('utf8')
    top=templ.split('<header>')[0].replace('袖带加载与闭环血流 · Liang 数值对照','闭环血压与袖带耦合 · Liang 2013')
    js=templ.split('<script>')[1].replace('@@panels@@',json.dumps(panels,ensure_ascii=False,allow_nan=False,separators=(',',':')))
    body=f"""<header><div class="inner">EON Studio　/　Liang 2013　·　2026.12.18
<h1>闭环血压与袖带耦合标定</h1>
<p>四腔心、瓣膜、肺循环与静脉回流耦合 55 段动脉和 28 个外周床。采用 60 次/分心率，在左肱动脉施加 16 cm 袖带。</p>
<div class="kpis"><div>无加载 SBP / DBP<b>{bp[1][1]:.2f} / {bp[1][2]:.2f} mmHg</b></div>
<div>静压留验 RMSE<b>{gas['calibrated_holdout_rmse']:.2f} mmHg</b></div>
<div>图 6c 留验 RMSE · K12<b>{chosen[8]:.3f} mmHg</b></div>
<div>K8 → K12 包络差<b>{finer[3]:.2f}%</b></div></div></div></header>
<main><nav><a href="#bp">基线</a><a href="#gas">气囊</a><a href="#coupling">组织与慢放气</a><a href="#grid">网格与时间步</a><a href="#high">高压波形</a><a href="#pressure">多压力对照</a><a href="#mass">守恒</a></nav>
<h2 id="bp">01　无加载闭环</h2>
<p>从图 6c 标线估读 SBP {sbp:.2f}、DBP {dbp:.2f}、MAP {mean:.2f} mmHg。用同一段动脉和相同本构，将外压置零、关闭反馈迭代。在中心上游 12 cm 插值，按最后三拍计算极值和时间平均。K4 为主对照，u3、u4 分别为 K8、K12 的 26 拍检查。其余为 40 拍。</p>
<div class="plots" id="g1"></div>
{table('试验|SBP|DBP|MAP|ΔSBP|ΔDBP|ΔMAP|末两拍最大差|初始显式储血 mL|树入口 L/min',bp)}
<aside>用主动脉根部顺应性和远端阻力拟合 SBP、DBP。MAP 未参与，残差仍为 {bp[1][6]:+.2f} mmHg。初始主动脉压保持 80 mmHg 时储血增加 49.48 mL。samevolume 从下身静脉初始储血中等量扣回，得到 {same[1]:.2f}/{same[2]:.2f} mmHg。固定初始总血量再拟合的 fixed 对照得到 {fixed[1]:.2f}/{fixed[2]:.2f} mmHg。显式储血只计模型中的储血单元。慢放气工况沿用 unloaded 参数。</aside>
<h2 id="gas">02　气囊静压曲线</h2>
<p>图 3 蓝色数据点按原顺序分成 14 个拟合点和 7 个留验点。保留环境压和两个参考容积，用 100 mmHg 的套膜膨胀量及指数重参数化式 (8)–(9)。得到 {gas['calibrated']['sheath_expansion_100_ml']:.3f} mL 和 {gas['calibrated']['sheath_exponent']:.4f}。由论文表 2 直接计算的曲线与图中模型线 RMSE 为 {gas['fig3_published_curve_rmse']:.3f} mmHg。留验数据点 RMSE 从 {gas['original_holdout_rmse']:.3f} 降至 {gas['calibrated_holdout_rmse']:.3f} mmHg。</p>
<div class="plots" id="g2"></div>
<h2 id="coupling">03　组织耦合与图 6c</h2>
<p>原论文按不可压缩组织处理。工程扩展令中心传压和动脉排量反馈共用 η，气囊可用空间再增加 CₜP。用 K2 的 3×3 组闭环扫参，对同一实际压下的幅值作双线性插值，用 26 拍绝对误差求解。η = {tissue['transmission']:.5f}，Cₜ = {tissue['tissue_compliance_ml_mmhg']:.5f} mL/mmHg。局部相对参数雅可比条件数 {tissue['condition_dimless']:.2f}。这些是等效参数，可能吸收管壁、流阻、网格及压力波形误差。</p>
<p>每三拍留出第二拍，13 拍来自同一条论文曲线。图上峰值 {max(y):.3f} mmHg，位于 {x[y.argmax()]:.2f} mmHg。按图上血压插值得到 {sb_ref:.3f} / {db_ref:.3f}，正文给出 0.53 / 0.82。下表同时列出各模型自身血压和固定论文血压下的比值。所有主结果均为完整闭环重算。</p>
<div class="plots" id="g3"></div>
<aside>K12 的收缩比和舒张比为 {chosen[3]:.3f} / {chosen[4]:.3f}，峰位比图 6c 高 {chosen[1]-x[y.argmax()]:.2f} mmHg。固定初始总储血量的 fixedcal4 另作对照。它与 cal4 的 13 点留验 RMSE 相差 {abs(next(r[8] for r in metrics if r[0]=='fixedcal4')-next(r[8] for r in metrics if r[0]=='cal4')):.5f} mmHg。</aside>
{table('工况|峰位|峰峰值|自身收缩比|自身舒张比|图示收缩比|图示舒张比|训练 RMSE|留验 RMSE|全段 RMSE|归一化 RMSE',[m[:11] for m in metrics])}
<small>slow 为沿用原参数、10 s 后开始加压的 100 s 组。pressure、gas、cal 分别为调压、再改气囊、再加组织耦合的 115 s 组。后者先运行 25 s，再用 5 s 充气和 80 s 放气。名义压力下降速率 2.375 mmHg/s，各算例的实际压力由气体方程求解。统一重采样至 400 Hz，双向高通 0.15 Hz，逐拍去均值。</small>
<h2 id="grid">04　过渡带网格收敛与时间步敏感性</h2>
<p>K 是每个 22.5 mm 半过渡带内的单元数。K4、K8、K12 分别有 44、60、76 个左肱动脉单元。其余空间离散固定。包络在 51.1–134.9 mmHg 上每隔 0.1 mmHg 取样。波形覆盖放气开始后 20–55 s，同相位逐点比较。相对 L² 以后一列算例为分母。calhalf4 将 K4 宏步上限从 2.5 减至 1.25 ms，1D 内步仍自适应。</p>
<div class="plots" id="g4"></div>
<p>标定后的 K8 与 K12 相比，包络相对差为 {finer[3]:.3f}%，同相位波形相对差为 {finer[6]:.3f}%。本次加密的差向量方向不一致，不能从差值减小推定固定收敛阶。</p>
{table('A|B|包络 RMSE|相对 %|最大差|波形 RMSE|相对 %|最大差|峰峰值差|峰位差|收缩比差|舒张比差',pairs)}
{table('细网格|指标|K4/8 差 RMS|K8/12 差 RMS|两次差向量余弦|条件估计阶数',orders)}
<small>仅当差向量余弦大于 0.95 且两次 RMS 比值可由同一正阶幂律解释时报告条件估计阶数。局部网格检查无法保证全树或空间连续极限的精度。</small>
<h2 id="high">05　图 7c 独立波形检查</h2>
<p>工作压约为 SBP + 60 mmHg。表中波形取 46–47 s。使用绝对时间轴，未用图 7c 拟合参数。prpulse4 只调血压，gaspulse4 再改气囊，etapulse4 再加 η，calpulse4 和 calpulse8 同时计入 Cₜ。若未检出满足谷深和间隔要求的双峰，相关单元留空。</p>
<div class="plots" id="g5"></div>
<aside>高压振幅仍偏低。在相近工作压下，K4 只加入传压修正时峰峰值为 {pulse[3][2]:.3f} mmHg，再加入恒定组织顺应性后降至 {pulse[4][2]:.3f} mmHg。图 7c 为 {pulse[0][2]:.3f} mmHg。慢放气拟合的组织参数外推到高压区时衰减过强。</aside>
{table('试验|实际工作压|峰峰值|Δt / ms|BAIx %|波形 RMSE|相关系数|末两拍最大差',pulse)}
<h2 id="pressure">06　图 11 与图 13 的压力依赖性</h2>
<p>图 11 是慢放气过程的快照。对每个标示压力，在放气时段内选实际均压最接近的一拍，按 100 Hz 场输出对比绝对动脉压。压力取样点距袖带中心上游 12 cm，可能与论文位置不同。</p>
{table('模型|标示压|起始秒|实际袖带均压|论文最高|计算最高|论文最低|计算最低|RMSE|相关系数',f11rows)}
<p>图 13 使用十个单独的 K4 定压算例。根据已完成的扫参估计排量，预先计算充气指令。实际均压与标示值最大相差 {max(abs(op[:,2])):.2f} mmHg。逐拍比较黑色袖带曲线，未参与拟合。十个峰峰值的 RMSE 为 {rms(op[:,5]):.3f} mmHg。最后一列是末两拍实际压力的最大逐点差。</p>
{table('工况|标示值|实际压力|压力偏差|论文峰峰值|计算峰峰值|幅差|波形 RMSE|对论文 r|对近端压 r|末拍差',f13rows)}
<div class="plots" id="g6"></div>
<h2 id="mass">07　原生结果审计</h2>
<p>{len(NAMES)} 个主算例共接受 {nsteps:,} 个宏步。最大储血漂移 {high:.3g} mL。按非均匀宽度重建血量，逐步复核两域交换和账本、气囊排量与壁压。气体残差为等效大气压下的体积误差，空白表示沿用原表 2 求解器。接受步之外的试算未计入。</p>
<details><summary>逐例审计记录</summary>{table('试验|接受步|拒绝步|1D 子步|最大子步数|储血漂移 mL|区间残差 mL|端口残差 mL|气体残差 mL|排量差 mL',audit)}</details>
<p>数据来自所给 Liang 等 2013 年论文图 3、6c、7c、11、13 的矢量图线和本次计算。读图值存在误差。图内留验只检验同一曲线上的插值表现。结果供数值研究使用。</p></main>"""
    (folder/'report.html').write_text(top+body+'<script>'+js,encoding='utf8')
    print("cases",len(NAMES),"steps",nsteps,"max drift",high)
if __name__=='__main__':render(Path(sys.argv[1]))

