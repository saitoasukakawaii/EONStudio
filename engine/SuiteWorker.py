"""Isolated numerical adapter. The parent supplies a new job directory as cwd."""
from pathlib import Path
import json
import os
import shutil
import subprocess
import sys

MODULES=Path(__file__).resolve().parent/"modules"
sys.path.insert(0,str(MODULES/"lib"))
os.environ["EONMEDIMAGE_BACKEND"]="cpp"
os.environ["OPENBLAS_NUM_THREADS"]="1"
import numpy as np


def save(file,data):
    Path(file).write_text(json.dumps(data,ensure_ascii=False,allow_nan=False,indent=2),encoding="utf8")


def image_job(req):
    from eonmedimage import ImageVolume, Spatial
    from eonmedimage.io.volume import read_volume, write_volume
    from eonmedimage.backend import native
    if req["source"] and Path(req["source"]).is_dir():
        from eonmedimage.io.dicom import list_series, read_series
        series=list_series(req["source"])
        if len(series)!=1:
            raise ValueError(f"找到 {len(series)} 个 DICOM 序列，请选择只含一组经典 CT 或 MR 的目录")
        vol=read_series(req["source"],next(iter(series)))
    elif req["source"]:
        vol=read_volume(req["source"])
    else:
        x,y,z=np.ogrid[-48:48,-48:48,0:81]
        radius=3.2-1.25*np.exp(-((z-40)/10)**2)
        values=np.where((x*.14)**2+(y*.14)**2<=radius**2,340.,32.)
        values+=np.random.default_rng(81).normal(0,16,values.shape)
        vol=ImageVolume(values.astype(np.float32),Spatial(spacing=[.14,.14,.4]))
        write_volume(vol,"phantom.npz")
    if vol.data.size>128_000_000:
        raise ValueError("体数据超过 1.28 亿体素，请先裁剪感兴趣区")
    spacing=vol.spatial.spacing
    low,high,sigma=req["low"],req["high"],req["sigma"]
    if low>high or sigma<0 or np.max(sigma/spacing)>128:
        raise ValueError("请核对阈值上下限和高斯尺度")
    source=np.ascontiguousarray(vol.data,dtype=np.float32)
    data=native.gaussian(source,sigma/spacing) if sigma else source
    if req["seed"].strip():
        p=np.array([float(t) for t in req["seed"].replace("，",",").split(",")])
        if p.shape!=(3,) or not np.isfinite(p).all():
            raise ValueError("请输入 LPS 毫米坐标 x,y,z")
        seed=np.floor(vol.spatial.index(p)+.5).astype(int)
        if (seed<0).any() or (seed>=vol.shape).any():
            raise ValueError("种子超出图像范围")
        mask=np.asarray(native.region_grow(data,[tuple(map(int,seed))],float(low),float(high)),bool)
    else:
        mask=(data>=low)&(data<=high)
    n=int(mask.sum())
    if not n:
        raise ValueError("阈值区间内没有体素，请调整上下限")
    write_volume(vol.with_data(mask.astype(np.uint8),"mask"),"mask.npz")
    write_volume(vol.with_data(mask.astype(np.uint8),"mask"),"mask.mha")
    # The desktop clients read z-major slices. Retain physical geometry separately for round-trips.
    small=data.ravel()[::max(1,data.size//500000)]
    lo,hi=map(float,np.percentile(small,[.1,99.9]))
    if hi<=lo:
        lo,hi=float(data.min()),float(data.max())
    with open("gray.bin","wb") as g,open("mask.bin","wb") as b:
        for k in range(data.shape[2]):
            np.clip((data[:,:,k].T-lo)*(255/max(hi-lo,1.e-18)),0,255).astype(np.uint8).tofile(g)
            mask[:,:,k].T.astype(np.uint8).tofile(b)
    area=mask.sum(axis=(0,1))*spacing[0]*spacing[1]
    position=spacing[2]*np.arange(len(area))
    radii=np.sqrt(area/np.pi)
    np.savetxt("profile.csv",np.column_stack((position,area,radii)),delimiter=",",
               header="z_mm,area_mm2,equivalent_radius_mm",comments="")
    # This is an explicit straight, equal-area surrogate, never a reconstructed surface.
    active=np.flatnonzero(area>0)
    handoff=len(active)>1 and np.all(np.diff(active)==1)
    if handoff:
        pick=active[np.unique(np.linspace(0,len(active)-1,min(32,len(active)),dtype=int))]
        stations=[dict(x=round(float(position[i]-position[pick[0]]),8),radius=float(radii[i])) for i in pick]
        save("tube.json",dict(version=1,units="mm",geometry=dict(type="tube",stations=stations,
             sectors=16,radial_layers=3,axial_size=max(.5,float(spacing[2]))),quality={"min_mean_ratio":.01}))
    return dict(shape=list(vol.shape),spacing=spacing.tolist(),spatial=vol.spatial.to_dict(),
                metrics=[["掩膜体积",f"{n*np.prod(spacing):.4g} mm³"],["选中体素",f"{n:,}"],
                         ["显示灰度",f"{lo:.4g} – {hi:.4g}"]],handoff=bool(handoff),
                fields=["横截面积 (mm²)","等效半径 (mm)"],count=len(area))


def shell(cells,kind):
    faces={"tetra":[(0,1,2),(0,2,3),(0,3,1),(1,2,3)],
           "hexahedron":[(0,1,2,3),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)],
           "wedge":[(0,1,2),(3,4,5),(0,1,4,3),(1,2,5,4),(2,0,3,5)],
           "pyramid":[(0,1,2,3),(0,1,4),(1,2,4),(2,3,4),(3,0,4)]}
    result=[]
    for size in (3,4):
        groups=[cells[:,f] for f in faces[kind] if len(f)==size]
        if not groups:
            continue
        arr=np.concatenate(groups)
        _,ids,count=np.unique(np.sort(arr,axis=1),axis=0,return_index=True,return_counts=True)
        out=arr[ids[count==1]]
        result.append(out[:,:3])
        if size==4:
            result.append(out[:,[0,2,3]])
    return np.concatenate(result)


def field_job(path,mesh_only=False,directory=Path(".")):
    import meshio
    if Path(path).suffix.lower()==".pvtu" or directory!=Path("."):
        from eonmesh.paired_series import read_field
        model=read_field(path)
    else:
        model=meshio.read(path)
    directory.mkdir(parents=True,exist_ok=True)
    xyz=np.ascontiguousarray(model.points,dtype="<f8")
    if xyz.shape[1]!=3 or not 3<=len(xyz)<=2_000_000 or not np.isfinite(xyz).all():
        raise ValueError("需要有效的三维节点坐标，最多 200 万个节点")
    blocks=[b for b in model.cells if b.type in ("tetra","hexahedron","wedge","pyramid")]
    if not blocks:
        blocks=[b for b in model.cells if b.type in ("triangle","quad")]
    total=sum(len(b.data) for b in blocks)
    if not 0<total<=2_000_000:
        raise ValueError("需要支持的线性网格，最多 200 万个单元")
    outer,cut=[],[]
    sums=np.zeros(len(xyz))
    weights=np.zeros(len(xyz))
    qmin=1.
    volume=0.
    mid=.5*(xyz[:,1].min()+xyz[:,1].max())
    for block in blocks:
        t=block.data
        if not len(t):
            continue
        if t.min()<0 or t.max()>=len(xyz):
            raise ValueError("单元节点索引越界")
        if block.type in ("triangle","quad"):
            outer.append(t[:,:3])
            if block.type=="quad":
                outer.append(t[:,[0,2,3]])
            continue
        outer.append(shell(t,block.type))
        half=t[xyz[t,1].mean(axis=1)<mid]
        if 0<len(half)<len(t):
            cut.append(shell(half,block.type))
        if block.type=="tetra" and mesh_only:
            pts=xyz[t]
            v=np.linalg.det(pts[:,1:]-pts[:,:1])/6.
            if (v<=0).any():
                raise ValueError("包含翻转或零体积四面体")
            edges=sum(((pts[:,i]-pts[:,j])**2).sum(axis=1) for i in range(4) for j in range(i))
            quality=12*np.power(3*v,2/3)/edges
            qmin=min(qmin,float(quality.min()))
            volume+=float(v.sum())
            for i in range(4):
                np.add.at(sums,t[:,i],quality)
                np.add.at(weights,t[:,i],1.)
    xyz.tofile(directory/"xyz.bin")
    np.concatenate(outer).astype("<i4").tofile(directory/"outer.bin")
    if cut:
        np.concatenate(cut).astype("<i4").tofile(directory/"cut.bin")
    fields={}
    metrics=[["节点",f"{len(xyz):,}"],["单元",f"{total:,}"]]
    if volume>0:
        fields["节点平均质量"]=sums/np.maximum(weights,1)
        metrics.append(["最小平均比",f"{qmin:.5g}"])
        metrics.append(["四面体体积",f"{volume:.5g} m³"])
    for name,values in model.point_data.items():
        if name in ("mesh_node_id","owner","algebra_node_id"):
            continue
        values=values.reshape(len(xyz),-1)
        if not np.isfinite(values).all():
            raise ValueError("场数据包含非有限值 "+name)
        label={"pressure":"压力 (Pa)","velocity":"速度 (m/s)","displacement":"位移 (m)","mesh_displacement":"网格位移 (m)"}.get(name,name)
        if values.shape[1]==1:
            fields[label]=values[:,0]
        else:
            fields[label+" · 模"]=np.linalg.norm(values,axis=1)
            for i,suffix in enumerate("XYZ"[:values.shape[1]]):
                fields[label+" · "+suffix]=values[:,i]
    if "压力 (Pa)" in fields:
        fields={"压力 (Pa)":fields["压力 (Pa)"],**fields}
    if not fields:
        fields={"X (m)":xyz[:,0],"Y (m)":xyz[:,1],"Z (m)":xyz[:,2]}
    for i,values in enumerate(fields.values()):
        values.astype("<f8").tofile(directory/f"field{i}.bin")
    return dict(count=len(xyz),fields=list(fields),metrics=metrics,cut=bool(cut),
                bounds=[xyz.min(axis=0).tolist(), xyz.max(axis=0).tolist()],
                ranges={name:[float(values.min()),float(values.max())] for name,values in fields.items()})


def mesh_job(req):
    if req["source"].lower().endswith(".msh"):
        return field_job(req["source"],True)
    from eonmesh.bundle import build
    recipe=json.loads(req["text"])
    geom=recipe["geometry"]
    if geom["type"]!="tube" or "algorithm" in geom:
        raise ValueError("当前随包生成器支持 tube 配方，其他几何请导入已生成的 MSH")
    stations=geom["stations"]
    if not 2<=len(stations)<=10000:
        raise ValueError("管道配方需要 2 至 10000 个截面")
    intervals=np.diff([float(s["x"]) for s in stations])
    step=float(geom["axial_size"])
    if not np.isfinite(intervals).all() or (intervals<=0).any() or not 0<step<float("inf"):
        raise ValueError("截面坐标应严格递增，轴向尺寸应为正数")
    layers=int(geom["radial_layers"])+int(geom.get("wall_layers",int("thickness" in stations[0])))
    if 3*int(geom["sectors"])*(2*layers-1)*np.ceil(intervals/step).sum()>2_000_000:
        raise ValueError("预计网格超过当前查看器的 200 万单元上限，请调粗网格")
    save("recipe.json",recipe)
    report=build("recipe.json","mesh")
    save("quality.json",report)
    result=field_job("mesh/fluid.msh",True)
    result["handoff"]=True
    return result


def linux(path):
    resolved=Path(path).resolve(strict=True)
    if not resolved.drive or len(resolved.drive)!=2:
        raise ValueError("WSL 求解需要本地盘符路径")
    return "/mnt/"+resolved.drive[0].lower()+resolved.as_posix()[2:]


def paired_job(path,*,after=None):
    from eonmesh.paired_series import paired_fluid_solid
    frames=paired_fluid_solid(path)
    if after is not None:
        frames=[frame for frame in frames if frame[0]>after+1.e-12]
        if not frames:
            raise ValueError("给定时间之后没有配对快照")
    if len(frames)>10000:
        raise ValueError("单次打开最多 10000 对流固快照")
    limits={"fluid":{},"solid":{}}
    lower=np.full(3,np.inf)
    upper=-lower
    for i,(t,fluid,solid) in enumerate(frames):
        for key,filename in (("fluid",fluid),("solid",solid)):
            directory=Path("frames")/f"{i}-{key}"
            view=field_job(filename,directory=directory)
            view.update(version=1,module="sim",output=filename.name,time_s=t)
            lower=np.minimum(lower,view["bounds"][0])
            upper=np.maximum(upper,view["bounds"][1])
            for name,(lo,hi) in view["ranges"].items():
                a,b=limits[key].get(name,(lo,hi))
                limits[key][name]=[min(a,lo),max(b,hi)]
            view["metrics"].append(["物理时间",f"{t:.7g} s"])
            save(directory/"result.eonview",view)
            if i==len(frames)-1 and key=="fluid":
                final=view
                for file in directory.glob("*.bin"):
                    shutil.copyfile(file,file.name)
    final["times"]=[f[0] for f in frames]
    final["domainRanges"]=limits
    final["bounds"]=[lower.tolist(),upper.tolist()]
    final["metrics"].append(["配对快照",str(len(frames))])
    return final


def sim_job(req):
    import yaml
    import hashlib
    def sha256(path):
        checksum=hashlib.sha256()
        with path.open("rb") as stream:
            for block in iter(lambda:stream.read(1<<20),b""):
                checksum.update(block)
        return checksum.hexdigest()
    source=Path(req["source"])
    if source.suffix.lower() in (".vtu",".pvtu"):
        return field_job(source)
    if source.suffix.lower()==".pvd":
        view=paired_job(source)
        stem=source.stem.removesuffix("_solid")
        for key in ("sections","vascular","tissue"):
            sidecar=source.with_name(f"{stem}_{key}.csv")
            if sidecar.is_file() and not sidecar.is_symlink() and sidecar.stat().st_size<=64*(1<<20):
                shutil.copyfile(sidecar,f"solution_{key}.csv")
        return view
    ranks=req.get("ranks",1)
    if type(ranks) is not int or not 1<=ranks<=64:
        raise ValueError("MPI 进程数须为 1 至 64 的整数")
    manifest=None
    if source.suffix.lower()==".eoncase":
        from eonmesh.anatomical_case import verify_manifest
        source,manifest=verify_manifest(source)
        cfg=yaml.safe_load(source.read_text(encoding="utf8"))
        save("input.eoncase.json",manifest)
        for name in ("dissection.json","registration.json","equilibrium.json"):
            if name in manifest["files"]:
                shutil.copyfile(source.parent/name,name)
                if sha256(Path(name))!=manifest["files"][name]:
                    raise ValueError("病例附加文件校验失败")
    else:
        cfg=yaml.safe_load(req["text"])
    if not isinstance(cfg,dict) or not isinstance(cfg.get("mesh"),str):
        raise ValueError("算例必须包含 mesh 文件名")
    copied={}
    def stage(location,name):
        p=(source.parent/location).resolve(strict=True)
        if not p.is_file() or (name.endswith(".msh") and p.suffix.lower()!=".msh"):
            raise ValueError("请核对网格和边界数据文件")
        shutil.copyfile(p,name)
        copied[name]=sha256(Path(name))
        if manifest and copied[name]!=manifest["files"][location]:
            raise ValueError("交接文件在复制时发生了变化")
        return name
    cfg["mesh"]=stage(cfg["mesh"],"fluid.msh")
    domains=cfg.get("fsi",{}).get("domains",{})
    if "solid_mesh" in domains:
        domains["solid_mesh"]=stage(domains["solid_mesh"],"solid.msh")
    for name in ("fsi","fluid"):
        physics=cfg.get(name,{})
        for key in ("wall_reference_file","initial_field_file"):
            if key in physics:
                physics[key]=stage(physics[key],key+".dat")
        for index,item in enumerate([physics.get("inlet",{})]+physics.get("boundaries",[])):
            flow=item.get("flow_rate",{})
            if "nodal_file" in flow:
                flow["nodal_file"]=stage(flow["nodal_file"],f"inlet-{index}.dat")
    metrics=cfg.get("vascular_metrics",{})
    if "map_file" in metrics:
        metrics["map_file"]=stage(metrics["map_file"],"vascular.map")
    cfg["output"]="solution.vtu"
    save("model.yaml",cfg)  # JSON is a YAML subset, including numeric exponents.
    solver=Path(req["solver"]).resolve(strict=True)
    prefix=[]
    binary=str(solver)
    if os.name=="nt" and solver.suffix.lower()!=".exe":
        wsl=Path(os.environ["SYSTEMROOT"])/"System32"/"wsl.exe"
        prefix=[str(wsl),"--cd",linux(Path.cwd()),"--exec","/usr/bin/env","OMP_NUM_THREADS=1","OPENBLAS_NUM_THREADS=1"]
        binary=linux(solver)
    launcher=["mpiexec","-n",str(ranks)]
    if ranks>1 and not prefix:
        mpi=shutil.which("mpiexec")
        if not mpi:
            raise ValueError("找不到与求解器匹配的 mpiexec")
        launcher[0]=mpi
    cmd=[binary,"-case","model.yaml"]
    save("execution.json",dict(schema="eonstudio.anatomical-run.v1",ranks=ranks,
         solver_sha256=sha256(solver),case_sha256=sha256(Path("model.yaml")),inputs=copied,
         source_case_sha256=sha256(source) if source.is_file() else None))
    with open("solver.log","wb") as log:
        def execute(command):
            import signal
            stopping=False
            def cancel(*_):
                # A SIGTERM may interrupt Popen.wait while its lock is held.
                # Only update the flag here. Reap from normal control flow.
                nonlocal stopping
                stopping=True
            previous=signal.signal(signal.SIGTERM,cancel)
            isolated=os.name=="posix"
            try:
                if stopping:
                    raise SystemExit(130)
                with subprocess.Popen(command,stdout=log,stderr=subprocess.STDOUT,
                                      stdin=subprocess.DEVNULL,start_new_session=isolated) as job:
                    while not stopping:
                        try:
                            job.wait(timeout=.12)
                            break
                        except subprocess.TimeoutExpired:
                            continue
                    if stopping:
                        if job.poll() is None:
                            try:
                                if isolated: os.killpg(job.pid,signal.SIGTERM)
                                else: job.terminate()
                            except ProcessLookupError:
                                pass
                            try:
                                job.wait(timeout=3)
                            except subprocess.TimeoutExpired:
                                try:
                                    if isolated: os.killpg(job.pid,signal.SIGKILL)
                                    else: job.kill()
                                except ProcessLookupError:
                                    pass
                                job.wait()
                        raise SystemExit(130)
                    return job
            finally:
                signal.signal(signal.SIGTERM,previous)
        if ranks>1:
            proc=execute(prefix+cmd+["-prepare","partition","-parts",str(ranks)])
            if not proc.returncode:
                proc=execute(prefix+launcher+cmd+["-partition","partition"])
        else:
            proc=execute(prefix+cmd)
    raw=Path("solver.log").read_bytes()
    output=raw.decode("utf-16-le" if b"\0" in raw[:80] else "utf8",errors="replace")
    if proc.returncode or "status=failed" in output:
        raise ValueError("EONSim 运行失败，请检查求解器和运行库。\n"+output[-1700:])
    if Path("solution.pvd").is_file() and Path("solution_solid.pvd").is_file():
        return paired_job(Path("solution.pvd"))
    if ranks>1:
        parallel=Path("solution.pvtu")
        if not parallel.is_file():
            raise ValueError("缺少 MPI 汇总文件，不能用单个分区替代完整结果")
        result=field_job(parallel)
        result["output"]=parallel.name
        return result
    import re
    files=sorted((p for p in Path().glob("solution*.vtu") if "boundary" not in p.stem and "solid" not in p.stem),
                 key=lambda p:tuple(map(int,re.findall(r"[0-9]+",p.stem))))
    if not files:
        raise ValueError("求解完成但未生成可读取的 VTU，请查看 solver.log")
    result=field_job(files[-1])
    result["output"]=files[-1].name
    return result


def run():
    req=json.loads(Path("request.json").read_text(encoding="utf-8-sig"))
    mode=req["module"]
    view={"image":image_job,"mesh":mesh_job,"sim":sim_job}[mode](req)
    view.update(version=1,module=mode)
    save("result.eonview",view)


if __name__=="__main__":
    try:
        run()
    except Exception as exc:
        print(str(exc),file=sys.stderr)
        sys.exit(1)
