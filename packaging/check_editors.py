"""Exercise the complete CI reference editor before it is excluded from the desktop ZIP."""
import json
import math
import subprocess
import urllib.request
import urllib.error


def check_editors(root, env):
    engine=root/'engine'
    with subprocess.Popen([engine/'python/python.exe','-I','-B','-X','utf8',engine/'serve.py'],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env, cwd=root) as server:
        try:
            url='http://127.0.0.1:'+str(int(server.stdout.readline()))
            def request(path, args=None):
                data=json.dumps(args).encode() if args else None
                req=urllib.request.Request(url+path,data,{'Content-Type':'application/json'})
                try:
                    with urllib.request.urlopen(req,timeout=95) as response:
                        return json.load(response)
                except urllib.error.HTTPError as error:
                    raise RuntimeError(f'{path} HTTP {error.code} {error.read(3000)!r}') from error
            assert request('/api/examples')['solver']
            # The study path retains all solver steps and does not replace the
            # interactive run's CSV while exploring parameter candidates.
            model=dict(hr=60,steps_per_cycle=4000,modules=[
                dict(type='Pressure',name='A',P=100),dict(type='Pressure',name='B',P=20),
                {'type':'R','name':'testR','R':2,'from':'A','to':'B'}])
            saved=request('/api/run',{'config':model})['csv']
            model['modules'][2]['R']=2.5
            trial=request('/api/run',{'config':model,'study_channels':['Q_testR']})
            assert trial['summary']['converged'] and len(trial['series']['Q_testR'])==4000
            assert abs(trial['series']['Q_testR'][-1]-32)<1e-8
            rows=request('/api/studio/curves',{'csv':saved,'keys':['phase_s','Q_testR']})['rows']
            assert len(rows)==4000 and abs(rows[-1][1]-40)<1e-8
            assert request('/api/transient')['available']
            for name in ('shi_hose_2009','regazzoni','cvsim6','stenosis_R'):
                assert request('/api/examples/'+name)['config']['modules']
            flags=request('/api/multiscale')
            assert all(flags[k] for k in ('available','compiler_available','inverse_available','global_available')),flags
            graph=request('/multiscale-imported_tree.json')
            assert request('/api/multiscale/compile',{'graph':graph})['manifest']['domains']
            # Replay the exact geometry table shipped by Studio using the same defaults.
            static=engine/'gui/static'
            rows=json.loads((static/'arteries55.js').read_text(encoding='utf-8').split('arteries55=',1)[1].strip().rstrip(';'))
            defaults=request('/multiscale-catalog.json')['TaperedVessel1D']['defaults']
            network=[dict(defaults,label=name,sn=sn,tn=tn,L=length,Rp=rp,Rd=rd,h0=.05*(rp+rd),
                          M=max(8,math.ceil(length/.005)),wellBalancedArtery=True) for name,sn,tn,length,rp,rd in rows]
            ends={v['tn'] for v in network}-{v['sn'] for v in network}
            network[0]['inlet']='external'
            for v in network:
                if v['tn'] in ends:
                    v['outletType']='external'
            config=dict(network=network,blood=dict(rho=1060,mu=.004,sigma=.5),
                        solver=dict(Period=.8,Ccfl=.5,couplingConservativeJunctions=True))
            def wave(j,kind,value):
                return dict(node=j,kind=kind,samples=[[0,value],[.001,value]])
            waves=[wave(1,'velocity',.01)]+[wave(j,'pressure',10000) for j in sorted(ends)]
            waves[1]=wave(waves[1]['node'],'velocity',-.002)
            waves[2]=wave(waves[2]['node'],'flow',1e-8)
            trial=request('/api/multiscale/tree-wave',dict(config=config,duration=.001,steps=10,waves=waves))
            ports=trial['summary']['ports']
            assert len(ports)==29 and len(trial['csv'].splitlines())==11
            assert all(p['max_abs_imposed_mean_error_si']<1e-8 for p in ports if p['prescribed']=='velocity')
            assert ports[0]['mean_axial_flow_m3_s']>0 and ports[1]['mean_axial_flow_m3_s']<0
            print('Verified 55 arteries and moving-face velocity at inlet and outlet')
            assert (static/"research_plot.js").is_file()
            assert "/api/plot" not in (engine/"gui/server.py").read_text(encoding="utf-8")
            for name in ("eon-plot.exe","plot_bridge.py","Matplot++.txt"):
                assert not any(engine.rglob(name)), name
            for name in ("plot_window.js","figure_formats.js","figure_editor.js","plot_scene.js"):
                assert (static/name).is_file(), name
            api='/api/studio/research'
            fit=request(api,dict(kind='fit',sigma=2,span=5,cutoff=5.99))['Region']
            assert abs(fit['fit']['R']-1.2)<1e-5 and abs(fit['fit']['C']-1.8)<1e-5
            assert fit['paths'] and fit['rounds']
            sample='t,prox_p,mid_p,dist_p,prox_q,mid_q,dist_q\n'
            for i in range(128):
                u=math.cos(math.pi*i/64)
                sample+=','.join(map(str,[i/128,10000+500*u,9500+400*u,9000+200*u]+[1e-5+u*1e-6]*3))+'\n'
            args=dict(kind='wave',model=sample,reference=sample,rho=1060,area=20,speed=5,
                      bins=8,spectrum=True,floor=.0001,timing=0)
            waves=request(api,args)['Files']
            assert abs(float(waves['summary.csv'].splitlines()[1].split(',')[0])-1000)<1e-7
            assert {'flux.csv','scattering.csv','errors.csv'}<=waves.keys()
            control = dict(kind='periodic',rho=1060,area=28.274333882308137,speed=6.63521023013731,
                           length=48,ratio=25,rp=1.8658,rd=14.0239,compliance=.0234,bins=20,
                           spectrum=True,symmetric=True,floor=.000001,timing=0,period=1.1,mean=6)
            signals=request(api,control)['Files']
            tenth=signals['scattering.csv'].splitlines()[10].split(',')
            assert abs(math.hypot(float(tenth[5]),float(tenth[6]))-.305)<.001
            control['ratio']=100
            straight=request(api,control)['Files']
            assert straight['model.csv']==straight['reference.csv']
            for dim in ('zero','one'):
                result=request(api,dict(kind=dim+'-wrist',peak=135,start_s=1,inflate_s=2,hold_s=.8,
                                         deflate_s=3,air_ml=70,radial=1,ulnar=.84))
                source=next(v for k,v in result['Files'].items() if k.endswith('.yaml'))
                assert 'transmission: 0.84' in source and 'hold_s: 0.8' in source
                assert abs(max(result['Plots'][0]['Z'])-135)<.01
            assert {'cuff_nodes.csv','cuff_segments.csv'}<=result['Files'].keys()
            pair=request(api,dict(kind='branch',threshold=10))
            timings={item['node']:item['first_s'] for item in json.loads(pair['Files']['response.json'])['nodes']}
            assert 1 <= timings[3] < timings[4] <= 1.25
            loss=dict(lossLength=48,lossPercent=75,viscosity=4,kt=1.52)
            assert 'stenosis.csv' in request(api,dict(args,loss=True,**loss))['Files']
            heart=request(api,dict(kind='heart-loss',scale=1,**loss))
            assert len(heart['Plots'][0]['X'])==8570 and min(heart['Plots'][2]['Y'])>=0
            print('Verified branch response, stenosis replay and coupled 55-artery circulation')
            print('Verified EONOpt joint refinement, three-site wave analysis and both cuff models')
            print('Verified reference editor gateway, case loader and native compiler')
        finally:
            server.stdin.close()
            server.wait(timeout=10)
