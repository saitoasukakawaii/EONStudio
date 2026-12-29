"""Bounded reference Tet4 grid for reviewed section sweeps, in LPS millimetres.

The stepped boundary is explicit. Tags are geometric proposals, not solver BCs.
No extension or straightening of the measured paths is performed.
"""
from itertools import permutations, product
import numpy as np
from scipy.ndimage import label

from .cta import RAYS, save_json, digest


def radial(section, delta):
    """Ray/polygon intersection in the local section basis, with wrapped edges."""
    a=delta @ np.asarray(section["u"])
    b=delta @ np.asarray(section["v"])
    angle=np.mod(np.arctan2(b,a),2*np.pi)*RAYS/(2*np.pi)
    left=np.floor(angle).astype(int)
    f=(angle-left)*2*np.pi/RAYS
    radius=np.asarray(section["radii"])
    r0,r1=radius[left%RAYS],radius[(left+1)%RAYS]
    return r0*r1*np.sin(2*np.pi/RAYS)/(r1*np.sin(2*np.pi/RAYS-f)+r0*np.sin(f))


def occupancy(branches, step):
    secs=[s for b in branches for s in b["sections"]]
    x=np.array([s["point"] for s in secs])
    extent=max(max(s["radii"]) for s in secs)
    origin=x.min(axis=0)-extent-step
    size=np.ceil((x.max(axis=0)-origin+extent+step)/step).astype(np.int64)
    if max(size)>3000 or np.prod(size)>5_000_000:
        raise ValueError("参考网格范围过大，请增大网格间距或缩小区域。")
    active=np.zeros(size,dtype=bool)
    visits=0
    for branch in branches:
        sections=branch["sections"]
        for j,(a,b) in enumerate(zip(sections,sections[1:])):
            p,q=map(np.array,(a["point"],b["point"]))
            d=q-p
            length=np.linalg.norm(d)
            if not np.isfinite(length) or length<=1e-5:
                raise ValueError("相邻截面重合，请检查中心线。")
            axis=d/length
            margin=max(max(a["radii"]),max(b["radii"]))+step
            lo=np.maximum(0,np.floor((np.minimum(p,q)-margin-origin)/step).astype(int))
            hi=np.minimum(size,np.ceil((np.maximum(p,q)+margin-origin)/step).astype(int))
            cells=int(np.prod(hi-lo))
            visits+=cells
            if cells>1_000_000 or visits>30_000_000:
                raise ValueError("截面扫掠计算量过大，请增大网格间距。")
            idx=np.indices(hi-lo).reshape(3,-1).T+lo
            delta=origin+(idx+.5)*step-p
            t=delta @ axis
            keep=(t>=(-step*.65 if j else 0)) & (t<=length+(step*.65 if j<len(sections)-2 else 0))
            raw=np.clip(t[keep]/length,0,1)
            perp=delta[keep]-np.outer(raw,d)
            radius=(1-raw)*radial(a,perp)+raw*radial(b,perp)
            inside=np.linalg.norm(perp,axis=1)<=radius
            active[tuple(idx[keep][inside].T)]=True
    if not 2<=active.sum()<=160_000:
        raise ValueError("参考网格须包含 2 – 16 万个体素单元，请调整网格间距。")
    if label(active)[1]!=1:
        raise ValueError("重建管腔存在断开区域，请减小网格间距并复核中心线和半径。")
    return active,origin


def regularize(active):
    """Resolve ambiguous 2x2 diagonals locally. Leave the source label volume untouched."""
    import scipy.ndimage as ndi
    original=active.copy()
    limit=max(1,int(np.sum(active)*.005))
    for _ in range(8):
        changed=False
        for axis in range(3):
            view=np.moveaxis(active,axis,0)
            a,b,c,d=view[:,:-1,:-1],view[:,1:,:-1],view[:,:-1,1:],view[:,1:,1:]
            bad=np.argwhere((a==d)&(b==c)&(a!=b))
            if len(bad)>limit:
                raise ValueError("参考网格的对角接触过多，请复核几何并调整间距。")
            if len(bad):
                support=ndi.gaussian_filter(view.astype("f"),sigma=.8)
                for i,j,k in bad:
                    block=view[i,j:j+2,k:k+2]
                    if block[0,0]!=block[1,1] or block[0,1]!=block[1,0] or block[0,0]==block[0,1]:
                        continue
                    # The most strongly supported empty voxel completes the local face pair.
                    weights=np.where(block,-1,support[i,j:j+2,k:k+2])
                    block.flat[weights.argmax()]=True
                    changed=True
        if not changed:
            break
    count=int(np.count_nonzero(active!=original))
    if count>limit or label(active)[1]!=1:
        raise ValueError("接触修正超出参考网格体积预算。请检查分支并调整间距。")
    return count


