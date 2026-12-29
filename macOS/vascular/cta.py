"""Mac Studio bridge for the pinned EONMedImage primitives, in physical LPS/mm.

All proposed branches, labels and contours require review. This is a research
geometry tool. No flow direction, wall properties or clinical labels are inferred.
"""
from collections import deque
from pathlib import Path
import hashlib
import json
import math

import numpy as np
from scipy import ndimage as ndi
from skimage.morphology import skeletonize

from ..core.image import ImageVolume, Spatial
from .contours import frames
from .paths import VesselPath
from .skeleton import native, _links

PIXELS = 97
RAYS = 24
ANGLES = np.arange(RAYS)*2*math.pi/RAYS
UNIT = np.stack((np.cos(ANGLES), np.sin(ANGLES)), axis=1)
LIMIT = 8_000_000


def phantom():
    """Synthetic Y with a known parent and unequal daughter branches."""
    xyz = np.moveaxis(np.indices((97, 65, 91), dtype=float), 0, -1) * [.5, .5, .6]
    def tube(a, b, r):
        d = np.subtract(b, a)
        t = np.clip((xyz-a) @ d / (d @ d), 0., 1.)
        return np.linalg.norm(xyz-a-t[..., None]*d, axis=-1) <= r
    junction = [24, 16, 24]
    mask = tube([24, 16, -4], junction, 4.2)
    mask |= tube(junction, [7, 14, 58], 3.1) | tube(junction, [41, 18, 58], 2.6)
    data = np.where(mask, 360., 34.) + np.random.default_rng(135).normal(0, 8, mask.shape)
    return ImageVolume(data.astype(np.float32), Spatial(spacing=[.5, .5, .6]))


def digest(path, limit):
    if path.is_symlink() or not path.is_file() or not 0 < path.stat().st_size <= limit:
        raise ValueError("文件缺失、过大或不是常规文件 · " + path.name)
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def save_json(path, obj):
    path.write_text(json.dumps(obj, allow_nan=False, ensure_ascii=False, separators=(",", ":")), encoding="utf8")


def validate_number(value, low, high, label):
    if type(value) not in (int, float) or not math.isfinite(value) or not low <= value <= high:
        raise ValueError(f"{label}应在 {low} – {high} 之间")
    return float(value)


def prepare(mask, closing):
    if mask.kind!="mask" or mask.data.ndim!=3 or mask.data.size>LIMIT:
        raise ValueError("请将目标裁剪到 800 万体素以内，仅保留待建模的血管区域。")
    if np.min(mask.spatial.spacing)<.01 or np.max(mask.spatial.spacing)>20:
        raise ValueError("体素间距超出支持范围，请核对毫米单位。")
    seg = mask.data.astype(bool)
    if not seg.any() or seg.all():
        raise ValueError("请先分割管腔，并保留周围背景。")
    added = 0
    if closing:
        ext = np.floor(closing / mask.spatial.spacing).astype(int)
        if ext.max()>8:
            raise ValueError("闭合范围不能超过 8 个体素，请减小闭合半径。")
        grid = np.moveaxis(np.indices(tuple(ext*2+1)), 0, -1)
        kernel = np.linalg.norm((grid-ext)*mask.spatial.spacing, axis=-1)<=closing
        if kernel.sum()*seg.size > 600_000_000:
            raise ValueError("闭合范围过大，请先裁剪目标或减小闭合半径。")
        filled = ndi.binary_closing(seg, structure=kernel)
        added = int((filled & ~seg).sum())
        seg |= filled
    labels, count = ndi.label(seg)
    sizes = np.bincount(labels.ravel())[1:]
    largest = int(np.argmax(sizes)+1)
    keep = labels==largest
    return keep, dict(components=int(count), excluded=int(seg.sum()-keep.sum()), added=added)


