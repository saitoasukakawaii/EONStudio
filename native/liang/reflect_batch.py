from pathlib import Path
from reflection import model
from bp import run
from sb_check import verify
import sys,json,concurrent.futures,time
def main(root,scratch,names,workers):
    designs=json.loads((root/'design/main.json').read_bytes())
    exe=root/'native/eon-multiscale.exe'
    dest=scratch/'results'
    def simulate(key):
        info=model(root/'cases',**designs[key])
        case=(root/'cases'/(key+'.json'))
        if not case.exists() or json.loads(case.read_bytes())!=info:raise ValueError('Manifest mismatch '+key)
        job=scratch/'jobs'/key
        run(exe,job,info)
        return job
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:
        futures={pool.submit(simulate,k):k for k in names}
        errors=[]
        for task in concurrent.futures.as_completed(futures):
            try:
                job=task.result()
                verify(job,dest)
                if job.name.startswith(('N8L','N12L')):
                    from reflect_phase import capture
                    capture(job,dest)
            except Exception as error:
                print(futures[task],repr(error),flush=True)
                errors.append((futures[task],error))
    if errors:raise RuntimeError(errors)
if __name__=='__main__':main(Path(sys.argv[1]),Path(sys.argv[2]),sys.argv[4:],int(sys.argv[3]))


