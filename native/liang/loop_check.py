"""Additional full-tree mesh/time cases and a short exact-vs-held Newton comparison."""
from pathlib import Path
import json
import subprocess
import argparse
import tempfile
import numpy as np

def generate(folder):
    for name in ("mesh41","mesh61","mesh81","halfstep"):
        m=json.loads((folder/"loop_level0.json").read_bytes())
        if name.startswith("mesh"):
            m["domains"][1]["config"]["network"][20]["M"]=int(name[4:])
        else:
            m["settings"].update(macro_dt_s=.00125,field_stride=8)
        (folder/f"loop_{name}.json").write_text(json.dumps(m,indent=2))

def benchmark(base,output=None):
    manifest=json.loads((base/"cases/loop_tree_cycle.json").read_bytes())
    manifest["settings"]["duration_s"]=.06
    manifest["domains"][1]["config"]["Cuff"].update(start_s=.01,inflate_s=.03,hold_s=.01,deflate_s=.01,peak_mmhg=20)
    def solve(config):
        with tempfile.TemporaryDirectory() as job:
            root=Path(job)
            (root/"model.json").write_text(json.dumps(config))
            p=subprocess.run([base/"native/eon-multiscale.exe","model.json","out"],cwd=root,capture_output=True)
            if p.returncode:raise RuntimeError(p.stderr[-500:])
            def col(file,index):
                return np.loadtxt(root/"out"/(file+".csv"),delimiter=",",skiprows=1,usecols=index)
            assert np.allclose(col("cuff",1),np.arange(1,49)*.00125,rtol=0,atol=1e-14)
            return {"pressure_pa":col("interfaces",2),"exchange_m3":col("exchanges",5),
                    "cuff_mmhg":col("cuff",6),"area_m2":col("fields",5)}
    held=solve(manifest)
    for domain in manifest["domains"]:domain.pop("port_admittance_m3_pa_s")
    fd=solve(manifest)
    diff={key:float(abs(held[key]-fd[key]).max()) for key in held}
    assert diff["pressure_pa"]<.01 and diff["cuff_mmhg"]<1e-5 and diff["exchange_m3"]<1e-12 and diff["area_m2"]<1e-10
    print(diff)
    out=output or base/"results"
    out.mkdir(parents=True,exist_ok=True)
    (out/"predictor.json").write_text(json.dumps(diff,indent=2,allow_nan=False))
if __name__=="__main__":
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("root",type=Path)
    cli.add_argument("--out",type=Path)
    cli.add_argument("--generate",action="store_true",help="Write spatial and temporal controls")
    a=cli.parse_args()
    if a.generate:generate(a.root/"cases")
    benchmark(a.root.resolve(),a.out)

