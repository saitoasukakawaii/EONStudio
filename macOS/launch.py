"""Run the desktop numerical bridge in an isolated interpreter, without shell evaluation."""
from pathlib import Path
import runpy
import sys

workspace=Path(sys.argv[1]).resolve(strict=True)
sys.path[:0]=[str(workspace / folder) for folder in ("EONMesh","EONMedImage")]
runpy.run_path(str(Path(__file__).with_name("SuiteWorker.py")),run_name="__main__")
