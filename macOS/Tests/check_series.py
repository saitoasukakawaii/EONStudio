"""Read two synthetic series from one directory and crop in index space."""
import json
from pathlib import Path
import shutil
import subprocess
import sys

runtime, branch, dual, output = [Path(v).resolve() for v in sys.argv[1:]]
sys.path.insert(0,str(runtime/'modules/lib'))
import numpy as np
import pydicom
from eonmedimage.io.dicom import read_series
from eonmedimage.io.volume import read_volume
from eonmedimage.vascular import series

output.mkdir()
source=output/'混合 序列'
shutil.copytree(branch/'CTA',source/'Y')
shutil.copytree(dual/'CT',source/'双腔')
# Synthetic identifiers let us verify that metadata does not leak to the chooser.
instance=source/'Y/1000.dcm'
sample=pydicom.dcmread(instance)
sample.PatientName='TEST^LOCAL'
sample.PatientID='TEST_SECRET_ID'
sample.SeriesDescription='TEXT_NOT_FOR_PREVIEW'
sample.SeriesNumber=7
sample.save_as(instance,enforce_file_format=True)


def job(label,mode,fail=False,**kwargs):
    work=output/label
    work.mkdir()
    req=dict(module=mode,source=str(source),**kwargs)
    (work/'request.json').write_text(json.dumps(req))
    p=subprocess.run([sys.executable,'-I','-B','-X','utf8',runtime/'SuiteWorker.py'],cwd=work,
                     capture_output=True,text=True,timeout=90)
    if fail:
        assert p.returncode and 'Traceback' not in p.stderr, p
        assert not (work/'result.eonview').exists()
    else:
        assert p.returncode==0, p.stderr
    return work


index=job('scan','dicom_index')
text=(index/'series.json').read_text()
for secret in (sample.SeriesInstanceUID,sample.SOPInstanceUID,sample.PatientID,sample.PatientName,
               sample.SeriesDescription,str(source)):
    assert str(secret) not in text
records=json.loads(text)['series']
assert len(records)==2 and {r['count'] for r in records}=={91,113}
row=next(r for r in records if r['count']==91)
assert row['shape']==[97,65,91]
key=row['key']
view=job('preview','dicom_preview',seriesKey=key)
meta=json.loads((view/'preview.json').read_text())
pixels=np.fromfile(view/'preview.bin',dtype=np.uint8)
assert meta['key']==key and meta['shape']==row['shape'] and pixels.size==np.prod(row['shape'])
assert pixels.max()>pixels.min()
ref=read_series(source/'Y')
np.testing.assert_array_equal(series.read_crop(source,key,None).data,ref.data.astype('f4'))
box=[3,92,6,59,4,83]
request=dict(low=180,high=900,sigma=0,seed='',crop=box,seriesKey=key)
work=job('crop','image',**request)
mask=read_volume(work/'mask.npz','mask')
expected=(ref.data[3:92,6:59,4:83]>=180)
np.testing.assert_array_equal(mask.data,expected)
np.testing.assert_allclose(mask.spatial.origin,ref.spatial.world(box[::2]),atol=1e-9)
np.testing.assert_allclose(mask.spatial.direction,ref.spatial.direction)
np.testing.assert_allclose(mask.spatial.world([27,11,47]),ref.spatial.world([30,17,51]))
job('bounds','image',True,**dict(request,crop=[1,97,0,66,0,2]))
job('empty','image',True,**dict(request,crop=[1,1,2,5,0,4]))
job('no-selection','image',True,low=180,high=900,sigma=0,seed='')
assert len(series.catalog(source)['series'])==2
# A changed instance must invalidate the selection even when shape is unchanged.
sample.BurnedInAnnotation="YES"
sample.save_as(instance,enforce_file_format=True)
job('changed','image',True,**request)
bad=series.catalog(source)['series']
assert len(bad)==2 and '烧录' in next(r for r in bad if r['count']==91)['issue']
sample.BurnedInAnnotation="NO"
sample.save_as(instance,enforce_file_format=True)
assert all('issue' not in r for r in series.catalog(source)['series'])
print("PASS multiple DICOM series, minimal metadata, bounded preview, exact oblique crop, changed series and burned annotations")
