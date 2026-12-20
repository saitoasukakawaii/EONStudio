"""Bounded adapters for the local Studio workbench. No caller-supplied paths or argv."""
import csv
import importlib.util
import io
import itertools
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import tempfile

BIN = Path(__file__).resolve().parent/'native'
PRESSURE = 't,prox_p,mid_p,dist_p'
FLOW = PRESSURE+',prox_q,mid_q,dist_q'
OBS = 'time_s,pressure_mmhg,flow_ml_s'


def number(body, key, low, high):
    v = body.get(key)
    if type(v) not in (float, int) or not low <= v <= high:
        raise ValueError(f'{key} 应在 {low} 到 {high} 之间')
    return float(v)


def table(path, text, headers, limit=4096):
    if not isinstance(text, str):
        raise ValueError('请先选择 CSV')
    rows = csv.reader(io.StringIO(text.lstrip('\ufeff')))
    header = next(rows, [])
    if header not in [h.split(',') for h in headers]:
        raise ValueError('请检查 CSV 表头与单位')
    data = []
    try:
        for row in rows:
            values = list(map(float, row))
            if len(values)!=len(header) or len(data)>=limit or not all(math.isfinite(v) for v in values):
                raise ValueError
            if data and values[0]<=data[-1][0]:
                raise ValueError
            data.append(values)
    except (ValueError, csv.Error):
        raise ValueError(f'请检查第 {len(data)+2} 行的时间、列数和数值，最多 {limit} 行') from None
    if len(data)<5:
        raise ValueError('至少需要 5 个采样点')
    with path.open('w',encoding='ascii',newline='') as stream:
        writer = csv.writer(stream, lineterminator='\n')
        writer.writerow(header)
        writer.writerows(data)
    return header, data


