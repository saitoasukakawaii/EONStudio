"""Run with the published embedded Python in an empty synthetic test directory."""
import json
import os
from pathlib import Path
import subprocess
import sys

app=Path(sys.executable).resolve().parents[2]
sys.path.insert(0,str(app/"modules/lib"))
os.environ["EONMEDIMAGE_BACKEND"]="cpp"
p=Path(sys.argv[1]).resolve()
p.mkdir()
os.chdir(p)
import pydicom as pd, numpy as np
from pydicom.dataset import FileDataset,FileMetaDataset
from pydicom.uid import ExplicitVRLittleEndian,CTImageStorage,generate_uid
source=p/'synthetic';source.mkdir()
series=generate_uid()
for z in range(5):
 f=source/f"{5-z}.dcm"
 meta=FileMetaDataset()
 meta.TransferSyntaxUID=ExplicitVRLittleEndian
 meta.MediaStorageSOPClassUID=CTImageStorage
 meta.MediaStorageSOPInstanceUID=generate_uid()
 ds=FileDataset(f,{},file_meta=meta,preamble=bytes(128))
 ds.SOPClassUID=CTImageStorage
 ds.SeriesInstanceUID=series
 ds.SOPInstanceUID=meta.MediaStorageSOPInstanceUID
 ds.Modality="CT"
 ds.ImagePositionPatient=[0,0,z*1.5]
 ds.ImageOrientationPatient=[1,0,0,0,1,0]
 ds.PixelSpacing=[.6,.4]
 ds.Rows=16;ds.Columns=20;ds.SamplesPerPixel=1;ds.PhotometricInterpretation='MONOCHROME2'
 ds.BitsAllocated=16;ds.BitsStored=16;ds.HighBit=15;ds.PixelRepresentation=1
 image=np.zeros((16,20),dtype=np.int16);image[2:8,4:12]=500;image[10:12,5:7]=500
 ds.PixelData=image.tobytes();ds.save_as(f,enforce_file_format=True)
from eonmedimage.io.dicom import read_series
from eonmedimage.io.volume import write_volume, read_volume
from eonmedimage.backend import native
volume=read_series(source)
assert volume.shape==(20,16,5) and np.allclose(volume.spatial.spacing,[.4,.6,1.5])
for suffix in ('.nii.gz','.nrrd','.mha','.npz'):
 target=p/('test'+suffix)
 write_volume(volume,target)
 back=read_volume(target)
 assert back.spatial.same(volume.spatial) and np.array_equal(back.data,volume.data)
print("DICOM, NIfTI, NRRD, MHA and NPZ metadata round trips passed")


def run(name,**params):
    job=p/name
    job.mkdir()
    (job/"request.json").write_text(json.dumps(params),encoding="utf8")
    subprocess.run([sys.executable,"-I","-B","-X","utf8",app/"SuiteWorker.py"],cwd=job,check=True)
    return job,json.loads((job/"result.eonview").read_bytes())


seg,view=run("segmentation",module="image",source=str(source),low=180,high=900,sigma=0,seed="2,1.8,0")
assert (seg/"mask.bin").read_bytes().count(b"\x01")==240
assert view["shape"]==[20,16,5] and view["handoff"]
recipe=app/"modules/tube-fsi.json"
mesh,report=run("dual",module="mesh",source=str(recipe),text=recipe.read_text())
solid,wall=run("solid",module="mesh",source=str(mesh/"mesh/solid.msh"))
assert report["count"]>0 and wall["count"]>0 and report["handoff"]
print("LPS region growing, two-domain mesh and solid reload passed")
