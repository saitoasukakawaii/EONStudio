"""Comparison of pressure-dependent arm compliance, ventricular ejection and pulse reflections."""
from analysis_nl import *
from operating_pressure import tissue
import html
from figure11_13 import PRESSURES
REST=['baseline','LVonly','loadOnly','restDelta','free4','free8']
PULSES=['prev4','prev8','linearOld','constant','publishedWidth','K4L0','half4','K8L0']
SWEEP=['priorSlow4','priorSlow8','rampConstant','rampPaper','ramp4','ramp8']
LEVELS=[f'K{k}L{i}' for k in (4,8) for i in range(6)]
NAMES=['zero3','K10L0','K12L0','K12L5','etaHigh','etaRamp','path0','path5','rampConstant','rampPaper','LVonly','loadOnly','free4','free8','restDelta','linearOld','constant','publishedWidth','half4',*LEVELS,'ramp4','ramp8',*['q'+str(i) for i in PRESSURES]]
def render(out):
    def arr(k):return read(out,k)
    def digest(k):return meta(out,k)
    def fmt(x):
        if x is None:return '—'
        if isinstance(x,str):return html.escape(x)
        if 0<abs(x)<.001:return f'{x:.3g}'
        return f'{x:.4f}'.rstrip('0').rstrip('.')
    def table(head,rows):
        body=''.join('<tr>'+''.join('<td>'+fmt(v)+'</td>' for v in row)+'</tr>' for row in rows)
        return '<div class="scroll"><table><thead><tr>'+''.join('<th>'+v+'</th>' for v in head.split('|'))+'</tr></thead><tbody>'+body+'</tbody></table></div>'
    panels=[]
    def plot(group,title,x,y,*lines):panels.append([group,title,x,y,*lines])
    def line(name,x,y):
        if not np.isfinite([x,y]).all() or not np.all(np.diff(x)>=0):raise ValueError(name)
        return [name,np.column_stack((x,y)).round(8).tolist()]
    def wave(k):
        x=arr(k+'_beat31')
        return line(k,x[:,0],x[:,1])
    def env(k):
        b=arr(k+'_beats')[35:106][::-1]
        return line(k,b[:,1],b[:,2])
    ref7=arr('paper_traces')
    ref11=arr('fig11')
    ref6=arr('fig6c_beats')
    ref13=arr('fig13')
    ref9=arr('fig9c10b')
    bladder=json.loads(Path(__file__).with_name('nonlinear_defaults.json').read_bytes())['gas']
    g=np.linspace(0,200,401)
    ct=bladder['tissue_compliance_ml_mmhg']
    pv=tissue(g,bladder)
    ce=ct/(1+np.exp((g-bladder['tissue_half_pressure_mmhg'])/bladder['tissue_width_mmhg']))
    np.savetxt(out/'constitutive.csv',np.column_stack((g,ce,pv)),delimiter=',',comments='',header='pressure_mmhg,Ct_ml_mmhg,Vt_ml')
    plot(1,'组织增量顺应性','袖带压 / mmHg','mL/mmHg',line('原常数',g,g*0+.654873),line('新模型',g,ce))
    plot(1,'组织压缩释放的容积','袖带压 / mmHg','mL',line('原常数',g,.654873*g),line('新模型',g,pv))
    a=peaks(ref7[:,0],ref7[:,3])
    ph=['图 7c',None,np.ptp(ref7[:,3]),*list(np.array(a[:3])*1000),a[3],None,None,None,None,None,None,None]
    pts=[ph,*[pulse(out,k) for k in PULSES]]
    pts.extend([pulse(out,'K10L0'),pulse(out,'K12L0')])
    write(out,'pulse','case pressure pp_mmhg first_ms second_ms dt_ms BAIx_pct rmse pearson pp52 dt52 BAIx52 cycle_change prox_r',pts)
    primary=pts[8]
    plot(1,'图 7c · 绝对相位与幅值','拍内时间 / s','振荡 / mmHg',line('图 7c',ref7[:,0],ref7[:,3]),wave('prev8'),wave('K8L0'))
    plot(1,'固定心血管参数 · 单因素对照','拍内时间 / s','振荡 / mmHg',wave('constant'),wave('publishedWidth'),wave('K4L0'))
    rest=[resting(out,k) for k in REST]
    write(out,'rest','case SBP DBP MAP dMAP prox_rmse prox_r AV_peak_ml_s tpeak_ms duration_ms stroke_ml tree_L_min initial_ml final_change',rest)
    for r in rest:
        if abs(r[12]-rest[0][12])>1.e-6:raise ValueError('different initial inventory')
    def beat(k,i):
        b=arr(k+'_fields')[-101:]
        return line(k,b[:,0]-b[-1,0]+1,b[:,i])
    plot(2,'无加载近端压力与低压读图参照','拍内时间 / s','mmHg',line('图 11 · 11 mmHg',ref11[:,0],ref11[:,3]),beat('baseline',2),beat('free4',2))
    plot(2,'主动脉瓣射血流量','拍内时间 / s','mL/s',beat('baseline',10),beat('free4',10))
    plot(2,'左心室容量','拍内时间 / s','mL',beat('baseline',8),beat('free4',8))
    plot(2,'无加载 · K4 和 K8','拍内时间 / s','mmHg',beat('free4',2),beat('free8',2))
    levels=[]
    for k in LEVELS:
        i=int(k[-1]);u=pulse(out,k)
        levels.append([k,i,u[1],u[2],ref9[i,1],u[5],u[5]-ref9[i,1] if u[5] is not None else None,
                       ref9[i,2],u[6],u[6]-ref9[i,2] if u[6] is not None else None,*u[9:13]])
    write(out,'stiffness','case level operating_mmhg pp_mmhg paper_dt_ms dt_ms ddt_ms paper_BAIx BAIx dBAIx pp52 dt52 BAIx52 cycle_change',levels)
    def values(rows,i):return np.array([r[i] for r in rows if r[i] is not None])
    def points(label,rows,i):
        return line(label,[r[1] for r in rows if r[i] is not None],values(rows,i))
    for j,reference,name,unit in [(5,1,'图 9c · 双峰间隔','ms'),(8,2,'图 10b · BAIx','%')]:
        plot(3,name,'刚度等级',unit,line('25 岁组',ref9[:,0],ref9[:,reference]),points('K4',levels[:6],j),points('K8',levels[6:],j))
    for j in (0,3):
        plot(3,'同一指令 · 等级 '+str(j)+' 至 '+str(j+2),'拍内时间 / s','振荡 / mmHg',*[wave(k) for k in LEVELS[j:j+3]])
    plot(3,'网格加密 · 对照级','拍内时间 / s','振荡 / mmHg',wave('K4L0'),wave('K8L0'),wave('half4'))
    plot(3,'网格加密 · 刚度 5 级','拍内时间 / s','振荡 / mmHg',wave('K4L5'),wave('K8L5'))
    pathrows=[]
    for k in ['K4L0','path0','K4L5','path5']:
        u=pulse(out,k)
        pathrows.append([k,u[1],u[2],u[5],u[6],u[9],u[10],u[11],u[12]])
    write(out,'path_refinement','case pressure_mmhg pp_mmhg dt_ms BAIx_pct pp52 dt52 BAIx52 cycle_change',pathrows)
    refined=[]
    for k,j in [('K4L0','K8L0'),('K8L0','K10L0'),('K10L0','K12L0'),('K8L0','K12L0'),('K4L5','K8L5'),('K8L5','K12L5'),('K4L0','half4')]:
        a0=pulse(out,k);b0=pulse(out,j)
        x=arr(k+'_beat31')[:,1];y=arr(j+'_beat31')[:,1]
        refined.append([k,j,a0[2],b0[2],100*(b0[2]-a0[2])/b0[2],rms(y-x),100*rms(y-x)/rms(y),
                       a0[5],b0[5],a0[6],b0[6]])
    write(out,'refinement','A B pp_A pp_B dpp_pct waveform_rmse relative_L2_pct dt_A_ms dt_B_ms BAIx_A BAIx_B',refined)
    plot(3,'对照级 · 进一步加密','拍内时间 / s','振荡 / mmHg',wave('K8L0'),wave('K10L0'),wave('K12L0'))
    plot(3,'刚度 5 级 · 进一步加密','拍内时间 / s','振荡 / mmHg',wave('K8L5'),wave('K12L5'))
    errors=[values(levels[:6],i) for i in (6,9)]
    errors8=[values(levels[6:],i) for i in (6,9)]
    paired=[]
    for a4,a8 in zip(levels[:6],levels[6:]):
        x=arr(a4[0]+'_beat31')[:,1];y=arr(a8[0]+'_beat31')[:,1]
        def delta(i):
            return a8[i]-a4[i] if a8[i] is not None and a4[i] is not None else None
        paired.append([a4[1],delta(3),delta(5),delta(8),rms(y-x),100*rms(y-x)/rms(y)])
    write(out,'pulse_grid','level dpp_mmhg ddt_ms dBAIx_pct rms_mmhg rel_l2_pct',paired)
    def describe(err):
        return f"{len(err)} 个有效等级的 RMSE 为 {rms(err):.2f}" if len(err) else '无有效双峰'
    sensitivity=[[*pulse(out,k)[:3],*ramp(out,s)[1:6]] for k,s in [('K4L0','ramp4'),('etaHigh','etaRamp')]]
    write(out,'sensitivity','case high_pressure high_pp peak_at peak_pp sys_ratio dia_ratio figure6_rmse',sensitivity)
    ramp_rows=[ramp(out,k) for k in SWEEP]
    write(out,'slow','case peak_at_mmhg peak_pp_mmhg sys_ratio dia_ratio all_rmse previous_holdout_rmse previous_training_rmse sbp dbp map',ramp_rows)
    grid=[compare_grid(out,*keys) for keys in [('priorSlow4','priorSlow8'),('ramp4','ramp8')]]
    write(out,'grid','coarse fine envelope_rmse rel_envelope_pct waveform_rmse rel_waveform_pct',grid)
    plot(4,'图 6c · 慢放气包络','实际袖带压 / mmHg','峰峰值 / mmHg',line('论文',ref6[::-1,1],ref6[::-1,4]),env('priorSlow8'),env('ramp8'))
    op=[]
    for i,target in enumerate(PRESSURES,1):
        k='q'+str(target)
        w=arr(k+'_beat31')
        ref=np.interp(w[:,0],ref13[:,0],ref13[:,i]);y=w[:,1]
        mean=digest(k)['beat31_mean']
        op.append([k,target,mean,mean-target,np.ptp(ref),np.ptp(y),np.ptp(y)-np.ptp(ref),rms(y-ref),corr(y,ref)])
    write(out,'fixed','case target_mmhg mean_mmhg delta_mmhg paper_pp model_pp diff_pp waveform_rmse pearson',op)
    opm=np.array([u[1:] for u in op][::-1])
    plot(4,'图 13 · 独立定压计算','实际袖带压 / mmHg','峰峰值 / mmHg',line('论文',opm[:,0],opm[:,3]),line('K4',opm[:,1],opm[:,4]))
    for target in (90,120,140,180):
        plot(4,f'图 13 · {target} mmHg','拍内时间 / s','振荡 / mmHg',
             line('论文',ref13[:,0],ref13[:,PRESSURES.index(target)+1]),wave('q'+str(target)))
    audits=audit(out,NAMES)
    n=sum(q[2] for q in audits);worst=max(q[6] for q in audits);gaserr=max(q[10] or 0 for q in audits)
    templ=Path(__file__).with_name('loop_report.html').read_text('utf8')
    top=templ.split('<header>')[0].replace('袖带加载与闭环血流 · Liang 数值对照','非线性组织与动脉刚度 · Liang 2013')
    js=templ.split('<script>')[1].replace('@@panels@@',json.dumps(panels,ensure_ascii=False,allow_nan=False,separators=(',',':')))
    body=f"""<header><div class="inner">EON Studio　/　Liang 2013　·　2026.12.19
<h1>非线性组织顺应性与高压袖带波</h1>
<p>左上臂 16 cm 袖带，60 次/分。完整闭环包含四腔心、肺循环、静脉回流、55 段动脉和 28 个外周床。另设一个三腔 0D 袖带与三段 1D 动脉耦合的独立验证。</p>
<div class="kpis"><div>高压峰峰值 · K8<b>{primary[2]:.3f} mmHg</b></div>
<div>图 7c 参考峰峰值<b>{ph[2]:.3f} mmHg</b></div>
<div>无加载 MAP · K4<b>{rest[-2][3]:.2f} mmHg</b></div>
<div>慢放气 · K4 至 K8 包络相对差<b>{grid[-1][3]:.2f}%</b></div></div></div></header>
<main><nav><a href="#nl">高压幅值</a><a href="#bp">血压与射血</a><a href="#stiff">六级刚度</a><a href="#ramp">慢放气与定压</a><a href="#mass">守恒</a></nav>
<h2 id="nl">01　高压振荡从何处恢复</h2>
<p>组织顺应性按 Cₜ(p) = 0.58 / [1 + exp((p − 133)/7)] 下降，单位为 mL/mmHg。气体方程使用从零至实际袖带压的顺应性积分。高压下组织继续压缩所需的额外空间变小，动脉容积变化引起的压力波动随之增大。图中仅更换组织模型的直接对照是 constant 与 K4L0，二者共同采用 33 mm 半过渡带和相同的循环参数，名义充气指令按工作压调整。</p>
<div class="plots" id="g1"></div>
{table('试验|工作压|峰峰值|第一峰 ms|第二峰 ms|Δt ms|BAIx %|波形 RMSE|对图 7c 的 r',[r[:9] for r in pts])}
<aside>同一 K4 网格下，恒定 Cₜ 的峰峰值为 {pts[4][2]:.3f} mmHg。换成非线性模型且保留论文 22.5 mm 半过渡带时为 {pts[5][2]:.3f} mmHg。换成非线性模型且使用 33 mm 半过渡带时为 {pts[6][2]:.3f} mmHg。边缘展宽和压力相关顺应性均属工程扩展。</aside>
<small>prev4、prev8 沿用上轮原参数和心血管设置。linearOld 使用本轮循环参数、旧组织参数和论文边缘宽度。publishedWidth 仅指保留论文边缘宽度。half4 将宏步上限从 2.5 缩短至 1.25 ms。固定压力波形取 46–47 s，另比较 52–53 s。没有按峰值作幅值或相位对齐。图 7c 用于选型和对照，不代表独立验证。</small>
<h2 id="bp">02　固定初始总血量的无加载闭环</h2>
<p>保留动脉网格和壁律，将外压置零。以最后三拍的平均极值和时间积分均压比较。图 6c 的近似标线为 118.30、81.16 和 92.62 mmHg。图 11 的 11 mmHg 曲线是形状参照，仍存在轻度外压。论文没有直接给出可验证的主动脉瓣流量时间序列。</p>
<div class="plots" id="g2"></div>
{table('试验|SBP|DBP|MAP|ΔMAP|近端压 RMSE|相关系数|峰流量 mL/s|峰时 ms|射血时长 ms|积分射血 mL|树入口 L/min|显式储血 mL|末拍差',rest)}
<small>baseline 为上轮等血量方案。LVonly 单独替换左室激活，loadOnly 只更改主动脉及外周参数，restDelta 联合更改并保留 22.5 mm 半过渡带，free4 与 free8 改用 33 mm。射血时长按大于峰流量 1% 的采样点数统计，采样间距 10 ms。最后一拍瓣口积分来自场输出，动脉树入口流量来自原生端口积分。</small>
<aside>free4 的均压仍比图示高 {rest[-2][4]:.2f} mmHg。近端压 RMSE 从 {rest[0][5]:.2f} 降至 {rest[-2][5]:.2f} mmHg，相关系数从 {rest[0][6]:.3f} 变为 {rest[-2][6]:.3f}。两项反映不同误差，不能据此认定射血波形已经实测验证。</aside>
<h2 id="stiff">03　图 9c 与图 10b 的 25 岁组</h2>
<p>采用表 1 的六组壁律参数。调节各级参考面积使 80 mmHg 时的初始面积一致。六级使用同一名义充气指令 186.8 mmHg，实际均压由气体与动脉联立求解。Δt 为第二峰与第一峰的时间差。BAIx = 100 × (P₂ − P₁)/(P₁ − Pmin)。图 7c 的单拍示例和图 9、10 的标记读数有差别，后两者在此单列。</p>
<div class="plots" id="g3"></div>
{table('算例|等级|工作压|峰峰值|图 9c ms|Δt ms|差 ms|图 10b %|BAIx %|差值 pp|52 s 幅值|52 s Δt|52 s BAIx|末拍差',levels)}
<p>K4 的双峰间隔在 {describe(errors[0])} ms，BAIx 在 {describe(errors[1])} 个百分点。K8 的双峰间隔在 {describe(errors8[0])} ms，BAIx 在 {describe(errors8[1])} 个百分点。空值表示该拍没有检出符合辨峰条件的第二峰。</p>
<details open><summary>六级加密差异 · K8 减 K4</summary>{table('级别|峰峰值差|Δt 差 ms|BAIx 差 pp|波形 RMSE|相对 L² %',paired)}</details>
<h3>更细网格与时间步复核</h3>
<p>K8 至 K12 的对照级整拍相对差为 {refined[3][6]:.2f}%，最高刚度级为 {refined[5][6]:.2f}%。幅值变化率为 B 减 A 后除以 B。完整波形差以 B 为分母。K12 只检验两端，K10 只检验对照级。</p>
{table('A|B|幅值 A|幅值 B|幅值变化 %|波形 RMSE|相对 %|Δt A|Δt B|BAIx A|BAIx B',refined)}
<details><summary>补充检查 · 主动脉至袖带的传播路径加密</summary><p>保持 K4 过渡带，倍增动脉 1、2、14、19 以及左肱动脉过渡带外的单元数。该检查用于辨认波传播路径离散带来的附加误差。</p>
{table('算例|工作压|峰峰值|Δt ms|BAIx %|52 s 幅值|52 s Δt|52 s BAIx|末拍差',pathrows)}</details>
<aside>对照级至 5 级，图示 Δt 缩短 {ref9[0,1]-ref9[5,1]:.1f} ms，BAIx 上升 {ref9[5,2]-ref9[0,2]:.1f} 个百分点。K8 只缩短 {levels[6][5]-levels[11][5]:.1f} ms，BAIx 上升 {levels[11][8]-levels[6][8]:.1f} 个百分点。当前模型仍低估刚度的影响。</aside>
<h2 id="ramp">04　检查高压改善是否影响慢放气</h2>
<p>名义压在 80 s 内从 190 降到 0 mmHg。对每拍求实际均压、振荡峰峰值，在图 6c 的 39 个压力处插值。比例使用各工况在加压前的三拍血压。保留上轮划分的 13 点子集，仅作同口径比较。</p>
{table('算例|峰位|峰峰值|收缩比|舒张比|39 点 RMSE|13 点 RMSE|26 点 RMSE|SBP|DBP|MAP',ramp_rows)}
{table('粗网格|细网格|包络 RMSE|相对 %|波形 RMSE|相对 %',grid)}
<aside>定压高压振幅的改善没有同步出现在慢放气的全压力段。K8 包络相对图线的 39 点 RMSE 从 {ramp_rows[1][5]:.3f} 增至 {ramp_rows[-1][5]:.3f} mmHg，收缩比从 {ramp_rows[1][3]:.3f} 变为 {ramp_rows[-1][3]:.3f}。论文正文给出 0.53。</aside>
<small>仅加密袖带过渡带。包络使用 51.1 至 134.9 mmHg 的共同压力区间。同相位波形使用放气后 20 至 55 s。priorSlow 为上轮结果，ramp4 和 ramp8 为新模型，rampPaper 仅恢复论文半过渡带宽度，rampConstant 仅改用 0.58 mL/mmHg 恒定顺应性。K 是每个半过渡带内的单元数。</small>
<div class="plots" id="g4"></div>
<h3>补充试验 · 传压系数</h3>
<p>先完成主配置选型，观察到 118 mmHg 附近的包络偏高，随后在相同 K4 几何与组织模型上将 η 从 0.893881 改为 0.922。高压试验微调充气指令以接近同一实际压力。该探索性试验没有替换六级对照的参数。</p>
{table('试验|高压工作压|高压峰峰值|慢放气峰位|包络峰值|收缩比|舒张比|图 6c RMSE',sensitivity)}
<p>图 13 的十组独立定压工况采用 K4。实际工作压与标示值最大相差 {max(abs(opm[:,2])):.2f} mmHg。十点峰峰值 RMSE 为 {rms(opm[:,5]):.3f} mmHg。</p>
{table('算例|标示压|实际均压|压力差|图 13 幅值|计算幅值|幅值差|波形 RMSE|相关系数',op)}
<h2 id="mass">05　计算与守恒审计</h2>
<p>本轮 {len(NAMES)} 个主算例共接受 {n:,} 个宏步。全程最大显式储血漂移为 {worst:.3g} mL。气体等效体积最大残差为 {gaserr:.3g} mL。独立审计由场输出重建储血量，检查端口、跨壁压、气囊排量和气体平衡。zero3 是独立的 0D 袖带重试测试。未启用新气囊时的残差列留空。</p>
<details><summary>逐个算例检查</summary>{table('试验|动脉|接受|拒绝|1D 子步|最大子步数|漂移 mL|端口残差|区间残差|排量误差|气体误差',audits)}</details>
<p>数值研究使用 Liang 等 2013 年论文图线及本地闭环模型。年龄标签指图中比较组。缺少作者完整参数集，扩展参数不能解释为个体组织实测属性。数据和方法见同目录 CSV 及研究包说明。</p></main>"""
    (out/'report.html').write_text(top+body+'<script>'+js,encoding='utf8')
    print(len(audits),'audited simulations,',n,'steps,',len(panels),'charts, drift',worst,gaserr)
if __name__=='__main__':render(Path(sys.argv[1]))