def execute(root, cmd):
    # The server is blocked reading its private lifetime pipe on a separate
    # thread. A Windows child must never inherit that input handle.
    with tempfile.TemporaryFile() as log:
        try:
            job = subprocess.run(cmd, cwd=root, stdin=subprocess.DEVNULL,
                                 stdout=log, stderr=subprocess.STDOUT, timeout=85,
                                 creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
        except subprocess.TimeoutExpired:
            log.seek(max(0,log.tell()-700))
            raise RuntimeError(f'{Path(cmd[0]).name} 执行超时 · '+log.read().decode('utf-8','replace')) from None
        if job.returncode:
            log.seek(max(0,log.tell()-700))
            raise ValueError(f'{Path(cmd[0]).name} 原生计算失败 · '+log.read().decode('utf-8','replace'))


def files(root, names):
    return {n:(root/n).read_text(encoding='utf-8') for n in names if (root/n).is_file()}


def loss_parameters(body):
    return (number(body,'lossLength',.1,177)*.001,number(body,'lossPercent',0,99)*.01,
            number(body,'viscosity',.1,20)*.001,number(body,'kt',0,10))


def lesion(root, body):
    header, rows = table(root/'model.csv',body.get('model'),[PRESSURE,FLOW])
    args = [BIN/('eon-lesion.exe' if os.name=='nt' else 'eon-lesion'), 'model.csv','analysis']
    if body.get('reference') is not None:
        table(root/'reference.csv',body['reference'],[','.join(header)])
        args.extend(['--reference','reference.csv'])
    if body.get('loss') is True:
        if len(header)!=7 or body.get('kind')!='wave':
            raise ValueError('有向狭窄压降需要近端流量及三点数据')
        args.extend(['--stenosis',*map(str,loss_parameters(body))])
    if len(header)==7:
        area = number(body,'area',.001,100000)*1e-6
        args.extend(['--rho',str(number(body,'rho',500,2000)),'--area',str(area)])
        if body.get('spectrum') is True:
            bins = number(body,'bins',1,128)
            if not bins.is_integer() or bins>(len(rows)-1)//2:
                raise ValueError('谐波数必须是小于采样点数一半的正整数')
            args.extend(['--speed',str(number(body,'speed',.01,1000)),'--source','Studio-user',
                         '--bins',str(int(bins)),'--floor',str(number(body,'floor',1e-12,.99)),
                         '--timing-bound',str(number(body,'timing',0,1000)*.001)])
            if body.get('symmetric') is True:
                args.append('--symmetric')
    execute(root,args)
    out = root/'analysis'
    report = files(out,['summary.csv','flux.csv','scattering.csv','errors.csv','stenosis.csv','report.md'])
    report.update(files(root,['model.csv','reference.csv']))
    summary = next(csv.DictReader(io.StringIO(report['summary.csv'])))
    message = '平均压降 %.5g Pa' % float(summary['drop_pa'])
    if summary['ref_drop_pa']:
        message += '   ·   参考压降 %.5g Pa' % float(summary['ref_drop_pa'])
    if summary['loss_w']:
        message += '   ·   平均功率差 %.5g W' % float(summary['loss_w'])
    else:
        message += '   ·   仅压力数据，未计算功率与频谱'
    return dict(Summary=message, Files=report, Plots=[])


def periodic(root, body):
    """Compare a symmetric lesion to a straight vessel driven by exactly the same beat."""
    mmhg = 133.322387415
    area = number(body,'area',1,5000)*1e-6
    speed = number(body,'speed',.5,50)
    rho = number(body,'rho',500,2000)
    ratio = number(body,'ratio',10,600)/100
    length = number(body,'length',5,300)*.001
    rp = number(body,'rp',.001,100)*mmhg*1e6
    rd = number(body,'rd',.001,200)*mmhg*1e6
    compliance = number(body,'compliance',.0001,10)*1e-6/mmhg
    bins = number(body,'bins',1,64)
    if body.get('inlet') is None:
        mean = number(body,'mean',.01,1000)*1e-6
        period = number(body,'period',.25,3)
        pulse = [math.exp(6*(math.cos(2*math.pi*(i/256-.25))-1)) for i in range(256)]
        avg = sum(pulse)/len(pulse)
        rows = [(i*period/256,mean*(.65+.35*v/avg)) for i,v in enumerate(pulse)]
        with (root/'inlet.csv').open('w',newline='') as f:
            writer=csv.writer(f)
            writer.writerow(['t','q_m3_s'])
            writer.writerows(rows)
    else:
        _,rows = table(root/'inlet.csv',body['inlet'],['t,q_m3_s'],1024)
    if not bins.is_integer() or bins>(len(rows)-1)//2:
        raise ValueError('谐波数必须为正整数，且小于采样点数一半')
    (root/'load.csv').write_text('id,rp_pa_s_m3,rd_pa_s_m3,c_m3_pa\n'+f'post,{rp},{rd},{compliance}\n')
    solver = BIN/('eon-periodic.exe' if os.name=='nt' else 'eon-periodic')
    waves = {}
    for case, factor in [('model',ratio),('reference',1.)]:
        graph = case+'-geometry.csv'
        with (root/graph).open('w',newline='') as f:
            w = csv.writer(f)
            w.writerow('id,from,to,length_m,area_m2,c_m_s,c_source,r_from,r_to'.split(','))
            w.writerow(['pre',0,1,.01,area,speed,'reference','',''])
            for j in range(41):
                r = 1+(math.sqrt(factor)-1)*math.sin(math.pi*(j+.5)/41)**2
                w.writerow([j+1,j+1,j+2,length/41,area*r*r,speed/math.sqrt(r),'fixed-Eh','',''])
            w.writerow(['post',42,43,.01,area,speed,'reference','',''])
        execute(root,[solver,graph,'load.csv','inlet.csv',case,'--resistance','explicit','--rho',str(rho),
                      '--mu','.004','--profile','2','--bins',str(int(bins))])
        with (root/case/'full.csv').open() as f:
            columns = ['t']+[s+'_mid_'+x for x in 'pq' for s in ('mpre','m21','mpost')]
            lines = [','.join(row[c] for c in columns) for row in csv.DictReader(f)]
            waves[case] = FLOW+'\n'+'\n'.join(lines)
    result = lesion(root,dict(body,**waves))
    result['Files'].update(files(root,['model-geometry.csv','reference-geometry.csv','load.csv','inlet.csv']))
    result['Files'].update(files(root/'model',['parameters.csv']))
    result['Summary'] = ('自定义入口' if body.get('inlet') is not None else '合成入口')+' · '+result['Summary']
    return result


def load(name):
    spec = importlib.util.spec_from_file_location(name,BIN/(name+'.py'))
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def profile(root, body):
    contours, geometry = load('profile_contours'), load('studio_joint')
    sigma = number(body,'sigma',.0001,1000)
    span = number(body,'span',.1,90)/100
    cutoff = number(body,'cutoff',.001,1000)
    params = json.loads((root/'parameters.json').read_bytes())
    with (root/'observations.csv').open(newline='') as f:
        points = [list(map(float,row)) for row in list(csv.reader(f))[1:]]
    steps = [(b[0]-a[0],a[2],b[1]) for a,b in zip(points,points[1:])]

    def solve(xy):
        r,c = xy
        y = points[0][1]
        chi = 0.
        for dt,q,p in steps:
            y += (r*q-y)*-math.expm1(-dt/(r*c))
            chi += ((y-p)/sigma)**2
        if not math.isfinite(chi):
            raise ValueError('加权误差超出数值范围')
        return dict(chi2=chi,resolved=True)

    center = [params['R'],params['C']]
    baseline = solve(center)
    axes = [sorted({min(hi,max(lo,v*(1+span*i/4))) for i in range(-4,5)})
            for v,lo,hi in zip(center,[.2,.3],[3.,5.])]
    grid = []
    for xy in itertools.product(*axes):
        result = solve(xy)
        diff = result['chi2']-baseline['chi2']
        if diff < -1e-12:
            raise ValueError('网格发现更优解，请检查拟合基线')
        grid.append(dict(result,coordinates=list(xy),delta_chi2=max(0.,diff),inside=diff<=cutoff))
    base = dict(points=grid,baseline=baseline,cutoff=cutoff)
    region = contours.refine(base,[v*span/32 for v in center],3,1400,solve,geometry.joint)
    return dict(region, initial=base, sigma=sigma, fit=params)


def run(body):
    if not isinstance(body,dict):
        raise ValueError('需要实验设置')
    kind = body.get('kind')
    with tempfile.TemporaryDirectory(prefix='studio-') as tmp:
        root = Path(tmp)
        value = 1.
        if kind in ('wave-beat', 'wave-track'):
            spec = importlib.util.spec_from_file_location('wave_bridge', Path(__file__).with_name('wave_bridge.py'))
            bridge = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(bridge)
            return bridge.analyze(root, body, BIN, execute)
        if kind=='periodic':
            result = periodic(root,body)
        elif kind=='wave':
            result = lesion(root,body)
        else:
            if kind in ('zero-arm','zero-wrist','one-arm','one-wrist'):
                value = number(body,'peak',50,180)
                settings = {k:number(body,k,minimum,8) for k,minimum in
                            [('start_s',0),('inflate_s',.1),('hold_s',0),('deflate_s',.1)]}
                if sum(settings.values())>8:
                    raise ValueError('开始延迟和三段时长合计不能超过 8 s')
                settings['air_ml'] = number(body,'air_ml',10,500)
                for segment in (['brachial'] if kind.endswith('arm') else ['radial','ulnar']):
                    settings[segment] = number(body,segment,.01,1)
                (root/'cuff-settings.json').write_text(json.dumps(settings))
            elif kind=='fit':
                if body.get('model') is not None:
                    table(root/'observations.csv',body['model'],[OBS],2000)
            elif kind=='branch':
                value=number(body,'threshold',.001,100000)
            elif kind=='heart-loss':
                value=number(body,'scale',1,1.5)
                with (root/'stenoses.csv').open('w',newline='') as f:
                    writer=csv.writer(f)
                    writer.writerow(['id','length_m','area_loss','mu_pa_s','kt'])
                    writer.writerow([5,*loss_parameters(body)])
            elif kind!='micro':
                raise ValueError('未知实验类型')
            execute(root,[sys.executable,'-I','-B','-X','utf8',BIN/'lab.py',kind,str(value)])
            result = json.loads((root/'charts.json').read_bytes())
            if kind=='fit':
                result['Files'] = files(root,['fit.csv','observations.csv','parameters.json'])
                region = profile(root,body)
                result['Region'] = region
                result['Files']['region.json'] = json.dumps(region,allow_nan=False)
            elif kind=='branch':
                result['Files']=files(root,['branch.yaml','control.yaml','response.json'])
                for case in ('branch','control'):
                    for name,data in files(root/('results_'+case),['cuff_nodes.csv','cuff_segments.csv','junctions.csv']).items():
                        result['Files'][case+'-'+name]=data
            elif kind=='heart-loss':
                result['Files']=files(root/'loop',['stenoses.csv','stenosis_parameters.csv','heart.csv','beats.csv'])
                result['Files'].update(files(root,['actual.csv','arteries.csv']))
            elif kind=='micro':
                result['Files'] = files(root,['trace.csv','pairedTree.yaml'])
            else:
                site = kind.split('-')[1]
                folder,name = ('results','cuff_'+site) if kind.startswith('zero') else ('results_'+site,'cuff')
                result['Files'] = files(root,[p.name for p in root.glob('*.yaml')])
                result['Files'].update(files(root/folder,[name+'.csv','junctions.csv','cuff_segments.csv','cuff_nodes.csv']))
        config = {k:v for k,v in body.items() if k not in ('model','reference','inlet') and type(v) in (str,float,int,bool)}
        config['modules'] = json.loads((BIN/'modules.json').read_bytes())
        result['Files']['settings.json'] = json.dumps(config,indent=2,allow_nan=False)
        return result
