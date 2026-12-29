"""Local-only CT/MR selection and streaming crops for the native macOS client.

The catalog contains geometry, modality and opaque selection keys. It never
copies patient fields, descriptions, DICOM UIDs or source paths into the UI.
"""
import hashlib
import os
from pathlib import Path

import numpy as np
from pydicom import dcmread
from pydicom.errors import InvalidDicomError

from ..core.image import ImageVolume, Spatial

TAGS = [
    "SeriesInstanceUID", "SOPInstanceUID", "FrameOfReferenceUID", "SeriesNumber",
    "Modality", "Rows", "Columns", "NumberOfFrames", "SamplesPerPixel",
    "PhotometricInterpretation", "BurnedInAnnotation", "RealWorldValueMappingSequence",
    "ModalityLUTSequence", "ImageOrientationPatient", "ImagePositionPatient",
    "PixelSpacing", "RescaleSlope", "RescaleIntercept", "BitsAllocated",
]


def groups(folder):
    base = Path(folder)
    if not base.is_dir():
        raise ValueError("请选择包含经典 CT 或 MR 的本机目录。")
    found, visited = {}, 0
    for directory, children, files in os.walk(base, followlinks=False):
        children[:] = sorted(c for c in children if not c.startswith('.'))
        for name in sorted(files):
            path = Path(directory, name)
            if name.startswith('.') or path.is_symlink() or not path.is_file():
                continue
            visited += 1
            if visited > 50000:
                raise ValueError("目录文件过多，请选择较小的检查目录。")
            try:
                ds = dcmread(path, stop_before_pixels=True, specific_tags=TAGS)
            except InvalidDicomError:
                continue
            uid = str(getattr(ds, "SeriesInstanceUID", ""))
            if uid and hasattr(ds, "Rows"):
                found.setdefault(uid, []).append((path, ds))
    if not found:
        raise ValueError("未找到经典 DICOM 图像。请检查目录、文件权限和格式。")
    if len(found) > 512:
        raise ValueError("目录超过 512 个序列，请选择单次检查目录。")
    return found


def key_for(uid, items):
    # Bind a selection to a set of actual files, not the position of a row.
    digest = hashlib.sha256(uid.encode())
    for path, ds in items:
        stat = path.stat()
        text = (getattr(ds, "SOPInstanceUID", ""), stat.st_size, stat.st_mtime_ns)
        digest.update(repr(text).encode())
    return digest.hexdigest()


def geometry(items):
    if len(items) < 2:
        raise ValueError("需至少两层图像")
    if len(items) > 16384:
        raise ValueError("单个序列层数超过 16384")
    ref = items[0][1]
    shape = (int(ref.Columns), int(ref.Rows), len(items))
    if not (0 < shape[0] <= 8192 and 0 < shape[1] <= 8192 and shape[0]*shape[1] <= 16777216):
        raise ValueError("单层尺寸不支持")
    orient = np.asarray(ref.ImageOrientationPatient, dtype=float)
    if orient.shape != (6,):
        raise ValueError("缺少方向信息")
    x, y = orient[:3], orient[3:]
    normal = np.cross(x, y)
    direction = np.column_stack([x, y, normal])
    row, col = map(float, ref.PixelSpacing)
    scope = str(getattr(ref, "FrameOfReferenceUID", ""))
    positions, identifiers = [], set()
    for path, ds in items:
        if (ds.Modality not in ("CT", "MR") or ds.Modality != ref.Modality
                or int(getattr(ds, "NumberOfFrames", 1)) != 1 or int(ds.SamplesPerPixel) != 1
                or ds.PhotometricInterpretation not in ("MONOCHROME1", "MONOCHROME2")
                or (ds.Columns, ds.Rows) != shape[:2] or int(ds.BitsAllocated) not in (8,16,32)
                or str(getattr(ds, "FrameOfReferenceUID", "")) != scope
                or not np.allclose(ds.ImageOrientationPatient, orient, atol=1e-6, rtol=0)
                or not np.allclose(ds.PixelSpacing, [row,col], atol=1e-6, rtol=0)):
            raise ValueError("需几何一致的经典单帧 CT 或 MR")
        if str(getattr(ds, "BurnedInAnnotation", "")).upper() == "YES":
            raise ValueError("图像含烧录标注，请先在受控环境去标识")
        if hasattr(ds, "ModalityLUTSequence") or hasattr(ds, "RealWorldValueMappingSequence"):
            raise ValueError("不支持非线性强度映射")
        tag = str(ds.SOPInstanceUID)
        if not tag or tag in identifiers:
            raise ValueError("切片标识缺失或重复")
        identifiers.add(tag)
        xyz = np.asarray(ds.ImagePositionPatient, dtype=float)
        positions.append((float(xyz@normal), xyz, path, ds))
    positions.sort(key=lambda record:record[0])
    distances = np.diff([p[0] for p in positions])
    step = float(np.median(distances))
    if step <= 0 or not np.allclose(distances, step, rtol=1e-4, atol=1e-4):
        raise ValueError("层间距不均匀或存在重复层")
    origin = positions[0][1]
    for distance, xyz, _, _ in positions:
        if not np.allclose(xyz, origin+(distance-positions[0][0])*normal, atol=1e-3, rtol=0):
            raise ValueError("不支持机架倾斜或不一致的层原点")
    spatial = Spatial(origin, [col, row, step], direction)
    return shape, spatial, [(p, ds) for _, _, p, ds in positions]


