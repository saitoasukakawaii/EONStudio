using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;
public partial class MainWindow
{
    async Task CheckVariable(string folder,Func<FrameworkElement,string,Task> capture)
    {
        LoadJoint("avFork");
        var dialog=new SolverDialog(graph.Settings){Owner=this};dialog.Show();
        var options=dialog.TestAdaptive();
        await capture((FrameworkElement)dialog.Content,"adaptive-settings");dialog.Close();
        ApplySettings(options);
        var snapshot=graph.Export();
        var file=Path.Combine(folder,"adaptive.eon");Project.Save(file,snapshot);
        var copy=Graph.Load(file);
        Check(JsonNode.DeepEquals(copy.Settings["adaptive"],VariableStep.Defaults()),"adaptive round trip");
        async Task<Result> Solve(Graph g,string id){
            var plan=MixedDrivers.Compile(g);
            string path=Path.Combine(folder,id);
            var result=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,plan.Model,path,false,(_,_)=>{},default,plan.Drivers,plan.Editor));
            Check(result?.Steps is {Rejected:>0,Worst:<=1} v&&v.Min<v.Max*.8&&RunArchive.Open(path,default).Steps==v,"adaptive intervals "+id);
            return result!;
        }
        var run=await Solve(copy,"adaptiveFork");
        Check(run.Audit?.Converged==true&&Math.Abs(run.Audit.Rows[^1].Budget)<1e-11,"adaptive balance");
        DisplayResult(run,Path.Combine(folder,"adaptiveFork"),false);
        await capture((FrameworkElement)Content,"adaptive-result");
        copy.Settings.Remove("periodic");
        var transient=await Solve(copy,"adaptiveShort");
        Check(!transient.Periodic&&RunArchive.LoadProfiles(Path.Combine(folder,"adaptiveShort"),default).Times.Length==21,"adaptive grid fields");
        var test=new RefinementWindow(this,snapshot,Path.Combine(folder,"refinement")){Owner=this};test.Show();
        try{
        var result=await test.Run(RuntimeFiles.Bundled);
        Check(result.Levels.Select(r=>r.Cells).SequenceEqual(new[]{35,35,35,70,140})&&
            result.Levels.All(r=>r.Ready)&&result.Channels.Count(x=>x.Name.EndsWith("_bed_arterial_in"))==2,"nested meshes");
        Check(result.Channels.First(c=>c.Name.EndsWith("_bed_arterial_in")).Pass(2)&&
              !result.Channels.First(c=>c.Name.EndsWith("_bed_venous_in")).Pass(2),"per-channel screening");
        Check(result.Channels.Where(c=>c.Name.Contains("_bed_")&&c.Name.EndsWith("_in")).All(c=>
            c.Rows.Count==4&&c.Rows[1].Delta<c.Rows[0].Delta&&c.Rows[3].Delta<c.Rows[2].Delta),"bed convergence");
        await capture((FrameworkElement)test.Content,"refinement");
        }finally{test.Close();}
        Check(graph.Export().SequenceEqual(snapshot),"refinement mutated the active graph");
        var limited=Graph.Restore(snapshot);limited.Settings["periodic"]!["max_cycles"]=2;
        var level=Refinement.Level(limited.Export(),4,4,out _,out _,out _);
        Check(level.Settings["adaptive"]==null&&level.Settings["periodic"]!["max_cycles"]!.GetValue<int>()==2,"study overrides");
        var shortStudy=await Task.Run(()=>Refinement.Run(copy.Export(),RuntimeFiles.Bundled,Path.Combine(folder,"transientStudy"),null,default));
        Check(shortStudy.Channels.Count==11&&shortStudy.Levels.All(l=>l.Cycles==0),"transient channel alignment");
    }
}
