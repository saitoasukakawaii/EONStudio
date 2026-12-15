"""Check a relocated portable runtime with no development tools in PATH."""
import json
import math
import subprocess
import urllib.request


def check_editors(root, env):
    engine=root/'engine'
    with subprocess.Popen([engine/'python/python.exe','-I','-B','-X','utf8',engine/'serve.py'],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, env=env, cwd=root) as server:
        try:
            url='http://127.0.0.1:'+str(int(server.stdout.readline()))
            def request(path, args=None):
                data=json.dumps(args).encode() if args else None
                req=urllib.request.Request(url+path,data,{'Content-Type':'application/json'})
                with urllib.request.urlopen(req,timeout=95) as response:
                    return json.load(response)
            assert request('/api/examples')['solver']
            assert request('/api/transient')['available']
            for name in ('shi_hose_2009','regazzoni','cvsim6','stenosis_R'):
                assert request('/api/examples/'+name)['config']['modules']
            flags=request('/api/multiscale')
            assert all(flags[k] for k in ('available','compiler_available','inverse_available','global_available')),flags
            graph=request('/multiscale-imported_tree.json')
            assert request('/api/multiscale/compile',{'graph':graph})['manifest']['domains']
            assert request('/api/plot',{'limits':[0,2,0,2],'series':[[[0,0],[1,1],[2,0]]]})['engine']=='Matplot++'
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
            for dim in ('zero','one'):
                result=request(api,dict(kind=dim+'-wrist',peak=135,start_s=1,inflate_s=2,hold_s=.8,
                                         deflate_s=3,air_ml=70,radial=1,ulnar=.84))
                source=next(v for k,v in result['Files'].items() if k.endswith('.yaml'))
                assert 'transmission: 0.84' in source and 'hold_s: 0.8' in source
                assert abs(max(result['Plots'][0]['Z'])-135)<.01
            print('Verified EONOpt joint refinement, three-site wave analysis and both cuff models')
            print('Verified portable editor gateway, case loader, native compiler and Matplot++')
        finally:
            server.stdin.close()
            server.wait(timeout=10)
