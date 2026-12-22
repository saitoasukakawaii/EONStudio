"""Run the hardware renderer checks outside the solver using synthetic or saved data."""
import argparse
from array import array
import json
import math
from pathlib import Path
import subprocess


def tube(folder):
    folder.mkdir()
    rings, sectors = 1025, 512
    circles = [(math.cos(2*math.pi*j/sectors), math.sin(2*math.pi*j/sectors)) for j in range(sectors)]
    # Large world offset checks double-precision centring before the float upload.
    with (folder/"xyz.bin").open("wb") as xyz, (folder/"field0.bin").open("wb") as field, \
            (folder/"outer.bin").open("wb") as triangles:
        for i in range(rings):
            x = i/(rings-1)-.5
            radius = .14-.055*math.exp(-100*x*x)
            points, values, idx = array("d"), array("d"), array("i")
            for j,(c,s) in enumerate(circles):
                points.extend((x+1e6, radius*c-1e6, radius*s))
                values.append((x+.5)*.7+(1+s)*.15)
                if i+1<rings:
                    a, b = i*sectors+j, i*sectors+(j+1)%sectors
                    idx.extend((a,b,a+sectors,b,b+sectors,a+sectors))
            points.tofile(xyz)
            values.tofile(field)
            idx.tofile(triangles)
    path = folder/"result.eonview"
    path.write_text(json.dumps(dict(version=1,module="mesh",count=rings*sectors,fields=["scalar"])),encoding="utf8")
    return path


def volume(folder):
    folder.mkdir()
    n, slices = 1024, 48
    row=bytes(range(256))*4
    with (folder/"gray.bin").open("wb") as gray, (folder/"mask.bin").open("wb") as mask:
        for z in range(slices):
            gray.write((row[z:]+row[:z])*n)
            mask.write(bytes(n*(230+z))+bytes([1])*(n*500)+bytes(n*(n-730-z)))
    (folder/"profile.csv").write_text("z,a,r\n"+"".join(f"{z},1,1\n" for z in range(slices)),encoding="utf8")
    path=folder/"result.eonview"
    path.write_text(json.dumps(dict(version=1,module="image",count=slices,fields=["a","r"],
                                    shape=[n,n,slices],spacing=[1,1,2])),encoding="utf8")
    return path


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("app",type=Path)
    parser.add_argument("root",type=Path)
    parser.add_argument("results",type=Path,nargs="*")
    args=parser.parse_args()
    root=args.root.resolve()
    root.mkdir()
    for i,scene in enumerate([tube(root/"tube"),volume(root/"volume"),*args.results]):
        report=root/f"timing-{i}.json"
        status=subprocess.run([args.app.resolve()/"EONStudio.exe","--render-check",scene.resolve(),report],
                              cwd=root,timeout=180)
        if status.returncode:
            error=root/"smoke-error.txt"
            raise RuntimeError(error.read_text("utf-8-sig") if error.exists() else str(status.returncode))
        info=json.loads(report.read_bytes())
        assert info["devices"] and all(d["medianMs"]>0 for d in info["devices"])
        print(info,flush=True)
