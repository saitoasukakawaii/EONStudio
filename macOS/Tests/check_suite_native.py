"""On-disk worker contracts. All imaging data here are deterministic synthetic phantoms."""
import json, os, math, csv, struct, sys, subprocess, tempfile
from pathlib import Path
runtime,root=[Path(s).resolve() for s in sys.argv[1:3]]
root.mkdir(exist_ok=True,parents=True)
python=runtime/"engine/python/bin/python3"
def job(module,refuse=None,source="",text=None,**params):
    case=Path(tempfile.mkdtemp(prefix=module+" 输入 ",dir=root))
    if text is None and str(source).endswith(".json"):text=Path(source).read_text()
    request={"module":module,"source":str(source),"text":text or "","low":180,"high":900,"sigma":.22,"seed":"",**params}
    (case/"request.json").write_text(json.dumps(request))
    p=subprocess.run([python,"-I","-B","-X","utf8",runtime/"SuiteWorker.py"],cwd=case,capture_output=True,text=True,timeout=180)
    if refuse:
        assert p.returncode and refuse in p.stderr and not (case/"result.eonview").exists(),p.stderr
        return
    if p.returncode:raise RuntimeError(p.stderr[-600:])
    index=json.loads((case/"result.eonview").read_bytes())
    assert index["module"]==module and index["version"]==1
    return case,index

im,data=job("image")
assert data["shape"]==[96,96,81] and data["handoff"]
assert (im/"gray.bin").stat().st_size==(im/"mask.bin").stat().st_size==96*96*81
profile=list(csv.DictReader((im/"profile.csv").open()))
assert float(profile[40]["area_mm2"])<float(profile[0]["area_mm2"])*.55
print("PASS synthetic Gaussian threshold, mask, profile, handoff",im,flush=True)

subprocess.run([python,"-I","-B","-c",r'''
from pathlib import Path
import sys
sys.path.insert(0,sys.argv[1])
import numpy as np
from eonmedimage.io.volume import read_volume,write_volume
from pydicom import Dataset,FileDataset,FileMetaDataset
from pydicom.uid import ExplicitVRLittleEndian,CTImageStorage,generate_uid
volume=read_volume("phantom.npz")
for ext in ("nii.gz","nrrd","mha","nii"):write_volume(volume,"合成."+ext)
folder=Path("CT 序列")
folder.mkdir()
series=generate_uid()
for i in [2,0,3,1]:
    name=folder/(str(4-i)+".dcm")
    meta=FileMetaDataset()
    meta.MediaStorageSOPInstanceUID=generate_uid()
    meta.MediaStorageSOPClassUID=CTImageStorage
    meta.TransferSyntaxUID=ExplicitVRLittleEndian
    ds=FileDataset(str(name),{},file_meta=meta,preamble=b"\0"*128)
    ds.Modality="CT"
    ds.SOPInstanceUID=meta.MediaStorageSOPInstanceUID
    ds.SOPClassUID=CTImageStorage
    ds.SeriesInstanceUID=series
    ds.SamplesPerPixel=1
    ds.PhotometricInterpretation="MONOCHROME2"
    ds.Rows=32;ds.Columns=24
    ds.PixelSpacing=[.4,.3]
    ds.ImagePositionPatient=[1,2,3+2*i];ds.ImageOrientationPatient=[1,0,0,0,1,0]
    ds.BitsAllocated=16;ds.BitsStored=16;ds.HighBit=15;ds.PixelRepresentation=1
    grid=np.zeros((32,24),dtype="<i2");grid[3:12,5:15]=300;grid[20:24,1:3]=300
    ds.PixelData=grid.tobytes()
    ds.save_as(name,enforce_file_format=True)
''',str(runtime/"modules/lib")],check=True,cwd=im)
for file in ['phantom.npz','合成.nii','合成.nii.gz','合成.mha','合成.nrrd']:
    case,info=job("image",source=im/file,seed="6.72,6.72,0")
    assert data["shape"]==info["shape"] and all(abs(a-b)<1e-6 for a,b in zip(data["spacing"],info["spacing"]))
    assert abs(sum((im/"mask.bin").read_bytes())-sum((case/"mask.bin").read_bytes()))<4
    print("PASS",file,"LPS seeded connected component",flush=True)
case,info=job("image",source=im/"CT 序列",seed="4,4,5",sigma=0)
assert info["shape"]==[24,32,4] and info["spatial"]["origin"]==[1,2,3]
assert sum((case/"mask.bin").read_bytes())==4*9*10
print("PASS DICOM positions, transposition, LPS, isolated 6-connected mask",flush=True)
job("image",source=im/"phantom.npz",seed="0,0,-1",refuse="种子")
job("image",source=im/"phantom.npz",high=0,refuse="阈值")
for source in (runtime/"modules/tube-cfd.json",runtime/"modules/tube-fsi.json",im/"tube.json"):
    case,view=job("mesh",source=source)
    assert view["cut"] and view["handoff"]
    field=[x for x, in struct.iter_unpack("<d",(case/"field0.bin").read_bytes())]
    assert 0<min(field)<=max(field)<=1.001
    again,readback=job("mesh",source=case/"mesh/fluid.msh")
    assert view["count"]==readback["count"]
    if "fsi" in source.name:
        _,solid=job("mesh",source=case/"mesh/solid.msh")
        assert solid["count"]>0 and solid["cut"]
    print("PASS",source.name,"nodes",len(field),"quality",min(field),max(field),flush=True)
recipe=json.loads((im/"tube.json").read_bytes())
recipe["geometry"]["axial_size"]=1.e-10
job("mesh",text=json.dumps(recipe),refuse="200 万")
assert not any((runtime/"modules").rglob("*.pyc"))
print("PASS input guards and both-domain mesh replay")