def skeleton_graph(seg, spatial, spur, loops):
    thin = skeletonize(np.array(seg, dtype=bool, order="C", copy=True), method="lee") != 0
    index = np.argwhere(thin)
    if not 2<=len(index)<=100000:
        raise ValueError("骨架不足或过长，请裁剪目标并检查种子与阈值。")
    adj = {i:set() for i in range(len(index))}
    for i,j in (native.skeleton_edges(thin) if native is not None else _links(index)):
        adj[int(i)].add(int(j))
        adj[int(j)].add(int(i))
    xyz = spatial.world(index)
    # Remove only short, terminal spurs. A cycle is never broken automatically.
    removed=[]
    for a in sorted(adj):
        if a not in adj or len(adj[a])!=1:
            continue
        branch=[a]
        j=next(iter(adj[a]))
        while len(adj[j])==2:
            prev=branch[-1]
            branch.append(j)
            j=next(iter(adj[j]-{prev}))
        length = float(np.linalg.norm(np.diff(xyz[branch+[j]],axis=0),axis=1).sum())
        if len(adj[j])>2 and length<spur:
            removed.append(dict(point=xyz[a].tolist(),length=length))
            adj[j].remove(branch[-1])
            for node in branch:
                del adj[node]
    # Adjacent high-degree voxels form a single junction, never an extra hydraulic port.
    special={i for i,v in adj.items() if len(v)!=2}
    clusters=[]
    while special:
        i=special.pop()
        part={i}
        stack=[i]
        while stack and len(adj[i])>2:
            for other in adj[stack.pop()] & special:
                if len(adj[other])>2:
                    special.remove(other)
                    part.add(other)
                    stack.append(other)
        clusters.append(sorted(part))
    if len(clusters)>256 or sum(len(adj[c[0]])==1 for c in clusters)<2:
        raise ValueError("需要至少两个端点及可分辨的分叉。请调整阈值、去短枝或使用更小的区域。")
    # Stable IDs follow image indices, independent of oblique image orientation.
    clusters.sort(key=lambda c:(len(adj[c[0]])!=1,*index[c[0]][::-1].tolist()))
    key={i:k for k,group in enumerate(clusters,1) for i in group}
    positions={k:xyz[group].mean(axis=0) for k,group in enumerate(clusters,1)}
    paths=[]
    seen=set()
    for first in sorted(key,key=lambda i:(key[i],i)):
        for neighbor in sorted(adj[first]):
            if key.get(neighbor)==key[first] or (first,neighbor) in seen:
                continue
            prev=first
            node=neighbor
            chain=[positions[key[first]]]
            while node not in key:
                chain.append(xyz[node])
                nxt=adj[node]-{prev}
                if len(nxt)!=1 or len(chain)>len(index):
                    raise ValueError("无法跟踪骨架，请复核连通性。")
                prev,node=node,next(iter(nxt))
            seen.add((node,prev))
            if key[node]==key[first]:
                raise ValueError("检出回到同一分叉的局部环，请缩小闭合范围并人工复核。")
            chain.append(positions[key[node]])
            paths.append((key[first],key[node],np.array(chain)))
    degrees={k:0 for k in positions}
    reach={1}
    for a,b,_ in paths:
        degrees[a]+=1
        degrees[b]+=1
    for _ in positions:
        for a,b,_ in paths:
            if a in reach or b in reach:
                reach.update((a,b))
    if len(reach)!=len(positions) or max(degrees.values())>4 or len(paths)>127:
        raise ValueError("存在断开的中心线、超过四端的分叉或过多支路，请缩小选区。")
    cycles=len(paths)-len(positions)+1
    if cycles and not loops:
        raise ValueError(f"发现 {cycles} 个环路。请复核分割，确认需要保留环路后再提取。")
    if sum(v==1 for v in degrees.values())>64:
        raise ValueError("端口超过 64 个，请剔除短枝或缩小范围。")
    nodes=[dict(id=k,degree=degrees[k],point=p.tolist()) for k,p in positions.items()]
    return nodes,paths,removed,cycles


def samples(chain, interval):
    points=chain.copy()
    if len(points)>3:
        smooth=ndi.gaussian_filter1d(points,1.2,axis=0,mode="nearest")
        points[1:-1]=smooth[1:-1]
    distance=np.r_[0.,np.cumsum(np.linalg.norm(np.diff(points,axis=0),axis=1))]
    n=max(1,math.ceil(distance[-1]/interval))
    if n>511 or distance[-1]<.01:
        raise ValueError("请增大截面间距，或修正过短的管段。")
    arc=np.linspace(0,distance[-1],n+1)
    path=VesselPath(np.array([np.interp(arc,distance,a) for a in points.T]).T)
    return arc,frames(path)


