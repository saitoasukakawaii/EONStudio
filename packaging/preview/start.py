"""Build the local WPF preview against a staged portable runtime, without changing either."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[2]
PREVIEW = ROOT / "build/preview"
APP = PREVIEW / "app"


def prepare(runtime):
    if not (runtime / "engine/files.json").is_file() or runtime == APP:
        raise ValueError("Pass the directory of a complete staged Windows package")
    (PREVIEW / "overrides").mkdir(parents=True, exist_ok=True)
    windows = PREVIEW / "windows"
    shutil.copytree(ROOT / "windows", windows, ignore=shutil.ignore_patterns("bin","obj","*.user"), dirs_exist_ok=True)
    shutil.copy2(Path(__file__).with_name("LivePreview.cs"),windows)
    source = windows / "WorkbenchWindow.cs"
    code = source.read_text(encoding="utf-8-sig")
    for old, new, count in [
        ("sealed class WorkbenchWindow", "sealed partial class WorkbenchWindow", 1),
        ("DockPanel.SetDock(bar,Dock.Top);", "StartPreview(bar);\n        DockPanel.SetDock(bar,Dock.Top);",1),
        ("await InstallMenu(view);", "await InstallMenu(view);\n            await EnablePreview(view);",2),
        ("tabs.Items.Remove(tab);","if(tab.Content is WebView2 oldView)ForgetPreview(oldView);\n                tabs.Items.Remove(tab);",1),
        ("view.Dispose();","ForgetPreview(view);\n            view.Dispose();",2),
        ('Path.Combine(Tools.Home,"WebView2")','Path.Combine(previewRoot,"profile")',1),
        ('loading.Text="组件工作台启动失败', 'PreviewLog(e.Message);\n            loading.Text="组件工作台启动失败',1),
        ('await OpenPage(new Uri(origin,"studio.html"),(TabItem)tabs.Items[0]);',
         'await OpenPage(new Uri(origin,"studio.html"),(TabItem)tabs.Items[0]);\n'
         '            if(Environment.GetEnvironmentVariable("EON_PREVIEW_UNIFIED")=="1" || IsUnitsPreview)\n'
         '                await OpenPage(new Uri(origin,"multiscale.html?study=unified"));\n'
         '            else if(Environment.GetEnvironmentVariable("EON_PREVIEW_TREE")=="1")\n'
         '                await OpenPage(new Uri(origin,"multiscale.html?study=tree#simulation"));\n'
         '            else if(Environment.GetEnvironmentVariable("EON_PREVIEW_MIXED")=="1")\n'
         '                await OpenPage(new Uri(origin,"multiscale.html?study=mixed"));',1),
    ]:
        if code.count(old) != count:
            raise ValueError(f"Update preview integration for {old}")
        code = code.replace(old,new)
    source.write_text(code,encoding="utf-8")
    for name in ("workbench/selection.js","native/catalog.json","examples/pulse.eon","examples/fork.eon"):
        target = PREVIEW / name
        target.parent.mkdir(parents=True,exist_ok=True)
        shutil.copy2(ROOT / name,target)
    env = os.environ.copy()
    dotnet = ROOT / "build/sdk/dotnet.exe"
    if dotnet.exists():
        env.update(DOTNET_ROOT=str(dotnet.parent),DOTNET_CLI_HOME=str(ROOT / "build/dotnet-home"),
                   NUGET_PACKAGES=str(ROOT / "build/nuget"))
    env["DOTNET_CLI_TELEMETRY_OPTOUT"]="1"
    subprocess.run([str(dotnet) if dotnet.exists() else "dotnet","publish",str(windows / "EONStudio.csproj"),
                    "-c","Release","-r","win-x64","--self-contained","true","-o",str(APP),
                    f"-p:NativeDir={runtime}","-p:NuGetAudit=false","-p:InformationalVersion=0.8.1+preview"],
                   cwd=ROOT,env=env,check=True)
    shutil.copytree(runtime / "engine",APP / "engine",dirs_exist_ok=True)
    shutil.copy2(runtime / "catalog.json",APP)


if __name__ == "__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runtime",type=Path,help="Directory of an existing staged portable build")
    parser.add_argument("--units",action="store_true",help="Preview display units and the incremental result reader")
    parser.add_argument("--ports",action="store_true",help="Launch the updated 0D runtime and tree presets in a separate build")
    parser.add_argument("--selection",action="store_true",help="Run the multi-selection preview without replacing an active window")
    parser.add_argument("--unified",action="store_true",help="Open the unified modeling canvas in a separate build")
    parser.add_argument("--canvas",action="store_true",help="Open the boundary and wave analysis preview")
    parser.add_argument("--tree",action="store_true",help="Open the standalone 1D simulation settings in a separate build")
    parser.add_argument("--mixed",action="store_true",help="Open the coupled workbench alongside the home tab")
    parser.add_argument("--build-only",action="store_true")
    args=parser.parse_args()
    if args.units:
        APP=PREVIEW / "app-units"
    elif args.ports:
        APP=PREVIEW / "app-ports"
    elif args.selection:
        APP=PREVIEW / "app-selection"
    elif args.unified:
        APP=PREVIEW / "app-unified"
    elif args.canvas:
        APP=PREVIEW / "app-boundaries"
    elif args.tree:
        APP=PREVIEW / "app-1d"
    prepare(args.runtime.resolve())
    if not args.build_only:
        env=dict(os.environ,EON_PREVIEW_UNITS="1" if args.units else "0",EON_PREVIEW_PORTS="1" if args.ports else "0",EON_PREVIEW_SELECTION="1" if args.selection else "0",EON_PREVIEW_UNIFIED="1" if args.unified or args.selection or args.ports or args.units else "0",EON_PREVIEW_TREE="1" if args.tree else "0",EON_PREVIEW_CANVAS="1" if args.canvas else "0",EON_PREVIEW_MIXED="1" if args.mixed or args.canvas else "0")
        studio=subprocess.Popen([str(APP / "EONStudio.exe")],cwd=APP,env=env)
        print(f"EONStudio preview PID {studio.pid}")