def tetrahedra(active,origin,step):
    corners=np.array(list(product((0,1),repeat=3)))
    offsets=np.array([4,2,1])
    # Shared monotone cube diagonal gives identical triangulations on all common faces.
    simplex=[]
    for i,j,k in permutations(range(3)):
        ids=np.array([0,offsets[i],offsets[i]+offsets[j],7])
        if np.linalg.det(corners[ids[1:]])<0:
            ids[[1,2]]=ids[[2,1]]
        simplex.append(ids)
    idx=np.argwhere(active)
    dim=np.array(active.shape)+1
    corners_1d=np.ravel_multi_index((idx[:,None,:]+corners[None,:,:]).transpose(2,0,1),dim)
    unique,inverse=np.unique(corners_1d,return_inverse=True)
    points=origin+np.asarray(np.unravel_index(unique,dim)).T*step
    cells=inverse.reshape(-1,8)[:,simplex].reshape(-1,4)
    return points,cells


def tags_for_ports(points,faces,ports,branches,step):
    tri=points[faces]
    centers=tri.mean(axis=1)
    normals=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0])
    normals/=np.linalg.norm(normals,axis=1)[:,None]
    tags=np.full(len(faces),3,dtype="i4")
    for port in ports:
        if port.get("closed"):
            continue
        node=port["node"]
        branch,= [b for b in branches if node in (b["start"],b["end"])]
        items=branch["sections"]
        a,b=items[:2] if node==branch["start"] else items[::-1][:2]
        p=np.array(a["point"])
        axis=p-b["point"]
        axis/=np.linalg.norm(axis)
        axial=(centers-p) @ axis
        delta=centers-p-np.outer(axial,axis)
        # End caps follow the terminal tangent. Never label a nearby unrelated wall.
        selected=((np.abs(axial)<=step*.83)&(normals @ axis>.08)&
                  (np.linalg.norm(delta,axis=1)<=radial(a,delta)+step*.5))
        if selected.sum()<2 or (tags[selected]!=3).any():
            raise ValueError(f"无法区分端面 N{node}，请减小间距或核对支路开口。")
        tags[selected]=port["tag"]
        port["triangles"]=int(selected.sum())
    return tags


def generate(folder,study,tree,step,source):
    from eonmesh.quality import analyze
    branches=study["branches"]
    active,origin=occupancy(branches,step)
    repaired=regularize(active)
    points,cells=tetrahedra(active,origin,step)
    regions=np.full(len(cells),10,dtype="i4")
    audit=analyze(points,cells,regions,min_mean_ratio=.01)
    faces=audit.faces
    tags=tags_for_ports(points,faces,tree["ports"],branches,step)
    # Reject edge-only and vertex-only pinches on the exterior.
    edges=np.sort(faces[:,[[0,1],[1,2],[2,0]]].reshape(-1,2),axis=1)
    unique,counts=np.unique(edges,axis=0,return_counts=True)
    if (counts!=2).any() or len(np.unique(faces))-len(unique)+len(faces)!=2-2*study["cycles"]:
        raise ValueError("网格外表面有接触或额外孔洞，请减小间距并核对分支连接。")
    if study["dual"]:
        from .cta import load_volume
        from scipy.ndimage import distance_transform_edt
        mask,_,labels=load_volume(source,study)
        nearest=distance_transform_edt(labels==0,sampling=mask.spatial.spacing,return_distances=False,return_indices=True)
        coords=np.clip(np.rint(mask.spatial.index(points)).astype(int),0,np.array(mask.shape)-1)
        classes=labels[tuple(nearest[(slice(None),*coords.T)])]
        if len(classes)!=len(points) or set(np.unique(classes))!={1,2}:
            raise ValueError("网格无法保留两个管腔的节点标签，请检查半径和网格间距。")
        classes.astype("u1").tofile(folder/"lumen-labels.bin")
        tree.update(mesh_labels_sha256=digest(folder/"lumen-labels.bin",2_000_000))
    target=folder/"lumen.npz"
    np.savez_compressed(target,format=1,points=points,cells=cells,regions=regions,exterior_faces=faces,exterior_tags=tags)
    save_json(folder/"eonmesh.json",dict(version=1,units="mm",geometry=dict(type="tet_mesh",path="lumen.npz"),
                                         quality=dict(min_mean_ratio=.01)))
    tree.update(vertices=len(points),tetrahedra=len(cells),regularized_voxels=repaired,mesh_sha256=digest(target,192*1024**2),
                mesh_method="section_sweep_cartesian_tet4",mesh_step_mm=step,
                volume_mm3=float(audit.volumes.sum()),minimum_mean_ratio=float(audit.mean_ratio.min()))
    with (folder/"lumen.obj").open("w",encoding="ascii") as obj:
        obj.write("# EONStudio research reference grid, physical LPS millimetres\n")
        np.savetxt(obj,points,fmt="v %.10g %.10g %.10g")
        np.savetxt(obj,faces+1,fmt="f %d %d %d")
