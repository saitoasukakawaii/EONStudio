"""Run the bundled PETSc/MPI stack from paths with spaces and without development PATH entries."""
from pathlib import Path
import json, sys, os, subprocess, tempfile, csv, struct, math
runtime,destination=map(lambda name:Path(name).resolve(),sys.argv[1:3])
kit=runtime/"solver"
example=runtime/"modules/rotated_channel.yaml"
destination.mkdir(exist_ok=True,parents=True)
environment=dict(PATH=str(kit/"bin")+":/usr/bin:/bin:/usr/sbin:/sbin",LANG="en_US.UTF-8",
                 VECLIB_MAXIMUM_THREADS="1",OPENBLAS_NUM_THREADS="1",OMP_NUM_THREADS="1",
                 OPAL_PREFIX=str(kit),PMIX_PREFIX=str(kit),PRTE_PREFIX=str(kit),
                 HOME=os.environ["HOME"],TMPDIR=os.environ.get("TMPDIR","/tmp"))
def launch(name,ranks=1,source=example,config=None):
    folder=Path(tempfile.mkdtemp(prefix=name+" Mac 测试 ",dir=destination))
    request=dict(module="sim",source=str(source),text=source.read_text() if config is None else config,
                 solver=str(kit/"bin/eonsim"),ranks=ranks)
    (folder/"request.json").write_text(json.dumps(request))
    p=subprocess.run([runtime/"engine/python/bin/python3","-I","-B","-X","utf8",runtime/"SuiteWorker.py"],
                     cwd=folder,env=environment,text=True,capture_output=True,timeout=600)
    if p.returncode:raise RuntimeError(f"{folder}: {p.stderr[-1800:]}")
    view=json.loads((folder/"result.eonview").read_bytes())
    log=(folder/"solver.log").read_text()
    assert "status=success" in log and view["module"]=="sim" and view["version"]==1
    pressure=view["fields"].index("压力 (Pa)")
    assert any("速度" in n for n in view["fields"])
    if ranks>1:assert view.get("output","").endswith(".pvtu") or view.get("times")
    y=[v for v, in struct.iter_unpack("<d",(folder/f"field{pressure}.bin").read_bytes())]
    assert len(y)==view["count"] and all(map(math.isfinite,y))
    print("PASS",name,"ranks",ranks,"nodes",view["count"],"pressure",min(y),max(y),folder.name,flush=True)
    if source==example:assert max(abs(v-2) for v in y)<1e-6
    return folder,y

if __name__=="__main__":
    for n in sys.argv[3:] or ["1","2"]:launch("Couette",int(n))