def section_geometry(mask,gray,frame,half):
    size=PIXELS//2
    u,v=np.meshgrid(*[np.linspace(-half,half,PIXELS)]*2)
    coords=mask.spatial.index(frame.world(np.stack((u,v),axis=2))).transpose(2,0,1)
    preview=ndi.map_coordinates(gray,coords,order=1,cval=0,mode="constant")
    rays=UNIT[:,None,:]*np.linspace(0,half,2*size+1)[None,:,None]
    coords=mask.spatial.index(frame.world(rays)).transpose(2,0,1)
    intensity=ndi.map_coordinates(mask.data,coords,order=1,output=float,cval=0,mode="grid-constant")
    if np.any(intensity[:,0]<.45):
        raise ValueError("中心线有点落在管腔外，请减小截面间距或检查分割。")
    crossing=intensity<.5
    clipped=~crossing.any(axis=1)
    at=np.maximum(1,crossing.argmax(axis=1))
    left=intensity[np.arange(RAYS),at-1]
    right=intensity[np.arange(RAYS),at]
    offset=np.clip((left-.5)/np.maximum(left-right,1e-8),0,1)
    radii=(at-1+offset)*(half/(2*size))
    radii[clipped]=half
    if (radii<=0).any():
        raise ValueError("截面存在零半径，请复核灰度阈值和中心线。")
    return preview,radii,int(clipped.sum())


def area(radii):
    return float(.5*math.sin(2*math.pi/RAYS)*np.dot(radii,np.roll(radii,-1)))


def analyze(mask, gray, folder, *, interval, spur, closing, loops=False, anatomy=None):
    interval=validate_number(interval,.1,30,"截面间距 (mm)")
    spur=validate_number(spur,0,50,"短枝阈值 (mm)")
    closing=validate_number(closing,0,5,"闭合半径 (mm)")
    if gray.shape!=mask.shape:
        raise ValueError("分割和灰度图的尺寸不匹配。")
    if anatomy:
        labels,_=anatomy
        if (closing!=0 or mask.data.size>2_000_000 or labels.shape!=mask.shape
                or not labels.spatial.same(mask.spatial) or not np.all((labels.data>0)==(mask.data>0))
                or set(np.unique(labels.data))!={0,1,2}):
            raise ValueError("双腔分析需要与分割一致的标签和原始空间，且不可闭合管腔。")
        loops=True
    seg,stats=prepare(mask,closing)
    nodes,paths,removed,cycles=skeleton_graph(seg,mask.spatial,spur,loops)
    distances=ndi.distance_transform_edt(seg,sampling=mask.spatial.spacing)
    prepared=mask.with_data(seg.astype(np.uint8),"mask")
    branches=[]
    images=[]
    contacts=[]
    for key,(start,end,chain) in enumerate(paths,1):
        arc,planes=samples(chain,interval)
        if len(planes)+len(images)>512:
            raise ValueError("超过 512 个截面，请增大截面间距或缩小范围。")
        sections=[]
        for s,plane in zip(arc,planes):
            xyz=tuple(np.rint(mask.spatial.index(plane.origin)).astype(int))
            half=float(max(4*min(mask.spatial.spacing),distances[xyz]*1.75))
            preview,radii,clipped=section_geometry(prepared,gray,plane,half)
            lumen=int(anatomy[0].data[xyz]) if anatomy else 0
            sections.append(dict(id=len(images),point=plane.origin.tolist(),u=plane.u.tolist(),v=plane.v.tolist(),
                                 s=float(s),half=half,radii=radii.tolist(),area=area(radii),clipped=clipped,lumen=lumen))
            images.append(preview)
        branches.append(dict(id=key,start=start,end=end,length=float(arc[-1]),sections=sections))
    if anatomy:
        for candidate in anatomy[1]["contacts"]:
            p=np.array(candidate["point"])
            ranking=sorted((float(np.linalg.norm(p-s["point"])),b["id"],s["id"]) for b in branches for s in b["sections"])
            distance,branch,_=ranking[0]
            contacts.append(dict(candidate,branch=branch,distance=distance))
    np.array(images,dtype="u1").tofile(folder/"sections.bin")
    with (folder/"volume.bin").open("wb") as stream:
        np.asarray(gray,dtype="u1").tofile(stream)
        np.asarray(anatomy[0].data if anatomy else seg,dtype="u1").tofile(stream)
    doc=dict(shape=list(mask.shape),volume_sha256=digest(folder/"volume.bin",LIMIT*2),dual=bool(anatomy),
             format="eonstudio-sections",version=1,nodes=nodes,branches=branches,stats=stats,pixels=PIXELS,
             removed=removed,cycles=cycles,loops=bool(loops),contacts=contacts,units="mm",spatial=mask.spatial.to_dict(),
             interval=interval,spur=spur,closing=closing,requires_review=True,
             sections_sha256=digest(folder/"sections.bin",512*PIXELS**2))
    save_json(folder/"study.json",doc)
    print(f"已生成 {len(paths)} 条支路、{len(images)} 个截面 · 需人工核对入口、几何和连接",flush=True)


