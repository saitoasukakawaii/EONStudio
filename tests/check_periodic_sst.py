"""Run the packaged periodic SST, including odd sampling and the physical scaling."""
from cmath import exp
from math import fsum, isclose, isfinite, tau
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def check(executable, example, n):
    with tempfile.TemporaryDirectory(prefix="studio-sst-") as tmp:
        wd = Path(tmp)
        shutil.copyfile(example / "cca_inlet.dat", wd / "cca_inlet.dat")
        cfg = (example / "cca.yaml").read_text(encoding="utf-8")
        cfg = cfg.replace("nsteps: 16384", f"nsteps: {n}").replace("cycles: 4", "cycles: 2")
        (wd / "cca.yaml").write_text(cfg, encoding="utf-8")
        job = subprocess.run([executable, "-i", "cca.yaml"], cwd=wd, capture_output=True,
                             timeout=120, text=True, errors="replace")
        if job.returncode or f"Completed {2*n} steps" not in job.stdout + job.stderr:
            raise RuntimeError((job.stdout + job.stderr)[-1500:])
        spectrum, = wd.glob(f"Zhat*_{n}")
        kernel, = wd.glob(f"Y_*_{n}")
        z = []
        for i, line in enumerate(spectrum.read_text().splitlines()):
            f, re, im = map(float, line.split())
            assert isclose(f, (i-n//2)*tau/1.1, abs_tol=1e-9)
            z.append(complex(re, im))
        y = list(map(float, kernel.read_text().split()))
        assert len(z) == len(y) == n and all(map(isfinite, y))
        center = n//2
        for j in range(1, (n-1)//2+1):
            assert z[center-j] == z[center+j].conjugate()
        # Independent direct inversion from the physical impedance export.
        # Fixture CGS: rho=1.06, g=981, Lr=1, q=10, scaled period=11.
        for t in (0, 1, 2, 7, center, n-1):
            expected = fsum((exp(1j*tau*(((j-center)*t) % n)/n)/value).real
                            for j, value in enumerate(z)) * (1.06*981/(10*11))
            assert isclose(y[t], expected, rel_tol=1e-12, abs_tol=2e-12), (n, t, expected, y[t])
        for field in ("P", "Q", "U", "A"):
            trace, = (wd / "results").glob(f"*_{field}.dat")
            values = trace.read_text().split()
            assert values and all(isfinite(float(x)) for x in values)
        print("Periodic SST passed", n, "samples per cycle")


if __name__ == "__main__":
    for samples in (16384, 16000, 16001):
        check(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), samples)
