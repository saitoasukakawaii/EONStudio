"""Portable regression with an oblique synthetic CTA series. No patient data."""
import json
import os
from pathlib import Path
import subprocess
import sys

root=Path(sys.argv[1]).resolve()
root.mkdir()
app=next(p for p in Path(sys.executable).resolve().parents if (p/"SuiteWorker.py").is_file())
sys.path.insert(0,str(app/"modules/lib"))
os.environ["EONMEDIMAGE_BACKEND"]="cpp"
import numpy as np
from pydicom.dataset import FileDataset,FileMetaDataset
from pydicom.uid import ExplicitVRLittleEndian,CTImageStorage,generate_uid
from eonmedimage.vascular.cta import phantom
from eonmesh.bundle import check

source=root/"CTA";source.mkdir()
volume=phantom()
series=generate_uid()
orientation=np.array([[.8,-.6,0],[.6,.8,0],[0,0,1]])
origin=np.array([-105.,95.,13.])
for z in range(volume.shape[2]):
    path=source/f"{1000-z}.dcm"
    meta=FileMetaDataset()
    meta.TransferSyntaxUID=ExplicitVRLittleEndian
    meta.MediaStorageSOPClassUID=CTImageStorage
    meta.MediaStorageSOPInstanceUID=generate_uid()
    ds=FileDataset(path,{},file_meta=meta,preamble=bytes(128))
    ds.SOPClassUID=CTImageStorage
    ds.SeriesInstanceUID=series
    ds.SOPInstanceUID=meta.MediaStorageSOPInstanceUID
    ds.Modality="CT"
    ds.ImagePositionPatient=(origin+orientation[:,2]*z*.6).tolist()
    ds.ImageOrientationPatient=orientation[:,:2].T.ravel().tolist()
    ds.PixelSpacing=[.5,.5]
    ds.Rows=volume.shape[1];ds.Columns=volume.shape[0];ds.SamplesPerPixel=1
    ds.PhotometricInterpretation="MONOCHROME2"
    ds.BitsAllocated=16;ds.BitsStored=16;ds.HighBit=15;ds.PixelRepresentation=1
    ds.RescaleIntercept=-1024;ds.RescaleSlope=1
    ds.PixelData=np.rint(volume.data[:,:,z].T+1024).astype("<i2").tobytes()
    ds.save_as(path,enforce_file_format=True)


def job(name,**params):
    work=root/name
    work.mkdir()
    (work/"request.json").write_text(json.dumps(params),encoding="utf8")
    subprocess.run([sys.executable,"-I","-B","-X","utf8",app/"SuiteWorker.py"],cwd=work,
                   check=True,timeout=150)
    return work


point=origin+orientation@np.array([24.,16.,0.])
seg=job("segment",module="image",source=str(source),low=180,high=900,sigma=.22,
        seed=",".join(str(v) for v in point))
view=json.loads((seg/"result.eonview").read_bytes())
np.testing.assert_allclose(view["spatial"]["direction"],orientation)
mask=(seg/"mask.bin").read_bytes()
if sys.platform=="darwin":
    # The native Mac bridge ships its own deterministic bifurcation geometry.
    # Compare every voxel, including z-major byte order, against the source phantom.
    expected=((volume.data>=180)&(volume.data<=900)).T.astype("u1").tobytes()
    assert mask==expected and mask.count(b"\x01")==20315
else:
    assert mask.count(b"\x01")==20678
review=job("review",module="sections",source=str(seg),interval=3.,closing=0.,spur=2.)
graph=json.loads((review/"study.json").read_bytes())
assert len(graph["branches"])==3 and graph["stats"]["excluded"]==0
r=graph["branches"][0]["sections"][3]["radii"]
out=job("model",module="reconstruct",source=str(review),step=.8,inlet=1,
        edits={"3":[v*1.04 for v in r]},mesh=True)
tree=json.loads((out/"tree1d.json").read_bytes())
assert len(tree["ports"])==3 and {p["tag"] for p in tree["ports"]}=={1,2,100}
recipe=out/"eonmesh.json"
built=job("mesh",module="mesh",source=str(recipe),text=recipe.read_text())
check(built/"mesh")
result=json.loads((built/"result.eonview").read_bytes())
assert not result["handoff"] and result["count"]==tree["vertices"]
assert set(np.fromfile(built/"field0.bin",dtype="<f8"))=={0,1,2}
assert np.fromfile(built/"field1.bin",dtype="<f8").min()>0
print("Rotated CTA, seeded lumen, edited 1D tree, OBJ and EONMesh verified",len(tree["segments"]),tree["tetrahedra"])