def catalog(folder):
    rows = []
    for uid, items in groups(folder).items():
        first = items[0][1]
        modality = getattr(first, "Modality", "")
        number = str(getattr(first, "SeriesNumber", ""))
        row = dict(key=key_for(uid, items), modality=modality if modality in ("CT","MR") else "—",
                   number=int(number) if number.isdecimal() and len(number)<=8 else None, count=len(items))
        try:
            shape, spatial, _ = geometry(items)
            row.update(shape=list(shape), spacing=spatial.spacing.tolist())
        except (AttributeError, IndexError, TypeError, OverflowError):
            row["issue"] = "几何字段缺失或不完整"
        except ValueError as e:
            row["issue"] = str(e) if str(e) and not str(e).isascii() else "几何字段不一致或超出范围"
        rows.append(row)
    rows.sort(key=lambda r:("issue" in r, r["number"] is None, r["number"] or 0, -r["count"], r["key"]))
    return dict(version=1, series=rows)


def select(folder, key):
    for uid, items in groups(folder).items():
        if key_for(uid,items) == key:
            return geometry(items)
    raise ValueError("目录中的序列已改变或文件已移动，请重新选择目录。")


def image(record):
    path, meta = record
    if path.stat().st_size>256*1024**2 or path.is_symlink():
        raise ValueError("请使用本机单帧 DICOM 文件，单层大小不能超过 256 MiB。")
    ds = dcmread(path)
    if any(getattr(ds,k,None)!=getattr(meta,k,None) for k in TAGS):
        raise ValueError("读取期间切片信息发生变化，请重新选择序列。")
    try:
        data = ds.pixel_array
    except Exception as error:
        raise ValueError("无法解码此序列。请使用本机可读取的经典未压缩 CT 或 MR。") from error
    if data.shape != (meta.Rows, meta.Columns):
        raise ValueError("切片尺寸与目录记录不一致。")
    return data.T


def rescaled(data, ds):
    return data.astype(np.float64)*float(getattr(ds,"RescaleSlope",1))+float(getattr(ds,"RescaleIntercept",0))


def crop_bounds(shape, box, limit):
    if box is None:
        box = [v for dim in shape for v in (0, dim)]
    if (not isinstance(box, list) or len(box)!=6 or any(type(n)!=int for n in box)
            or any(not 0<=lo<hi<=dim for lo,hi,dim in zip(box[::2],box[1::2],shape))):
        raise ValueError("裁剪范围超出序列，请核对三个方向的起止位置。")
    dims = tuple(hi-lo for lo,hi in zip(box[::2],box[1::2]))
    if np.prod(dims) > limit:
        raise ValueError(f"裁剪后仍超过 {limit:,} 个体素，请缩小范围再运行。")
    return box,dims


def read_crop(folder,key,box,*,dual=False):
    shape, spatial, records = select(folder,key)
    box,dims = crop_bounds(shape, box, 2_000_000 if dual else 128_000_000)
    x0,x1,y0,y1,z0,z1 = box
    # Decode a single slice at a time, and retain only the selected region.
    volume = np.empty(dims,np.float32)
    for k,record in enumerate(records[z0:z1]):
        volume[:,:,k] = rescaled(image(record)[x0:x1,y0:y1],record[1])
    local = Spatial(spatial.world([x0,y0,z0]), spatial.spacing, spatial.direction)
    return ImageVolume(volume,local)


def preview(folder,key,output):
    shape, spatial, records = select(folder,key)
    size = tuple(min(n,cap) for n,cap in zip(shape,(256,256,96)))
    indices = [np.minimum(n-1, np.floor((np.arange(m)+.5)*n/m).astype(int)) for n,m in zip(shape,size)]
    data = np.empty(size[::-1],np.float32)
    x,y,z = indices
    for k,index in enumerate(z):
        record=records[index]
        data[k]=rescaled(image(record)[np.ix_(x,y)].T, record[1])
    if not np.isfinite(data).all():
        raise ValueError("预览包含无效强度，请核对图像。")
    lo,hi=np.percentile(data,[.25,99.75])
    if hi<=lo:
        lo,hi=data.min(),data.max()
    np.clip((data-lo)*(255./max(float(hi-lo),1e-10)),0,255).astype("u1").tofile(output/"preview.bin")
    return dict(version=1,key=key,shape=list(size),full=list(shape),spacing=spatial.spacing.tolist())
