"""Exercise real, separately launched WPF programs and their saved data."""
import argparse
import json
import os
from pathlib import Path
import subprocess


def check(app,root,skip_sim=False):
    root.mkdir()
    def run(name,program,source=None,command="--suite-check"):
        work=root/name
        work.mkdir()
        target=work/"check"
        args=[app/(program+".exe"),command,target]
        if source is not None:
            args.append(source)
        env=dict(os.environ,LOCALAPPDATA=str(work),TEMP=str(work),TMP=str(work),
                 PATH=os.environ["SystemRoot"]+r"\System32;"+os.environ["SystemRoot"])
        result=subprocess.run(args,env=env,cwd=work,timeout=450)
        if result.returncode or not (target/"passed.txt").exists():
            error=work/"smoke-error.txt"
            raise RuntimeError(error.read_text("utf-8-sig") if error.exists() else str(result.returncode))
        info=(target/"passed.txt").read_text("utf-8-sig").splitlines()
        print(name,info[0],flush=True)
        if command=="--suite-check":
            for image in (name+".png","small.png","post.png"):
                assert (target/image).stat().st_size>5000
            return Path(info[1])
    run("launcher","EONStudio",command="--home-check")
    image=run("image","EONMedImage")
    mesh=run("mesh","EONMesh",image/"tube.json")
    if not skip_sim:
        sim=run("sim","EONSim",mesh/"mesh/fluid.msh")
        assert (mesh/"mesh/fluid.msh").read_bytes()==(sim/"fluid.msh").read_bytes()
        assert (sim/"solution.vtu").is_file()
        assert json.loads((sim/"result.eonview").read_bytes())["count"]==json.loads((mesh/"result.eonview").read_bytes())["count"]
    run("cardio","EONCardio",command="--figure-check")
    run("studio","EONStudio",command="--workflow-check")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("app",type=Path)
    parser.add_argument("root",type=Path)
    parser.add_argument("--skip-sim",action="store_true")
    args=parser.parse_args()
    check(args.app.resolve(strict=True),args.root.resolve(),args.skip_sim)