def read_study(folder, expected=None):
    sha=digest(folder/"study.json",4_000_000)
    if expected and expected!=sha:
        raise ValueError("截面记录已变更，请重新载入。")
    study=json.loads((folder/"study.json").read_bytes())
    if (study.get("format")!="eonstudio-sections" or study.get("version")!=1 or study.get("units")!="mm"
            or study.get("pixels")!=PIXELS or digest(folder/"sections.bin",512*PIXELS**2)!=study.get("sections_sha256")):
        raise ValueError("截面文件格式或校验值不匹配，请重新提取。")
    sections=[s for b in study["branches"] for s in b["sections"]]
    if (not 2<=len(sections)<=512 or len(sections)*PIXELS**2!=(folder/"sections.bin").stat().st_size
            or [s["id"] for s in sections]!=list(range(len(sections)))):
        raise ValueError("截面和灰度数据不匹配。")
    for s in sections:
        values=np.asarray(s["radii"],float)
        half=validate_number(s["half"],.001,500,"截面范围")
        xyz=np.asarray([s["point"],s["u"],s["v"]],float)
        if (xyz.shape!=(3,3) or not np.isfinite(xyz).all() or np.max(abs(xyz))>1e6
                or not np.allclose(xyz[1:]@xyz[1:].T,np.eye(2),atol=1e-6)
                or values.shape!=(RAYS,) or not np.all((values>0)&(values<=half*(1+1e-8)))):
            raise ValueError("截面坐标、方向或半径不正确。")
    return study,sha


def load_volume(folder,study):
    xyz=study["shape"]
    if (len(xyz)!=3 or any(type(n)!=int or not 1<=n<=LIMIT for n in xyz) or math.prod(xyz)>LIMIT
            or digest(folder/"volume.bin",LIMIT*2)!=study["volume_sha256"]):
        raise ValueError("请保留同一次提取的原始灰度和分割文件。")
    raw=np.fromfile(folder/"volume.bin",dtype="u1").reshape(2,*xyz)
    mask=ImageVolume(raw[1]>0,Spatial.from_dict(study["spatial"]),"mask")
    return mask,raw[0],raw[1] if study["dual"] else None


