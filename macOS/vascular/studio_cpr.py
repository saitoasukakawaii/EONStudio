"""Display strips of the reviewed branch, using EONMedImage's pinned CPR sampler.

The cached grayscale is 8-bit display data. Never treat it as HU, as a flat
georeferenced image, or as a way of recalculating the contour diameters.
"""
import numpy as np

from ..core.image import ImageVolume
from . import cta
from .cpr import curved_reformat
from .paths import VesselPath

ANGLES = (0, 45, 90, 135)
COLUMNS = 1025
HALF_ROWS = 64


def reformat(source, output, *, digest, branch, projection, thickness):
    if not digest:
        raise ValueError("缺少复核记录的校验值。")
    study, sha = cta.read_study(source, digest)
    if type(branch) is not int or not 1 <= branch <= len(study["branches"]):
        raise ValueError("请选择一条有效的支路。")
    if (projection not in ("single", "mip", "mean", "minip") or type(thickness) is not int
            or thickness not in ((0,) if projection == "single" else (2, 4, 8))):
        raise ValueError("请选择单层或 2、4、8 mm 厚层。")
    mask, gray, labels = cta.load_volume(source, study)
    overlay = mask if labels is None else ImageVolume(labels, mask.spatial, "label")
    if labels is not None and labels.max() > 2:
        raise ValueError("双腔标签范围错误。")
    rows = study["branches"][branch-1]["sections"]
    points = VesselPath([row["point"] for row in rows])
    distances = np.array([row["s"] for row in rows], float)
    if not (np.isfinite(distances).all() and np.all(np.diff(distances) > 0)
            and distances[0] == 0 and distances[-1] <= 1e6):
        raise ValueError("截面沿程距离不完整。")
    half = max(row["half"] for row in rows)
    pitch = float(min(mask.spatial.spacing))
    args = {} if projection == "single" else dict(slab_thickness_mm=thickness, slab_step_mm=max(.25, pitch/2))
    strips = curved_reformat(ImageVolume(gray, mask.spatial), points, overlay=overlay,
                            half_width_mm=half, sample_step_mm=half/HALF_ROWS,
                            station_step_mm=max(.08, pitch/2, points.arc_length[-1]/960),
                            angles_deg=ANGLES, projection=projection, **args)

    # CPR subdivides each chord independently. Display uniform distances in the
    # section record's own s-coordinate, preserving every reviewed vertex.
    arc = strips["arc_length_mm"]
    position = np.interp(arc, points.arc_length, distances)
    grid = np.linspace(0., distances[-1], COLUMNS)
    nearest = np.searchsorted(.5*(position[1:]+position[:-1]), grid)
    def sample(name):
        # Result indexed by view, row from negative to positive offset, column.
        return strips[name][:,nearest,:].transpose(0, 2, 1)
    valid = sample("valid")
    if not valid.any():
        raise ValueError("这条支路没有落在影像内的采样点。")
    pixels = np.zeros(valid.shape + (2,), dtype="u1")
    pixels[..., 0][valid] = np.rint(sample("intensity")[valid]).clip(0, 255).astype("u1")
    pixels[..., 1] = np.where(valid, sample("overlay"), 255)
    if projection == "mean":
        # A valid slab average can have an out-of-image central plane.
        pixels[..., 1][valid & ~sample("center_valid")] = 254
    file = output/"strip.bin"
    pixels.tofile(file)
    meta = dict(format="eonstudio-cpr", version=1, study=sha, branch=branch,
                angles=list(ANGLES), width=COLUMNS, height=2*HALF_ROWS+1, half=half,
                length=float(distances[-1]), sections=[row["id"] for row in rows],
                sampling="display-gray8", affine=False, unit="mm", projection=projection,
                thickness=thickness, depthSamples=len(strips.get("depth_offsets_mm", [0])),
                overlayAt="peak" if projection in ("mip", "minip") else "center",
                hash=cta.digest(file, 2_000_000))
    cta.save_json(output/"strip.json", meta)
