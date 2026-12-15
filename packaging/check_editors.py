"""Check a relocated portable runtime with no development tools in PATH."""
import json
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
                with urllib.request.urlopen(req,timeout=30) as response:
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
            print('Verified portable editor gateway, case loader, native compiler and Matplot++')
        finally:
            server.stdin.close()
            server.wait(timeout=10)