def directed_tree(study,inlet,blind):
    """Orient paths outwards from the explicitly selected terminal, preserving loops."""
    degrees={n["id"]:n["degree"] for n in study["nodes"]}
    if (not 2<=len(degrees)<=256 or sorted(degrees)!=list(range(1,len(degrees)+1))
            or type(inlet)!=int or degrees.get(inlet)!=1):
        raise ValueError("请选择一个有效的端口作为入口。")
    ends=sorted(n for n,d in degrees.items() if d==1)
    if any(type(n)!=int or n not in ends or n==inlet for n in blind) or len(set(blind))>=len(ends)-1:
        raise ValueError("盲端必须是非入口端口，且至少保留一个开放出口。")
    adj={i:[] for i in degrees}
    for branch in study["branches"]:
        a,b=branch["start"],branch["end"]
        if a==b or a not in adj or b not in adj or len(branch["sections"])<2:
            raise ValueError("中心线端点或截面数不正确。")
        adj[a].append(b)
        adj[b].append(a)
    if any(len(adj[n])!=d or not 1<=d<=4 for n,d in degrees.items()):
        raise ValueError("支路和节点记录不匹配。")
    # Shortest-path rank ensures each non-root vertex has at least one incoming edge.
    queue=deque([inlet])
    rank={inlet:0}
    while queue:
        for other in adj[queue.popleft()]:
            if other not in rank:
                rank[other]=len(rank)
                queue.append(other)
    if len(rank)!=len(degrees):
        raise ValueError("血管树存在断开的支路。")
    if study["cycles"]:
        # A potential on the undirected network gives each interior vertex
        # upstream and downstream neighbours, including returning collaterals.
        matrix=np.zeros((len(rank),len(rank)))
        rhs=np.zeros(len(rank))
        rhs[inlet-1]=1
        for n,neighbors in adj.items():
            matrix[n-1,n-1]=1
            if n not in ends:
                for k in neighbors:
                    matrix[n-1,k-1]-=1/len(neighbors)
        potential=np.linalg.solve(matrix,rhs)
        rank={n:-potential[n-1] for n in rank}
    outgoing=set()
    paths=[]
    for b in study["branches"]:
        a,z=b["start"],b["end"]
        reverse=rank[a]>rank[z]
        if reverse:
            a,z=z,a
        outgoing.add(a)
        paths.append((a,z,b["sections"][::-1] if reverse else b["sections"]))
    incoming={b for _,b,_ in paths}
    if any((n not in outgoing or n not in incoming) and d>1 for n,d in degrees.items()):
        raise ValueError("当前入口会形成没有流出的内部节点，请更换入口或复核环路。")
    ports=[dict(node=inlet,tag=1,closed=False)]
    tag=2
    for n in ends:
        if n!=inlet:
            ports.append(dict(node=n,tag=3 if n in blind else tag,closed=n in blind))
            if n not in blind:
                tag=100 if tag==2 else tag+1
    segments=[]
    node=len(degrees)
    for i,(start,end,sections) in enumerate(paths,1):
        a=start
        for j,(left,right) in enumerate(zip(sections,sections[1:]),1):
            length=abs(right["s"]-left["s"])
            validate_number(length,.001,1000,"管段长度 (mm)")
            if j==len(sections)-1:
                b=end
            else:
                node+=1
                b=node
            def radius(s):
                return .001*math.sqrt(area(s["radii"])/math.pi)
            prefix="CTA"
            if study["dual"]:
                prefix=("TL" if left["lumen"]==1 else "FL") if left["lumen"]==right["lumen"] else "T"
            segments.append(dict(label=f"{prefix}_B{i}_S{j}",sn=a,tn=b,L=.001*length,Rp=radius(left),Rd=radius(right),
                                 branch=i,from_section=left["id"],to_section=right["id"]))
            a=b
    return dict(format="eonstudio-cta",version=1,solver_units="m",geometry_units="mm",
                ports=ports,segments=segments,inlet=inlet,cycles=study["cycles"],
                nodes=study["nodes"],review_required=True)


def export(folder,output,*,inlet,edits,step,require_mesh,approved=(),blind=(),expected=None):
    study,sha=read_study(folder,expected)
    step=validate_number(step,0,5,"参考网格间距 (mm)")
    if 0<step<.05:
        raise ValueError("网格间距为 0（自动）或 0.05 – 5 mm。")
    sections={str(s["id"]):s for b in study["branches"] for s in b["sections"]}
    if len(sections)-len(study["branches"])>256:
        raise ValueError("1D 工程最多 256 段，请增大截面间距并重新提取。")
    if not isinstance(edits,dict) or not set(edits)<=sections.keys():
        raise ValueError("修订的截面编号不在本次提取中。")
    for key,values in edits.items():
        s=sections[key]
        r=np.asarray(values,dtype=float)
        if r.shape!=(RAYS,) or not np.all((r>0)&(r<=s["half"]*(1+1e-8))):
            raise ValueError(f"截面 {key} 的半径必须大于 0 且不超过视野。")
        original=np.asarray(s["radii"],float)
        if (r<.5*original-1e-9).any() or (r>1.5*original+1e-9).any():
            raise ValueError(f"截面 {int(key)+1} 修订超出原始半径的 50% – 150%。")
        s.update(radii=r.tolist(),area=area(r))
    if set(approved)!={c["id"] for c in study["contacts"]}:
        raise ValueError("双腔的所有接触候选均需逐个复核。未确认前不会连通两腔。")
    tree=directed_tree(study,inlet,blind)
    tree.update(study_sha256=sha,edits=edits,approved=list(approved),blind=list(blind),
                clipped_sections=[s["id"] for s in sections.values() if s["clipped"]])
    if require_mesh:
        from .cta_mesh import generate
        tree["automatic_step"]=step==0
        if not step:
            # Reference resolution only. Aim for four or more cells across
            # the smallest equivalent diameter, subject to grid rounding.
            radius=min(math.sqrt(area(s["radii"])/math.pi) for s in sections.values())
            goal=min(1.4*max(study["spatial"]["spacing"]),.5*radius)
            step=min(5.,max(.05,round(goal,1)))
        generate(output,study,tree,step,folder)
    save_json(output/"tree1d.json",tree)
    print(f"已生成 {len(tree['segments'])} 段和 {len(tree['ports'])} 个端口。入口、边界和材料需要复核。",flush=True)
