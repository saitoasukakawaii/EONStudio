"""Build or watch the native WPF project, using the engine from a portable installation."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runtime",type=Path,help="Extracted EONStudio directory with engine and native DLLs")
    parser.add_argument("--build-only",action="store_true")
    args = parser.parse_args()
    runtime = args.runtime.resolve()
    for name in ("engine/files.json","catalog.json","eon_studio.dll"):
        if not (runtime/name).is_file():
            parser.error("Incomplete portable runtime: "+name)
    dotnet = shutil.which("dotnet") or str(ROOT/"build/sdk/dotnet.exe")
    project = str(ROOT/"windows/EONStudio.csproj")
    env = dict(os.environ, NativeDir=str(runtime), StudioPreviewRuntime=str(runtime),
               DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER="1",DOTNET_CLI_TELEMETRY_OPTOUT="1")
    command = ["build",project] if args.build_only else ["watch","--project",project,"run","--","--native"]
    subprocess.run([dotnet,*command],cwd=ROOT,env=env,check=True)


if __name__=="__main__":
    main()
