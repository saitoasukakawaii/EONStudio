"""Run one isolated Studio module job in a fresh working directory."""
import csv
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import sys

BIN = Path(__file__).resolve().parent
CASES = BIN.parent / 'cases'
MMHG = 133.322387415
plots = []


def run(name, *args):
    print(name, *args, flush=True)
    exe = BIN / (name + ('.exe' if os.name == 'nt' else ''))
    proc = subprocess.run([str(exe), *args], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0),timeout=75, check=True)
    text = proc.stdout.decode('utf-8', 'replace')
    print(text, flush=True)
    return text


def inputs(*files):
    for name in files:
        shutil.copyfile(CASES / name, name)


def read(path, root=False):
    with open(path, encoding='utf-8-sig', newline='') as f:
        return [r for r in csv.DictReader(f) if not root or r['id']=='root']


def plot(title, table, x, y, xlabel, ylabel, fx=1., fy=1., other=None, labels=None):
    def values(field, scale):
        return [float(row[field])*scale for row in table]
    if len(table)<2:
        raise ValueError('insufficient samples: '+title)
    plots.append(dict(Name=title, XLabel=xlabel, YLabel=ylabel,
                      X=values(x, fx), Y=values(y, fy), Z=values(other, fy) if other else None,
                      Legend=labels or title))


def network(kind, scale):
    inputs('arteries.csv', 'loads.csv')
    if not 1 <= scale <= 1.5:
        raise ValueError('total resistance factor must be in [1, 1.5]')
    loads=read('loads.csv')
    with open('actual.csv','w',newline='') as out:
        writer=csv.DictWriter(out,fieldnames=loads[0].keys())
        writer.writeheader()
        for row in loads:
            row['r_pa_s_m3']=float(row['r_pa_s_m3'])*scale
            writer.writerow(row)
    if kind in ('heart','heart-loss'):
        inputs('heart.csv')
        run('eon-heart','arteries.csv','actual.csv','heart.csv','loop','--resistance','total',
            '--beats','20','--steps','8570','--stride','10',
            *(['--stenoses','stenoses.csv'] if kind=='heart-loss' else []))
        if kind=='heart-loss':
            local=read('loop/stenoses.csv')
            plot('狭窄两侧压力',local,'t','upstream_pa','Time [s]','Pressure [mmHg]',1,1/MMHG,'downstream_pa','上游  /  下游')
            plot('有向压降',local,'t','drop_pa','Time [s]','Pressure [Pa]')
            plot('局部耗散功率',local,'t','power_w','Time [s]','Power [W]')
            plot('局部小扰动系数',local,'t','isolated_r','Time [s]','Coefficient',1,1,'isolated_t','反射  /  透射')
        run('eon-wave','loop/tree.csv','loop/signals.csv','waves','--rho','1060',
            '--valve','0','--beat','--events','0.02')
        last=read('loop/beats.csv')[-1]
        h=read('loop/heart.csv')
        plot('心室压力–容积环',h,'vv_m3','pv_pa','Volume [mL]','Pressure [mmHg]',1e6,1/MMHG)
        plot('心室与主动脉压力',h,'t','pv_pa','Time [s]','Pressure [mmHg]',1,1/MMHG,'pao_pa','心室  /  主动脉')
        plot('主动脉流量',h,'t','qao_m3_s','Time [s]','Flow [mL/s]',1,1e6)
        plot('瓣膜开度',h,'t','xi_avv','Time [s]','Opening fraction',1,1,'xi_ao','房室瓣  /  主动脉瓣')
        note='末拍净搏出量 %.3f mL    ·    心输出量 %.3f L/min    ·    相邻拍主动脉压最大差 %.3g mmHg' % tuple(
            float(last[k]) for k in ['net_sv_ml','co_l_min','pao_change_mmhg'])
    else:
        inputs('q.csv')
        run('eon-periodic','arteries.csv','actual.csv','q.csv','cycle','--rho','1050',
            '--resistance','total','--bins','120')
        run('eon-wave','cycle/tree.csv','cycle/full.csv','waves','--rho','1050',
            '--matched','cycle/matched.csv','0')
        normal=read('cycle/full.csv')
        matched=read('cycle/matched.csv')
        if len(normal)!=len(matched):
            raise ValueError('matched sampling differs')
        for a,b in zip(normal,matched):
            if a['t']!=b['t']:
                raise ValueError('matched time mismatch')
            a['control']=b['root_mid_p']
        plot('入口压力与匹配末端对照',normal,'t','root_mid_p','Time [s]','Pressure [mmHg]',
             1,1/MMHG,'control','原负载  /  匹配末端')
        plot('入口流量',normal,'t','root_mid_q','Time [s]','Flow [mL/s]',1,1e6)
        note='55 段动脉    ·    28 个出口    ·    120 阶谐波    ·    入口为重建波形'
    w=read('waves/waves.csv',root=True)
    plot('入口压力分离',w,'t_s','pf_pa','Time [s]','Pressure change [mmHg]',1,1/MMHG,'pb_pa','前向  /  后向')
    plot('入口方向波强度',w,'t_s','wif_W_m2_s2','Time [s]','WI [W/(m² s²)]',1,1,'wib_W_m2_s2','前向  /  后向')
    return note


