"""Isolated numerical adapter. The parent supplies a new job directory as cwd."""
from pathlib import Path
import hashlib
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
    if req.get("loop_example") and not req["source"]:
        from eonmedimage.vascular.cta_network import phantom
        vol=phantom(blind=req.get("blind_example",False))
        write_volume(vol,"phantom.npz")
    elif req.get("bifurcation") and not req["source"]:
        from eonmedimage.vascular.cta import phantom
        vol=phantom()
        write_volume(vol,"phantom.npz")
    elif req.get("seriesKey"):
        from eonmedimage.vascular.series import read_crop
        vol=read_crop(req["source"],req["seriesKey"],req.get("crop"),dual=bool(req.get("dual")))
    elif req["source"] and Path(req["source"]).is_dir():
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
    dual=bool(req.get("dual"))
    def seeds(key):
        coords=[s for s in req.get(key,"").replace("；",";").split(";") if s.strip()]
        if not coords:
            raise ValueError("请分别指定真腔和假腔种子")
        return [[float(t) for t in s.replace("，",",").split(",")] for s in coords]
    if req["seed"].strip() or dual:
        true=seeds("seed")
        if not dual and len(true)>1:
            raise ValueError("普通模式请只输入一个种子")
        p=np.asarray(true[0],float)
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
    overlay=mask
    if dual:
        from eonmedimage.vascular.cta_network import split_lumens
        anatomy,report=split_lumens(vol,vol.with_data(mask,"mask"),true,seeds("false_seed"))
        overlay=anatomy.data
        write_volume(anatomy,"anatomy.npz")
        report['labels_sha256']=hashlib.sha256(Path("anatomy.npz").read_bytes()).hexdigest()
        save("anatomy.json",report)
    # The desktop clients read z-major slices. Retain physical geometry separately for round-trips.
    small=data.ravel()[::max(1,data.size//500000)]
    lo,hi=map(float,np.percentile(small,[.1,99.9]))
    if hi<=lo:
        lo,hi=float(data.min()),float(data.max())
    with open("gray.bin","wb") as g,open("mask.bin","wb") as b:
        for k in range(data.shape[2]):
            np.clip((data[:,:,k].T-lo)*(255/max(hi-lo,1.e-18)),0,255).astype(np.uint8).tofile(g)
            overlay[:,:,k].T.astype(np.uint8).tofile(b)
    area=mask.sum(axis=(0,1))*spacing[0]*spacing[1]
    position=spacing[2]*np.arange(len(area))
    radii=np.sqrt(area/np.pi)
    np.savetxt("profile.csv",np.column_stack((position,area,radii)),delimiter=",",
               header="z_mm,area_mm2,equivalent_radius_mm",comments="")
    # This is an explicit straight, equal-area surrogate, never a reconstructed surface.
    active=np.flatnonzero(area>0)
    handoff=not (req.get("bifurcation") or dual or req.get("loops") or req.get("loop_example")) and len(active)>1 and np.all(np.diff(active)==1)
    if handoff:
        pick=active[np.unique(np.linspace(0,len(active)-1,min(32,len(active)),dtype=int))]
        stations=[dict(x=round(float(position[i]-position[pick[0]]),8),radius=float(radii[i])) for i in pick]
        save("tube.json",dict(version=1,units="mm",geometry=dict(type="tube",stations=stations,
             sectors=16,radial_layers=3,axial_size=max(.5,float(spacing[2]))),quality={"min_mean_ratio":.01}))
    if dual:
        return dict(shape=list(vol.shape),spacing=spacing.tolist(),spatial=vol.spatial.to_dict(),dual=True,
                    metrics=[["真腔 · 青色",f"{report['counts']['1']*np.prod(spacing):.4g} mm³"],
                             ["假腔 · 橙色",f"{report['counts']['2']*np.prod(spacing):.4g} mm³"],
                             ["候选交通口",str(len(report["contacts"]))]],handoff=False,
                    fields=["总横截面积 (mm²)","总等效半径 (mm)"],count=len(area))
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


def field_job(path,mesh_only=False,directory=Path("."),*,cta=False):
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
    if cta:
        triangles=model.get_cells_type("triangle")
        tags=model.get_cell_data("gmsh:physical","triangle")
        # Keep the display classes separate from the actual Gmsh physical tags.
        values,counts=np.unique(tags,return_counts=True)
        boundaries={str(int(tag)):int(n) for tag,n in zip(values,counts)}
        partition=np.ones(len(xyz))
        partition[triangles[tags==1]]=0
        partition[triangles[(tags==2)|(tags>=100)]]=2
        fields["端口示意 · 0 入 / 1 壁 / 2 出"]=partition
        if Path("lumen-labels.bin").is_file():
            from scipy.spatial import cKDTree
            with np.load("lumen.npz",allow_pickle=False) as source:
                p=source["points"]*.001
            labels=np.fromfile("lumen-labels.bin",dtype="u1")
            if len(labels)!=len(xyz) or len(p)!=len(xyz) or set(np.unique(labels))!={1,2}:
                raise ValueError("真假腔节点标签与网格不一致")
            if np.allclose(p,xyz,rtol=0,atol=1e-11):
                values=labels
            else:
                dist,idx=cKDTree(p).query(xyz)
                if dist.max()>1e-11 or len(np.unique(idx))!=len(xyz):
                    raise ValueError("节点重排后无法一一匹配真假腔标签")
                values=labels[idx]
            fields["管腔分区 · 1 真 / 2 假"]=values.astype(float)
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
                **({"boundaryFaces":boundaries} if cta else {}),
                bounds=[xyz.min(axis=0).tolist(), xyz.max(axis=0).tolist()],
                ranges={name:[float(values.min()),float(values.max())] for name,values in fields.items()})


def vascular_job(req):
    from eonmedimage.io.volume import read_volume
    from eonmedimage.vascular import cta
    folder=Path(req["source"])
    if req["module"]=="sections":
        mask=read_volume(folder/"mask.npz","mask")
        if mask.data.size>128000000 or (folder/"gray.bin").stat().st_size!=mask.data.size:
            raise ValueError("需要同一份影像的 mask.npz 与 gray.bin")
        gray=np.memmap(folder/"gray.bin",dtype="u1",mode="r",shape=mask.shape[::-1]).T
        anatomy=None
        if req.get("dual"):
            meta=folder/"anatomy.json"
            if meta.stat().st_size>500000:
                raise ValueError("标签信息过大")
            file=folder/"anatomy.npz"
            report=json.loads(meta.read_bytes())
            if file.stat().st_size>256*1024**2 or hashlib.sha256(file.read_bytes()).hexdigest()!=report.get("labels_sha256"):
                raise ValueError("标签与交通口记录不一致，请重新分割")
            anatomy=(read_volume(file,"label"),report)
        cta.analyze(mask,gray,Path.cwd(),interval=req["interval"],spur=req["spur"],closing=req["closing"],
                    loops=req.get("loops",False),anatomy=anatomy)
    elif req["module"]=="move_center":
        from eonmedimage.vascular.cta_network import recenter
        checked={"expected":req["studyDigest"]} if req.get("studyDigest") else {}
        recenter(folder,Path.cwd(),req["section"],req["point"],**checked)
    else:
        checked={"expected":req["studyDigest"]} if req.get("studyDigest") else {}
        cta.export(folder,Path.cwd(),inlet=req["inlet"],edits=req["edits"],step=req["step"],require_mesh=req["mesh"],
                   approved=req.get("approved",[]),blind=req.get("blind",[]),**checked)


def axial_job(req):
    from eonmedimage.vascular import axial,axial_fsi
    from eonmedimage.io.volume import read_volume
    source=req["source"]
    if req["module"]=="axial":
        if not source:
            image=axial.phantom()
        elif Path(source).is_dir():
            image=axial.read_ct_crop(source,req["series"],req["box"])
        else:
            image=read_volume(source)
        result=axial.segment(image,low=req["low"],thrombus=req["thrombus"],
                             wall=req["wall"],flap=req["flap"],swap=req["swap"])
        axial.save_study(image,result,Path.cwd())
    else:
        study=axial_fsi.load_study(source,expected_digest=req["studyDigest"])
        axial_fsi.generate(study,Path.cwd(),step=req["step"],radial=req["radial"],
                           strips=req["strips"],approved=req["approved"],reverse=req["reverse"])
        axial_fsi.build_bundle(Path.cwd())


def aorta_job(req):
    from eonmedimage.vascular import axial,axial_fsi,aorta,aorta_mesh
    stage=req["module"]
    src=req["study"]
    if stage=="correct":
        axial.revise(src,Path.cwd(),req["edits"],req["digest"])
        return
    study=axial_fsi.load_study(src,expected_digest=req["digest"])
    if stage=="overview":
        box=req["box"]
        image=aorta.read_range(req["source"],req["series"],box)
        aorta.prepare(image,study,Path.cwd(),box[::2])
    elif stage=="aorta":
        aorta.track_cached(req["source"],study,Path.cwd(),req["proximal"],req["distal"],
                           req["targets"],req["step"],req["low"],req["depth"],req.get("children",[]),
                           req.get("organs",[]),auto_organs=req.get("autoOrgans",True),history=req.get("history"),
                           include_suspect=req.get("includeSuspect") is True)
    else:
        src=Path(req["source"])/"routes.json"
        if src.stat().st_size>8000000:
            raise ValueError("路径文件过大")
        raw=src.read_bytes()
        if hashlib.sha256(raw).hexdigest()!=req["routeDigest"]:
            raise ValueError("复核后的路径已改变")
        routes=json.loads(raw)
        pockets={}
        for key,*values in req.get('pockets',[]):
            if key not in req["selected"] or key in pockets or not 3<=len(values)<=11:
                raise ValueError("双腔支路必须已勾选。每支一行，填写起点、各破口、终点和侧向")
            pockets[key]=values
        for order,branch in enumerate(routes["branches"]):
            if branch['id'] in pockets:
                branch['pocket']=pockets[branch['id']]
            branch["radius"]=req["radii"][order]
            name=req["names"][order].strip()
            if not 1<=len(name)<=60:
                raise ValueError("分支名称需为 1 至 60 个字符")
            if name!=branch["name"]:
                branch.update(proposed_name=branch["name"],name=name,name_status="edited")
        from eonmedimage.vascular.mural import load_selection
        clot=load_selection(req["study"],study,req["clots"],req["modulus"],
            req.get("clotDensity",1060.),req.get("clotPoisson",.43),req.get("clotLaw","linear"),req.get("attach",0.))
        if clot is not None:
            clot['contact_level']=req.get("contactLevel",1)
        report=aorta_mesh.generate(study,routes,Path.cwd(),selected=req["selected"],approved=req["approved"],
                            ends=req["ends"],clot=clot)
        aorta_mesh.voxelize(Path.cwd(),req["volume"],routes["low"])
        aorta_mesh.low_signal(Path.cwd(),req["volume"],req["study"],study)
        axial_fsi.build_bundle(Path.cwd())
        if clot is not None and json.loads(Path("thrombus-material.json").read_bytes()).get("contact_step_mm"):
            from eonmedimage.vascular.contact_audit import read_grid
            _,independent=read_grid(Path.cwd())
            save("contact-check.json",independent)
        topo=json.loads(Path("topology.json").read_bytes())["domains"]["fluid"]["patches"]
        if topo["1"]["components"]!=report["inlets"] or topo["2"]["components"]!=report["outlets"]:
            raise ValueError("重读网格后的出入口数目与 1D 工程不一致")
        save("paths.json",routes)
        feeds={b['id']:b['feed'] for b in report['branches']}
        save("lumen-tracks.json",dict(main=routes['lumen'],association=routes.get("association"),
            include_suspect=routes.get('include_suspect',False),suspect_ids=routes.get('suspect_ids',[]),
            excluded=[dict(id=b['id'],parent=b['parent'],previous_parent=b.get('previous_parent'),
                           corridor=b['corridor']) for b in routes.get('excluded_branches',[])],
            automatic_organs=routes['automatic_organs'],branches=[
            dict(id=b["id"],parent=b.get("parent",0),name=b["name"],status=b["name_status"],
                 junction_evidence=b["junction_evidence"],modeled_feed=feeds[b["id"]],
                 bone=b.get("bone"),corridor=b.get("corridor"),lineage=b.get("lineage"),previous_parent=b.get("previous_parent"),
                 suggested_pocket=b["suggested_pocket"],modeled_pocket=b.get("pocket"),
                 endpoint=b.get("endpoint"),source_hint=b["source_hint"],lumen=b["lumen"])
                 for b in routes["branches"] if b["id"] in req["selected"]]))


def mesh_job(req):
    if req["source"].lower().endswith(".msh"):
        return field_job(req["source"],True)
    from eonmesh.bundle import build
    recipe=json.loads(req["text"])
    geom=recipe["geometry"]
    if geom["type"]=="tet_mesh":
        if geom.get("path")=="fsi.npz":
            from eonmedimage.vascular.axial_fsi import build_bundle
            if (set(geom)!={"type","path","fluid_components"} or recipe.get("units")!="mm"
                    or set(recipe)!={"geometry","version","units","quality"}):
                raise ValueError("FSI 配方必须使用毫米制共形 Tet4")
            import zipfile
            path=Path(req["source"]).parent/"fsi.npz"
            with zipfile.ZipFile(path) as z:
                if len(z.infolist())!=6 or sum(p.file_size for p in z.infolist())>192*1024**2:
                    raise ValueError("FSI 网格过大")
            shutil.copyfile(path,"fsi.npz")
            material=path.with_name("thrombus-material.json")
            record=path.with_name("model.json")
            if record.exists() and json.loads(record.read_bytes()).get("thrombus_in_solid") and not material.exists():
                raise ValueError("缺少附壁材料映射，请保留完整的导出目录")
            if material.exists():
                if material.stat().st_size>4000000:
                    raise ValueError("附壁材料映射过大")
                shutil.copyfile(material,material.name)
                for name in ("thrombus-full.npz","thrombus-full.obj"):
                    ref=path.with_name(name)
                    if ref.is_file() and ref.stat().st_size<=64*1024**2:
                        shutil.copyfile(ref,name)
            save("eonmesh.json",recipe)
            build_bundle(Path.cwd())
            view=field_job("mesh/solid.msh",True)
            view.update(output="FSI · solid.msh",handoff=False)
            return view
        if geom!={"type":"tet_mesh","path":"lumen.npz"} or recipe.get("units")!="mm" or (
                set(recipe)-{"geometry","version","units","quality"}):
            raise ValueError("此处只接受 EONMedImage 的毫米制 lumen.npz 配方")
        import zipfile
        path=Path(req["source"]).parent/"lumen.npz"
        with zipfile.ZipFile(path) as z:
            if len(z.infolist())!=6 or sum(p.file_size for p in z.infolist())>192*1024**2:
                raise ValueError("血管网格数据超过限制")
        shutil.copyfile(path,"lumen.npz")
        ids=path.with_name("lumen-labels.bin")
        info=path.with_name("tree1d.json")
        if info.exists() and info.stat().st_size>4000000:
            raise ValueError("血管网络记录过大")
        meta=json.loads(info.read_bytes()) if info.exists() else {}
        receipt=path.with_name("cta-manifest.json")
        if receipt.is_file():
            if receipt.stat().st_size>4000000:
                raise ValueError("重建记录过大")
            manifest=json.loads(receipt.read_bytes())
            if (manifest.get("format")!="eonstudio-cta-model" or manifest.get("version")!=1 or not info.is_file()
                    or hashlib.sha256(info.read_bytes()).hexdigest()!=manifest["files"].get("tree1d.json")
                    or manifest["files"].get("lumen.npz")!=meta.get("mesh_sha256")):
                raise ValueError("模型目录内的端口记录与网格不一致，请重新导出。")
        if "mesh_sha256" in meta and hashlib.sha256(Path("lumen.npz").read_bytes()).hexdigest()!=meta["mesh_sha256"]:
            raise ValueError("参考网格校验失败，请从同一套截面记录重新生成。")
        if "mesh_labels_sha256" in meta and not ids.is_file():
            raise ValueError("缺少 lumen-labels.bin，请保留完整导出目录")
        if ids.exists():
            if ids.stat().st_size>2000000:
                raise ValueError("网格标签过大")
            if (hashlib.sha256(ids.read_bytes()).hexdigest()!=meta.get("mesh_labels_sha256")
                    or hashlib.sha256(Path("lumen.npz").read_bytes()).hexdigest()!=meta.get("mesh_sha256")):
                raise ValueError("网格与标签的校验值不符，请重新导出")
            shutil.copyfile(ids,"lumen-labels.bin")
        save("recipe.json",recipe)
        report=build("recipe.json","mesh")
        save("quality.json",report)
        result=field_job("mesh/fluid.msh",True,cta=True)
        result.update(output="CTA · fluid.msh",handoff=False)
        if meta.get("mesh_method")=="section_sweep_cartesian_tet4":
            faces=result["boundaryFaces"]
            ports=meta["ports"]
            tags={str(p["tag"]) for p in ports if not p.get("closed")}
            if (set(faces)!=tags|{"3"} or len(tags)!=sum(not p.get("closed") for p in ports)
                    or "1" not in tags or "2" not in tags or "3" in tags
                    or any(p["tag"]!=3 if p.get("closed") else faces[str(p["tag"])]!=p["triangles"] for p in ports)
                    or result["count"]!=meta["vertices"]):
                raise ValueError("实际四面体网格端口与模型记录不一致，不能沿用这些边界标签。")
            result["vascularMesh"]=dict(ports=ports,step=meta["mesh_step_mm"],regularized=meta["regularized_voxels"],
                                        inlet=meta["inlet"],segments=len(meta["segments"]),faces=faces,units="m")
        return result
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
        # Older Windows suites ship a serial VTU viewer without paired_series.
        # Keep its final fluid snapshot fallback for single-rank runs only.
        if os.name!="nt" or ranks>1 or (MODULES/"lib/eonmesh/paired_series.py").is_file():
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
    if mode in ("dicom_index","dicom_preview"):
        from eonmedimage.vascular import series
        if mode=="dicom_index":
            save("series.json",series.catalog(req["source"]))
        else:
            save("preview.json",series.preview(req["source"],req["seriesKey"],Path.cwd()))
        return
    if mode in ("overview","aorta","aorta_fsi","correct"):
        aorta_job(req)
        return
    if mode in ("axial","axial_fsi"):
        axial_job(req)
        return
    if mode=="branch_cpr":
        from eonmedimage.vascular import studio_cpr
        studio_cpr.reformat(Path(req["source"]), Path.cwd(), digest=req["studyDigest"],
                            branch=req["branch"], projection=req["projection"], thickness=req["thickness"])
        return
    if mode in ("sections","reconstruct","move_center"):
        vascular_job(req)
        return
    view={"image":image_job,"mesh":mesh_job,"sim":sim_job}[mode](req)
    view.update(version=1,module=mode)
    save("result.eonview",view)


if __name__=="__main__":
    try:
        run()
    except Exception as exc:
        print(str(exc),file=sys.stderr)
        sys.exit(1)
