"""Offline packaged adapter check. Run with engine/python/python.exe -I -B -X utf8."""
import json, sys, subprocess
from pathlib import Path
root=Path(sys.argv[1])
root.mkdir()
app=next(p for p in Path(sys.executable).resolve().parents if (p/"SuiteWorker.py").is_file())
sys.path.insert(0,str(app/"modules/lib"))
from eonmesh.bundle import check
import numpy as np

def run(name,**params):
    dst=root/name
    dst.mkdir()
    (dst/"request.json").write_text(json.dumps(params),encoding="utf8")
    subprocess.run([sys.executable,"-I","-B","-X","utf8",app/"SuiteWorker.py"],cwd=dst,check=True,timeout=150)
    return dst

image=run("dual",module="image",source="",dual=True,loop_example=True,low=180,high=900,sigma=.22,
          seed="0,0,39.2",false_seed="12.6,0,39.2")
assert set((image/"mask.bin").read_bytes())=={0,1,2}
study=run("review",module="sections",source=str(image),dual=True,closing=0,interval=3,spur=2)
s=json.loads((study/"study.json").read_bytes())
assert s["cycles"]==len(s["contacts"])==2
q=s["branches"][0]["sections"][1]["point"]
q[0]+=.25
review=run("move",module="move_center",source=str(study),section=1,point=q)
model=run("model",module="reconstruct",source=str(review),approved=[1,2],step=1.,mesh=True,edits={},inlet=1)
recipe=model/"eonmesh.json"
mesh=run("mesh",module="mesh",source=str(recipe),text=recipe.read_text())
check(mesh/"mesh")
v=json.loads((mesh/"result.eonview").read_bytes())
assert len(v["fields"])==3 and not v["handoff"]
assert set(np.fromfile(mesh/"field1.bin",dtype="<f8"))=={1.,2.}
print(v['metrics'],v['fields'])

# Oblique classic CT with reverse file order, avoiding raw input dependencies.
from pydicom.dataset import FileDataset,FileMetaDataset
from pydicom.uid import ExplicitVRLittleEndian,CTImageStorage,generate_uid
from eonmedimage.vascular.cta_network import phantom

volume=phantom()
source=root/"CT";source.mkdir()
origin=np.array([-75.,34.,5.])
direction=np.array([[.8,-.6,0],[.6,.8,0],[0,0,1.]])
series=generate_uid()
for z in range(volume.shape[2]):
    path=source/f"{1000-z}.dcm"
    meta=FileMetaDataset()
    meta.TransferSyntaxUID=ExplicitVRLittleEndian
    meta.MediaStorageSOPClassUID=CTImageStorage
    meta.MediaStorageSOPInstanceUID=generate_uid()
    ds=FileDataset(path,{},file_meta=meta,preamble=bytes(128))
    ds.SOPClassUID=CTImageStorage
    ds.SOPInstanceUID=meta.MediaStorageSOPInstanceUID
    ds.SeriesInstanceUID=series
    ds.Modality="CT"
    ds.ImagePositionPatient=(origin+direction[:,2]*.7*z).tolist()
    ds.ImageOrientationPatient=direction[:,:2].T.ravel().tolist()
    ds.PixelSpacing=[.7,.7]
    ds.Rows=volume.shape[1];ds.Columns=volume.shape[0];ds.SamplesPerPixel=1
    ds.PhotometricInterpretation="MONOCHROME2"
    ds.BitsAllocated=16;ds.BitsStored=16;ds.HighBit=15;ds.PixelRepresentation=1
    ds.RescaleIntercept=-1024;ds.RescaleSlope=1
    ds.PixelData=np.rint(volume.data[:,:,z].T+1024).astype("<i2").tobytes()
    ds.save_as(path,enforce_file_format=True)

def point(i,j,k):
    return origin+direction@np.array([i,j,k])*.7

scanned=run("dicom",module="image",source=str(source),dual=True,low=180,high=900,sigma=.22,
            seed=",".join(map(str,point(32,16,56))),false_seed=",".join(map(str,point(50,16,56))))
scan_review=run("dicom-review",module="sections",source=str(scanned),dual=True,closing=0,interval=3,spur=2)
network=json.loads((scan_review/"study.json").read_bytes())
assert network["cycles"]==2
np.testing.assert_allclose([c["point"] for c in network["contacts"]],
                           [point(41.5,16,20),point(41.5,16,92)],atol=1.e-5)
print("Rotated dual-lumen CT and communication locations verified")