def monitor(folder):
    segments=read(folder+'/cuff_segments.csv')
    summaries=[]
    for vessel in sorted({row['vessel'] for row in segments}):
        rows=[row for row in segments if row['vessel']==vessel]
        tag=' · 血管 '+vessel
        plot('中心面积比'+tag,rows,'end_s','area_ratio','Time [s]','A/A0')
        plot('中心跨壁压'+tag,rows,'end_s','ptm_mmhg','Time [s]','Pressure [mmHg]')
        plot('中心流量'+tag,rows,'end_s','flow_m3_s','Time [s]','Flow [mL/s]',1,1e6)
        plot('窗内径向速度峰值'+tag,rows,'peak_s','peak_radial_velocity_m_s','Time [s]','Velocity [m/s]')
        duration=sum(float(r['compressed_s']) for r in rows)
        summaries.append(f'血管 {vessel} 中心负跨壁压 {duration:.5g} s')
    nodes=read(folder+'/cuff_nodes.csv')
    for node in sorted({row['node'] for row in nodes}):
        rows=[row for row in nodes if row['node']==node]
        tag=' · 节点 '+node
        plot('节点总压'+tag,rows,'last_mid_s','last_head_Pa','Time [s]','Total pressure [Pa]')
        plot('窗内最大正压跳'+tag,rows,'end_s','peak_jump_Pa','Window end [s]','Pressure jump [Pa]')
    return ' · '.join(summaries)


def branch(threshold):
    inputs('branch.yaml','pressure.txt')
    source=Path('branch.yaml').read_text()
    if source.count('transmission: 1')!=1:
        raise ValueError('unexpected branch template')
    Path('control.yaml').write_text(source.replace('transmission: 1','transmission: 0')
                                    .replace('results_branch','results_control'))
    for case in ['branch','control']:
        run('HREATS-TFBLAB','-i',case+'.yaml')
    text=subprocess.check_output([sys.executable,'-I','-B',BIN/'cuff_response.py','results_branch','results_control',
                                  '--start','1','--stop','1.25','--threshold-pa',str(threshold)],
                                  stdin=subprocess.DEVNULL,creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0),timeout=20)
    Path('response.json').write_bytes(text)
    first={n['node']:n['first_s'] for n in json.loads(text)['nodes']}
    delay=('未同时达到阈值' if first[3] is None or first[4] is None else
           f'首次响应时差 {(first[4]-first[3])*1000:.4g} ms')
    return f'袖带出口 3 → 分叉 4 · {threshold:g} Pa · '+delay+' · '+monitor('results_branch')


def cuff(kind, peak):
    if not 50<=peak<=180:
        raise ValueError('peak outside [50,180]')
    site=kind.split('-')[1]
    if kind.startswith('zero'):
        name='cuff_'+site+'.yaml'
        exe,args='eon-cardio0d',[name,'--out','results']
        output='results/cuff_'+site+'.csv'
    else:
        inputs('pressure.txt')
        name=site+'.yaml'
        exe,args='HREATS-TFBLAB',['-i',name]
        output='results_'+site+'/cuff.csv'
    source=(CASES/name).read_text(encoding='utf-8')
    if source.count('peak_mmhg: 150')!=1:
        raise ValueError('unexpected cuff input')
    source=source.replace('peak_mmhg: 150', f'peak_mmhg: {peak:g}')
    config=Path('cuff-settings.json')
    if config.is_file():
        settings=json.loads(config.read_bytes())
        for field,default in [('start_s',1),('inflate_s',2),('hold_s',1),('deflate_s',3),
                              ('air_ml',180 if site=='arm' else 70)]:
            old=f'{field}: {default}'
            if source.count(old)!=1:
                raise ValueError('unexpected field '+field)
            source=source.replace(old,f'{field}: {float(settings[field])!r}')
        # Replace by segment name so changing one transmission never affects another.
        lines=source.splitlines()
        for segment in (['brachial'] if site=='arm' else ['radial','ulnar']):
            index,=[i for i,line in enumerate(lines) if ': '+segment+',' in line and 'transmission:' in line]
            start,tail=lines[index].split('transmission: ')
            old='0.85' if segment=='ulnar' else '1'
            if not tail.startswith((old+',',old+'}')):
                raise ValueError('unexpected transmission')
            lines[index]=start+'transmission: '+repr(float(settings[segment]))+tail[len(old):]
        source='\n'.join(lines)+'\n'
        if kind=='one-arm' and 'cuffMonitor' not in source:
            source=source.replace('solver: {','solver: {cuffMonitor: true, junctionRiemann: true, ')
    Path(name).write_text(source,encoding='utf-8')
    run(exe,*args)
    table=read(output)
    plot('袖带压力',table,'time_s','cuff_mmhg','Time [s]','Pressure [mmHg]',1,1,'command_mmhg','实际压力  /  指令压力')
    plot('有效排量',table,'time_s','displacement_ml','Time [s]','Displacement [mL]')
    if 'max_volume_residual_ml' in table[0]:
        plot('血量守恒残差',table,'time_s','max_volume_residual_ml','Time [s]','Residual [mL]')
    for key in table[0]:
        if key.startswith('Ptm_'):
            plot('跨壁压 · '+key[4:],table,'time_s',key,'Time [s]','Pressure [mmHg]')
    if kind.startswith('one'):
        j=read('results_'+site+'/junctions.csv')[0]
        note='气压峰值 %.3f mmHg    ·    节点求解 %s 次    ·    最大流量不平衡 %.3g m³/s' % (
            max(plots[0]['Y']),j['solves'],float(j['max_mass_error_m3_s']))
        return note+' · '+monitor('results_'+site) if config.is_file() else note
    return '实际气压峰值 %.3f mmHg    ·    %d 个采样点    ·    合成输入' % (max(plots[0]['Y']),len(table))


