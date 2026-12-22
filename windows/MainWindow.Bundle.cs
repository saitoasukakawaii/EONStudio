using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

public partial class MainWindow
{
    // Run only synthetic inputs from the published editor, using its normal process adapter.
    internal async Task SmokeBundle(Tools tools,string root)
    {
        foreach (bool periodic in new[]{false,true})
        {
            var model=Graph.Load(Project.Asset("pulse.eon"));
            if (periodic)
            {
                model.Settings["periodic"]=new JsonObject { ["phases"]=16, ["max_cycles"]=2, ["consecutive"]=2 };
                model.Settings["coupling"]=new JsonObject { ["linear_solver"]="sparse_gmres", ["gmres_restart"]=12 };
            }
            var folder=Path.Combine(root,periodic ? "native-periodic" : "native");
            var input=model.Export(true);
            var result=await Task.Run(()=>Runner.Run(tools,input,folder,false,(_,_)=>{},default))
                ?? throw new InvalidDataException("No solver result");
            if (result.Periodic!=periodic || (periodic
                ? !result.Status.Contains("未收敛") || result.Traces.Any(t=>t.X.Length!=16 || t.X[^1]!=.8)
                : result.Traces.Count!=4 || result.Traces.Any(t=>t.X.Length<20 || t.X[^1]!=.008)))
                throw new InvalidDataException("Incomplete bundled result");
            var archive=folder+".zip";
            var replay=await Task.Run(()=>{
                ResultPackage.Write(folder,archive,default);
                return ResultPackage.Read(archive,folder+"-reopened",default).Output;
            });
            if(replay.Traces.Count!=result.Traces.Count||!replay.Traces.Zip(result.Traces).All(p=>p.First.Y.SequenceEqual(p.Second.Y)))
                throw new InvalidDataException("ZIP replay mismatch");
            DisplayResult(replay,folder,true);
            var profiles=RunArchive.LoadProfiles(folder,default);
            var dialog=new ProfileDialog(profiles,replay.Status,true) { Owner=this };
            dialog.Show();
            await dialog.Smoke(folder);
            dialog.Close();
            var pressures=replay.Traces.Where(t=>t.Unit=="Pa").Take(2).ToArray();
            if (pressures.Length!=2) throw new InvalidDataException("Missing interface pressures");
            Waveforms.Export(Path.Combine(folder,"comparison.csv"),periodic,pressures,default);
        }
        var fork=Graph.Load(Project.Asset("fork.eon")).Export(true);
        var branchFolder=Path.Combine(root,"fork");
        await Task.Run(()=>Runner.Run(tools,fork,branchFolder,false,(_,_)=>{},default));
        var branchProfiles=RunArchive.LoadProfiles(branchFolder,default);
        var inspector=new ProfileDialog(branchProfiles,"分叉示例 · 瞬态计算完成",true) { Owner=this };
        inspector.Show();
        inspector.SmokeFork(branchFolder);
        inspector.Close();
        var modules=new ModuleDialog { Owner=this };
        modules.Show();
        await modules.Smoke(Path.Combine(Environment.CurrentDirectory,"module-jobs"),root);
        modules.Close();
    }
}
