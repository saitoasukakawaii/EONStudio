"""Explicit seed review for a dual-lumen research model on the Mac runtime."""
from pathlib import Path
import shutil
import numpy as np
from scipy import ndimage as ndi

from ..core.image import ImageVolume, Spatial
from . import cta
from .multilabel import seeded_anatomy
from .tear_candidates import contact_candidates


def phantom(*, blind=False):
    """Two contrast levels, a returning side branch, and either one or two bridges."""
    x,y,z=np.ogrid[:72,:33,:113]
    trunk=(x-32)**2+(y-16)**2<=5.2**2
    side=np.zeros((72,33,113),bool)
    for a,b in [((32,32),(14,41)),((14,41),(14,71)),((14,71),(32,80))]:
        dx,dz=np.subtract(b,a)
        t=np.clip(((x-a[0])*dx+(z-a[1])*dz)/(dx*dx+dz*dz),0.,1.)
        side|=(x-a[0]-t*dx)**2+(y-16)**2+(z-a[1]-t*dz)**2<=3.2**2
    second=(x-51)**2+(y-16)**2+(z-np.clip(z,20,92))**2<=4.2**2
    for height in ([20] if blind else [20,92]):
        second|=(x-np.clip(x,32,51))**2+(y-16)**2+(z-height)**2<=3.2**2
    data=np.where(trunk|side|second,np.where(x<=41,360.,250.),35.)
    return ImageVolume(data.astype(np.float32),Spatial(origin=[-22.4,-11.2,0],spacing=[.7]*3))


def split_lumens(vol,mask,true,false):
    if vol.data.size>2_000_000:
        raise ValueError("双腔分割最多处理 200 万个体素，请先裁剪感兴趣区。")
    seeds=np.zeros(vol.shape,"u1")
    for label,points in [(1,true),(2,false)]:
        if not 1<=len(points)<=256:
            raise ValueError("请为每个管腔选择 1 – 256 个种子。")
        for point in points:
            if len(point)!=3 or not np.isfinite(point).all():
                raise ValueError("请用 LPS 毫米坐标 x,y,z 指定种子。")
            coord=np.floor(vol.spatial.index(point)+.5).astype(int)
            if (coord<0).any() or (coord>=vol.shape).any() or not mask.data[tuple(coord)]:
                raise ValueError("种子不在所选连通区域内，请检查阈值和两个管腔的种子。")
            if seeds[tuple(coord)] not in (0,label):
                raise ValueError("真腔和假腔不能共用种子。")
            seeds[tuple(coord)]=label
    anatomy,report=seeded_anatomy(vol,mask,vol.with_data(seeds,"label"),ambiguity=0.)
    if report["unknown_inside"] or any(ndi.label(anatomy.data==n)[1]!=1 for n in (1,2)):
        raise ValueError("两腔存在未定标签或不连续区域，请增加种子并复核分割。")
    contacts=contact_candidates(*(mask.with_data(anatomy.data==i,"mask") for i in (1,2)))
    candidates=contacts["candidates"]
    if not 1<=len(candidates)<=64:
        raise ValueError("未找到可复核的接触面或候选过多，请检查分割范围。")
    # Number by acquisition index, never by floating point LPS components.
    candidates.sort(key=lambda c: tuple(vol.spatial.index(c["centroid_lps_mm"])[::-1]))
    report["contacts"]=[dict(id=i,point=c["centroid_lps_mm"],area=c["area_mm2"],pair=[1,2])
                        for i,c in enumerate(candidates,1)]
    return anatomy,report


def recenter(folder,output,section,point,expected=None):
    study,_=cta.read_study(folder,expected)
    mask,gray,labels=cta.load_volume(folder,study)
    branch=next((b for b in study["branches"] if any(s["id"]==section for s in b["sections"])),None)
    if not branch or section in (branch["sections"][0]["id"],branch["sections"][-1]["id"]):
        raise ValueError("请选择支路内部截面。入口、出口和分叉点不能单独移动。")
    rows=branch["sections"]
    moved=next(s for s in rows if s["id"]==section)
    xyz=np.asarray(point,float)
    if (xyz.shape!=(3,) or not np.isfinite(xyz).all() or np.linalg.norm(xyz-moved["point"])>moved["half"]):
        raise ValueError("请在当前截面视野内移动中心。")
    idx=np.rint(mask.spatial.index(xyz)).astype(int)
    if (idx<0).any() or (idx>=mask.shape).any() or not mask.data[tuple(idx)]:
        raise ValueError("中心移到了分割范围外，请在管腔内选点。")
    if labels is not None and labels[tuple(idx)]!=moved["lumen"]:
        raise ValueError("不能跨腔移动中心点。")
    moved["point"]=xyz.tolist()
    path=cta.VesselPath([s["point"] for s in rows])
    for a,b in zip(rows[:-1],rows[1:]):
        if section not in (a["id"],b["id"]):
            continue
        points=np.linspace(a["point"],b["point"],129)
        coords=mask.spatial.index(points).T
        if not ndi.map_coordinates(mask.data,coords,order=0).all():
            raise ValueError("调整后的中心线穿过分割边界，请移回管腔。")
        if labels is not None and a["lumen"]==b["lumen"] and not np.all(ndi.map_coordinates(labels,coords,order=0)==a["lumen"]):
            raise ValueError("调整后的中心线跨越另一管腔。")
    images=np.fromfile(folder/"sections.bin",dtype="u1").reshape(-1,cta.PIXELS,cta.PIXELS)
    for s,frame,distance in zip(rows,cta.frames(path),path.arc_length):
        image,radii,clipped=cta.section_geometry(mask,gray,frame,s["half"])
        images[s["id"]]=image
        s.update(u=frame.u.tolist(),v=frame.v.tolist(),s=float(distance),radii=radii.tolist(),
                 clipped=clipped,area=cta.area(radii))
    branch["length"]=float(path.arc_length[-1])
    for contact in study["contacts"]:
        point=np.array(contact["point"])
        distance,key=min((float(np.linalg.norm(point-s["point"])),b["id"])
                         for b in study["branches"] for s in b["sections"])
        contact.update(distance=distance,branch=key)
    images.tofile(output/"sections.bin")
    study["sections_sha256"]=cta.digest(output/"sections.bin",512*cta.PIXELS**2)
    study["moved"]=sorted(set(study.get("moved",[]))|{section})
    shutil.copyfile(folder/"volume.bin",output/"volume.bin")
    cta.save_json(output/"study.json",study)