def fit():
    data=Path('observations.csv')
    demo=not data.exists()
    if demo:
        with data.open('w',newline='') as f:
            writer=csv.writer(f)
            writer.writerow(['time_s','pressure_mmhg','flow_ml_s'])
            p=75.
            for i in range(401):
                q=220 if i%100<35 else 0
                writer.writerow([i/100,p,q])
                p=1.2*q+(p-1.2*q)*math.exp(-.01/2.16)
    if data.stat().st_size>2_000_000:
        raise ValueError('CSV too large')
    with data.open(encoding='utf-8-sig',newline='') as f, open('observations.dat','w') as out:
        rows=csv.reader(f)
        if next(rows,None)!=['time_s','pressure_mmhg','flow_ml_s']:
            raise ValueError('expected time_s,pressure_mmhg,flow_ml_s')
        for row in rows:
            if len(row)!=3 or not all(math.isfinite(float(s)) for s in row):
                raise ValueError('expected three finite numbers per line')
            print(*map(float,row),file=out)
    r,c,rmse,count=map(float,run('eon-rc-fit').split())
    table=read('fit.csv')
    plot('压力拟合',table,'time_s','observed_mmhg','Time [s]','Pressure [mmHg]',1,1,'fitted_mmhg','观测值  /  拟合值')
    plot('拟合残差',table,'time_s','residual_mmhg','Time [s]','Residual [mmHg]')
    Path('parameters.json').write_text(json.dumps(dict(R=r,C=c,rmse=rmse,evaluations=count,demo=demo)))
    edge='  ·  触及参数边界' if min(r-.2,3-r,c-.3,5-c)<1e-6 else ''
    return ('合成示例' if demo else '导入数据')+f'   ·   R {r:.6g} mmHg·s/mL    C {c:.6g} mL/mmHg    RMSE {rmse:.4g} mmHg'+edge


def main(kind, value):
    if kind=='branch':
        return branch(value)
    if kind in ('periodic','heart','heart-loss'):
        return network(kind,value)
    if kind in ('zero-arm','zero-wrist','one-arm','one-wrist'):
        return cuff(kind,value)
    if kind=='fit':
        return fit()
    if kind=='micro':
        inputs('pairedTree.yaml')
        run('eon-micro','pairedTree.yaml','trace.csv')
        t=read('trace.csv')
        for row in t:
            row['return']=-float(row['Q3_out_m3s'])
        plot('动静脉端压力',t,'time_s','P2_Pa','Time [s]','Pressure [Pa]',1,1,'P3_Pa','动脉端  /  静脉端')
        plot('入床流量与静脉回流',t,'time_s','Q2_out_m3s','Time [s]','Flow [mL/s]',1,1e6,'return','动脉流入  /  静脉回流')
        plot('显式血管血量',t,'time_s','volume1D_m3','Time [s]','Volume [mL]',1,1e6)
        plot('单步血量残差',t,'time_s','residual1D_m3','Time [s]','Residual [m³]')
        return '配对小血管树    ·    %d 步    ·    最大单步血量残差 %.3g m³' % (len(t),max(map(abs,plots[-1]['Y'])))
    if kind=='paths':
        inputs('tree.csv')
        run('eon-track','tree.csv','1','1','.5','2','paths','--rho','1050','--floor','0','--paths')
        table=read('paths/impulse.csv')
        plot('前后向到达增益',table,'delay_s','pf_gain','Delay [s]','Pressure gain',1,1,
             'pb_gain','前向  /  后向')
        return f'五段树    ·    {len(table)} 个离散到达时刻    ·    各条路径见 paths/paths.csv'
    raise ValueError('unknown module')


if __name__=='__main__':
    summary=main(sys.argv[1],float(sys.argv[2]))
    result=dict(Summary=summary,Plots=plots,Modules=json.loads((BIN/'modules.json').read_bytes()))
    Path('charts.json').write_text(json.dumps(result,allow_nan=False),encoding='utf-8')
