using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;

public partial class MainWindow
{
    async Task CheckPairedLoops(string folder,Func<FrameworkElement,string,Task> capture)
    {
        async Task<Result> Solve(Graph g,string sample) {
            var plan=MixedDrivers.Compile(g);
            var dir=Path.Combine(folder,sample);
            var result=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,plan.Model,dir,false,(_,_)=>{},default,plan.Drivers,plan.Editor));
            var manifest=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!;
            var domains=manifest["domains"]!.AsArray();
            var beds=domains.Where(d=>d!["dimension"]!.ToString()=="bed").ToArray();
            bool fork=sample=="avFork";
            Check(beds.Length==(fork?2:1),"one independent domain per paired bed");
            var bed=beds.Single(d=>d!["config"]!["name"]!.ToString()=="Bed1")!;
            Check(bed["config"]!["name"]!.ToString()=="Bed1"&&bed["ports"]!.AsArray().Count==2,"shared bed");
            Check(domains.Count(d=>d!["dimension"]!.ToString()=="0d")==1&&
                domains.Where(d=>d!["dimension"]!.ToString()=="1d").Sum(d=>d!["config"]!["network"]!.AsArray().Count)==(fork?5:3),"mixed tree layout");
            Check(RunArchive.Open(dir,default).Status==result!.Status,"paired replay");
            return result;
        }
        LoadJoint("avFork");FitLater();
        var split=Path.Combine(folder,"avFork.eon");
        Project.Save(split,graph.Export());
        await capture((FrameworkElement)Content,"avFork");
        var both=await Solve(Graph.Load(split),"avFork");
        var arterial=both.Traces.Where(t=>t.Name.EndsWith("_bed_arterial_in")).ToArray();
        Check(both.Audit is {Converged:true}&&Math.Abs(both.Audit.Rows[^1].Budget)<1e-11&&arterial.Length==2&&
            arterial[0].Y.Zip(arterial[1].Y,(a,b)=>Math.Abs(a-b)).Max()>1e-11,"independent paired branches");
        DisplayResult(both,Path.Combine(folder,"avFork"),false);
        Comparison.SelectedItem=arterial[1];Overlay(this,new RoutedEventArgs());
        await capture((FrameworkElement)Content,"avFork-result");
        foreach(var sample in new[]{"avWK","avTree"}){
            LoadJoint(sample);FitLater();
            var project=Path.Combine(folder,sample+".eon");Project.Save(project,graph.Export());
            var g=Graph.Load(project);
            var two=g.Nodes.Single(n=>n.Id=="Bed1");
            var side=g.Edges.Single(e=>e.A.Id==two.Id);
            g.Edges.Remove(side);
            bool rejected=false;
            try{MixedDrivers.Compile(g);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"single bed terminal accepted");
            g.Edges.Add(new(side.B,side.A));
            await capture((FrameworkElement)Content,sample);
            var result=await Solve(g,sample);
            var output=Path.Combine(folder,sample,"output");
            var meta=JsonNode.Parse(File.ReadAllText(Path.Combine(output,"periodic.json")))!;
            Check(meta["converged"]!.GetValue<bool>()&&meta["stable_cycles"]!.GetValue<int>()==3&&
                Math.Abs(Result.Number(meta["global_budget_m3"]!.ToString()))<1e-11,"paired periodic convergence");
            var trace=result.Traces.Single(t=>t.Name.EndsWith("_bed_arterial_in"));
            Check(trace.Y.Max()-trace.Y.Min()>1e-10&&result.Traces.Any(t=>t.Name.EndsWith("_bed_venous_in")),"paired exchange");
            Check(result.Traces.Any(t=>t.Name.Contains("_bed_mode"))==(sample=="avWK"),"WK hidden states");
            Check(RunArchive.LoadProfiles(Path.Combine(folder,sample),default).Times.Length==20,"bed spatial profiles");
            DisplayResult(result,Path.Combine(folder,sample),false);
            Check(ReferenceEquals(Channels.SelectedItem,trace)&&result.Audit is {Converged:true},"audited signed flow");
            if(sample=="avWK"){
                var window=AuditWindow(result.Audit!);window.Show();
                await capture((FrameworkElement)window.Content,"convergence");
                window.Close();
            }
            await capture((FrameworkElement)Content,sample+"-result");
            if(sample=="avWK"){
                g.Settings["periodic"]!["max_cycles"]=2;
                var limited=await Solve(g,"avLimit");
                Check(limited.Status.Contains("未收敛")&&limited.Audit is {Converged:false},"two-beat limit");
                var scratch=Path.Combine(folder,"bad-beat");Directory.CreateDirectory(scratch);
                foreach(string file in new[]{"periodic_previous.csv","periodic_channels.csv","periodic_history.csv","periodic.json"})
                    File.Copy(Path.Combine(output,file),Path.Combine(scratch,file));
                var previous=Path.Combine(scratch,"periodic_previous.csv");
                var table=File.ReadAllLines(previous);var row=table[1].Split(',');row[1]="100000";table[1]=string.Join(",",row);File.WriteAllLines(previous,table);
                bool invalid=false;
                try{
                    var manifest=JsonNode.Parse(File.ReadAllText(Path.Combine(folder,sample,"manifest.json")))!;
                    PeriodicAudit.Read(scratch,manifest["settings"]!["periodic"]!,result.Traces,default);
                }catch(InvalidDataException){invalid=true;}
                Check(invalid,"tampered previous beat accepted");
            }
            g.Settings.Remove("periodic");
            if(sample=="avTree")g.Delete(g.Nodes.Single(n=>n.Id=="External"));
            var shortRun=await Solve(g,sample+"Short");
            Check(shortRun.Traces.Count(t=>t.Name.Contains("_bed_"))==2,"bed volume flow traces");
            var rows=File.ReadLines(Path.Combine(folder,sample+"Short","output","ledger.csv")).Skip(1).Select(s=>s.Split(',')).ToArray();
            Check(!shortRun.Periodic&&rows.Length==80&&rows.All(r=>Math.Abs(Result.Number(r[^1]))<1e-13),"transient bed balance");
        }
    }
}
