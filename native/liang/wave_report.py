"""Offline report with synchronized beat selection, no external scripts."""
import json,csv,html,sys
from pathlib import Path
import numpy as np
from analysis_nl import read,meta
def rows(out,k):
    with (out/(k+'.csv')).open(encoding='utf8') as f:return list(csv.DictReader(f))
def label(v):
    if v is None or v=='':return '—'
    try:return f'{float(v):.2f}'
    except ValueError:return html.escape(str(v))
def table(data,mapping):
    return '<div class="scroll"><table><thead><tr>'+''.join('<th>'+h+'</th>' for _,h in mapping)+'</tr></thead><tbody>'+''.join('<tr>'+''.join('<td>'+label(row[k])+'</td>' for k,_ in mapping)+'</tr>' for row in data)+'</tbody></table></div>'
def report(root):
    o=root/'results'
    def column(name,i):
        return np.round(read(o,name)[:,i],7).tolist()
    def points(a,x,y):return np.round(a[:,[x,y]],7).tolist()
    data={}
    for k in ['K8L','W8L','Mid8L']:
        for i in range(6):
            name=k+str(i)
            a=read(o,name+'_beat31')
            data[name]=dict(raw=points(a,0,1),blood=points(a,0,2),cuff=points(a,0,3))
            if k=='W8L':
                a=read(o,name+'_waves')
                data[name].update(sub=points(a,0,1),fwd=points(a,0,4),back=points(a,0,5))
    data['fig7']=points(read(o,'paper_traces'),0,3)
    for i in (0,5):
        a=read(o,'fig8ab')
        data['fig8'+str(i)]={'blood':points(a,0,2 if i==0 else 4),'cuff':points(a,0,1 if i==0 else 3)}
        for k in ['W12L','W4L','Root8L','Long8L']:
            data[k+str(i)]=points(read(o,k+str(i)+'_beat31'),0,1)
    for k in ['Slow8','Slow12','ramp8']:
        a=read(o,k+'_beats')[35:106][::-1]
        data[k]=points(a,1,2)
    data['fig6']=points(read(o,'fig6c_beats')[::-1],1,4)
    for k in ['free4','Free8']:
        a=read(o,k+'_fields')[-101:].copy()
        a[:,0]-=a[-1,0]-1
        data[k]=dict(p=points(a,0,2),flow=points(a,0,10))
    data['fig11']=points(read(o,'fig11'),0,3)
    data['paper']=read(o,'fig9c10b').tolist()
    data['v14']=points(read(o,'fig14a'),0,2)
    data['levels']=rows(o,'stiffness')
    data['paths']=rows(o,'propagation')
    stats=rows(o,'errors')
    err={(r['series'],r['observable']):float(r['rmse']) for r in stats if r['levels']=='all'}
    S=rows(o,'slow')
    A=rows(o,'audit')
    rest=rows(o,'rest')
    facts=[('峰间隔 RMSE','ms',err['K8L','dt_ms'],err['W8L','dt_ms']),('BAIx RMSE','百分点',err['K8L','BAIx_pct'],err['W8L','BAIx_pct']),('无袖带 MAP','mmHg',rest[0]['MAP'],rest[1]['MAP']),('放气包络 RMSE','mmHg',S[0]['all_rmse'],S[1]['all_rmse'])]
    cards=''.join(f'<article>{title}<strong>{float(v):.3f} <small>{unit}</small></strong><span>上版 {float(u):.3f}</span></article>' for title,unit,u,v in facts)
    info=dict(cards=cards,
      aggregate=table([r for r in stats if r['levels']=='all'],list(zip('series observable rmse mae max_abs span target_span strictly_ordered_pairs'.split(),['系列','变量','RMSE','平均绝对误差','最大绝对误差','端点变化','论文端点变化','同向相邻对 / 5']))),
      main=table(data['levels'][6:],list(zip('case pp_mmhg paper_dt_ms dt_ms ddt_ms paper_BAIx BAIx dBAIx valley_ms prominence_pct'.split(),['算例','幅值','论文 Δt','模拟 Δt','误差 ms','论文 BAIx','模拟 BAIx','误差 pp','谷时刻 ms','谷深 %']))),
      prop=table([r for r in data['paths'] if r['case'].startswith('W8L')],list(zip('case early_ms early_pwv foot_pwv_m_s local_peak_c fourL_dt_m_s paper_estimated_pwv fourL_early_ms dt_ms'.split(),['算例','前沿时差 ms','前沿 PWV','切线 PWV','峰压处 c','4L/Δt','图 14a','4L/前沿 PWV · ms','Δt · ms']))),
      controls=table(rows(o,'controls'),list(zip('case sb_mm mean_mmhg pp t1 t2 dt_ms BAIx dt52 BAIx52 valley_pct'.split(),['算例','路径 mm','工作压','幅值','第一峰','第二峰','Δt','BAIx %','复核 Δt','复核 BAIx %','谷深 %']))),
      mesh=table(rows(o,'refinement'),list(zip('A B relative_L2_pct dpp_pct dt_A_ms dt_B_ms BAIx_A BAIx_B'.split(),['算例 A','算例 B','相对 L₂ %','幅值变化 %','Δt A','Δt B','BAIx A','BAIx B']))),
      free=table(rest,list(zip('case SBP DBP MAP dMAP fig11_rmse AV_peak duration_ms stroke_ml'.split(),['算例','收缩压','舒张压','平均压','平均压误差','图 11 RMSE','射血峰值 mL/s','时长 ms','每搏 mL']))),
      slow=table(S,list(zip('case peak_at peak_pp sys_ratio dia_ratio all_rmse'.split(),['算例','峰值位置','最大幅值','收缩压比值','舒张压比值','图 6c RMSE']))),
      audit=f"{len(A)} 组正式计算共接受 {sum(int(r['accepted']) for r in A):,} 个宏步，重试 {sum(int(r['rejected']) for r in A):,} 次。最大总血量漂移 {max(float(r['drift_ml']) for r in A):.3g} mL，最大气量残差 {max(float(r['gas_error_ml']) for r in A):.3g} mL。",
      grid=f"慢放气 K8 与 K12 的包络相对 L₂ 差异为 {float(rows(o,'grid')[0]['relative_pct']):.2f}%，逐点波形相对差异为 {float(rows(o,'grid')[0]['waveform_relative_pct']):.2f}%。",
      see=''.join(f'<a href="{f}.csv">{name} ↗</a>' for f,name in [('stiffness','刚度'),('errors','误差'),('propagation','波速'),('arrival','时差敏感性'),('raw_beats','逐拍复核'),('fig8_errors','波形'),('refinement','加密'),('screening','筛选'),('audit','守恒')]),
      payload=json.dumps(data,ensure_ascii=False,allow_nan=False,separators=(',',':')))
    page=Path(__file__).with_name('wave_report.html').read_text(encoding='utf8')
    for k,v in info.items():page=page.replace('@@'+k+'@@',v)
    if '@@' in page:raise ValueError('Missing variable in report')
    (o/'report.html').write_text(page,encoding='utf8')
if __name__=='__main__':report(Path(sys.argv[1]))

