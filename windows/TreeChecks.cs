using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;
public partial class MainWindow
{
    async Task CheckTrees(string folder,Func<FrameworkElement,string,Task> Capture)
    {
        foreach(var row in WillisCases.Value){
            var trial=Graph.Restore(TreeSample("Willis33/"+row.Id).Export());
            var config=TreeRun.Compile(trial);
            Check(config["waves"]!.AsArray().Count==12 && config["steps"]!.GetValue<int>()==2000 &&
                config["config"]!["network"]!.AsArray().Count==33-row.Remove.Length,"Willis33 "+row.Id);
        }
        var mat=TreeRun.Compile(Graph.Restore(TreeSample("Matthys37-12").Export()));
        Check(mat["steps"]!.GetValue<int>()==2400 && Math.Abs(TreeModel.Value(mat["duration"])-9.924)<1e-9,
            "Matthys37 period");
        var sampleTimes=Enumerable.Range(0,40).Select(i=>(i+.5)/8).ToArray();
        var testSignal=Enumerable.Repeat(1.0,40).ToArray();
        PeriodicAudit? Audit()=>PeriodicAudit.FromPorts(1,[new Trace("n1_Pa",sampleTimes,testSignal,"Pa")],new double[40]);
        Check(Audit() is {Converged:true,PortComparison:true},"stable port signals");
        testSignal[^1]=1.1;
        Check(Audit() is {Converged:false} failed && failed.Rows[^1].Channel=="n1_Pa","last beat changed");
        sampleTimes[5]+=.01;
        Check(Audit()==null,"do not infer phases on a nonuniform time grid");
        foreach(var (name,_) in TreeModel.Trees){
            var preset=new Graph();AddTree(preset,name,new());
            var restored=Graph.Restore(preset.Export());
            var body=TreeRun.Compile(restored);
            Check(body["waves"]!.AsArray().Count==restored.Nodes[0].Terminals.Count,"missing defaults "+name);
            if(name=="JCJ58"){
                var beds=body["waves"]!.AsArray().Where(w=>w!["kind"]?.ToString()=="singleTree").ToArray();
                Check(beds.Length==28 && beds.All(b=>TreeModel.Value(b!["params"]!["Pout"])==11332.37 &&
                    TreeModel.Value(b["params"]!["Pa0"])==11332.37 && TreeModel.Value(b["params"]!["leafR"])==0),
                    "JCJ58 pressure datum or leaf resistance");
            }
            if(name=="Matthys37"){
                var renal=body["config"]!["network"]!.AsArray().Single(v=>v!["label"]?.ToString()=="LeftRenal");
                Check(TreeModel.Value(renal!["L"])==.12,"Matthys 2007 Table 1, segment 24 must be 120 mm");
            }
            if(name!="Tree55"&&name!="ADAN77"&&Environment.GetEnvironmentVariable("EON_CHECK_ALL_TREES")=="1"){
                var output=await Task.Run(()=>TreeRun.Run(body,preset.Export(),Path.Combine(folder,name),default));
                Check(output.Traces.All(t=>t.X.Length==200),"preset solve "+name);
            }
            if(name=="Tree55"){
                var encoded=preset.Export();
                File.WriteAllBytes(Path.Combine(folder,"tree55.eon"),encoded);
                var solved=await Task.Run(()=>TreeRun.Run(body,encoded,Path.Combine(folder,"tree55"),default));
                Check(solved.Traces.Count==87&&solved.Traces.All(t=>t.X.Length==200),"55 tree output");
            }
        }
        var timer=Stopwatch.StartNew();
        LoadTreeSample("ADAN77");UpdateLayout();double main=timer.Elapsed.TotalMilliseconds;
        var linked=graph.Nodes.Single(n=>n.IsTree);
        FitLater();await Capture((FrameworkElement)Content,"adan77");
        Check(linked.Terminals.Select(p=>p.Anchor).Distinct().Count()==32,"network port anchors");
        var key=linked.Terminals.Single(p=>p.Name=="n38");
        Check(key.Side==HorizontalAlignment.Right&&key.Anchor.X>linked.Location.X+250,"n38 routing");
        timer.Restart();var window=new TreeWindow(this,graph,linked,"n38");
        window.Show();window.UpdateLayout();double open=timer.Elapsed.TotalMilliseconds;
        await Capture((FrameworkElement)window.Content,"tree-editor");
        const int frames=25;
        var ui=window.Diagram;var name38=ui.Current;
        Check(name38=="posterior_intercostal_T7_R","n38 identity");
        double Cost(bool cold){
            timer.Restart();ui.BenchmarkDrag(name38,frames,cold);
            return timer.Elapsed.TotalMilliseconds/(frames+1);
        }
        Cost(false);Cost(true);
        double cached=Cost(false),cold=Cost(true);
        var report=$"ADAN77 main {main:F2} ms, editor {open:F2} ms, redraw ({frames} moves) rebuild labels {cold:F3} ms, incremental {cached:F3} ms";
        ui.BenchmarkSelect(5,false);
        timer.Restart();ui.BenchmarkSelect(60,true);double full=timer.Elapsed.TotalMilliseconds/60;
        timer.Restart();ui.BenchmarkSelect(60,false);double localCost=timer.Elapsed.TotalMilliseconds/60;
        report+=$"\nSelect (60 moves): full {full:F4} ms, local {localCost:F4} ms";
        Check(ui.Current==name38,"selection benchmark changed model");
        foreach(string side in new[]{"sn","tn"})Check(ui.Probe(ui.Anchor(name38,side))==(name38,side),"hit target changed");
        var miss=new Point(-1e6,-1e6);
        for(int i=0;i<100;i++)ui.Probe(miss);
        timer.Restart();
        long bytes=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<10000;i++)if(ui.Probe(miss).label!=null)throw new InvalidDataException("false hit");
        bytes=GC.GetAllocatedBytesForCurrentThread()-bytes;
        report+=$"\nHit test (10000 misses): {timer.Elapsed.TotalMilliseconds:F2} ms, {bytes} managed bytes";
        File.WriteAllText(Path.Combine(folder,"ui-time.txt"),report);
        var next=window.Snapshot();
        window.Rewire(name38,"sn",null,null);
        bool disconnected=false;
        try{window.Snapshot();}catch(InvalidDataException){disconnected=true;}
        Check(disconnected,"disconnected network was allowed");
        var adjacent=TreeModel.Vessels(next).First(v=>v!["tn"]!.GetValue<int>()==37)!["label"]!.ToString();
        window.Rewire(name38,"sn",adjacent,"tn");
        next=window.Snapshot();window.Close();ApplyTree(linked,next);
        // Renumber two outlets. A persistent wire must follow the same
        // vessel end, including after an undo, rather than staying on n38.
        var renamed=graph.Nodes.Single(n=>n.IsTree);
        var swapped=renamed.Parameters.DeepClone().AsObject();
        foreach(var segment in TreeModel.Vessels(swapped))
            foreach(string keyName in new[]{"sn","tn"}){
                int number=segment![keyName]!.GetValue<int>();
                if(number is 38 or 40)segment[keyName]=78-number;
            }
        ApplyTree(renamed,swapped);
        Check(TreeRun.Peers(graph,renamed.Id,"n40").Single().Id=="RCR1","renumbered outlet");
        NavigateHistory(false);
        Check(TreeRun.Peers(graph,renamed.Id,"n38").Single().Id=="RCR1","undo renumber");
        var treeInput=graph.Export();var restored77=Graph.Restore(treeInput);
        var coupled=TreeRun.Compile(restored77);
        var tree=restored77.Nodes.Single(n=>n.IsTree);
        var p=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).Single(p=>p.Name=="n38");
        var local=TreeModel.States(tree.Parameters)[p.Key];
        var branch=restored77.Nodes.Single(n=>n.Kind=="RCR");
        var link=restored77.Edges.Single(e=>e.A.Id==tree.Id||e.B.Id==tree.Id);
        double Resistance()=>TreeModel.Value(TreeRun.Resolve(restored77,tree,p,local).State!["load"]!["params"]!["Rp"]);
        var before=Resistance();
        branch.Parameters["Rp"]=TreeModel.Value(branch.Parameters["Rp"])*1.25;
        Check(Math.Abs(Resistance()/before-1.25)<1e-12,"external edit");
        restored77.Disconnect.Execute(link);
        Check(!TreeRun.Resolve(restored77,tree,p,local).Linked&&Math.Abs(Resistance()/before-1)<1e-12,"disconnect restore");
        restored77.Connect.Execute(((object)link.B,(object)link.A));
        Check(Math.Abs(Resistance()/before-1.25)<1e-12,"reverse connection");
        File.WriteAllBytes(Path.Combine(folder,"adan77.eon"),treeInput);
        var native=await Task.Run(()=>TreeRun.Run(coupled,treeInput,Path.Combine(folder,"adan77"),default));
        Check(native.Traces.Count==96,"external RCR model");
        var small=new Graph();var arm=AddTree(small,"Arm5",new());
        var inlet=arm.Terminals.Single(p=>p.Inlet);
        var source=new Block("Driving","Pressure",new Point(-420,0),new(){["P"]=90d});
        var resistance=new Block("Feed","R",new Point(-200,0),new(){["R"]=.25});
        small.Nodes.Add(source);small.Nodes.Add(resistance);
        small.Edges.Add(new(source.Left,resistance.Left));small.Edges.Add(new(resistance.Right!,inlet));
        small.Settings["duration_s"]=.004;small.Settings["macro_dt_s"]=.0002;
        var snap=small.Export();
        var mixed=TreeRun.Coupled(small);
        Check(snap.SequenceEqual(small.Export()),"mixed conversion changed editor");
        var run=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,mixed,Path.Combine(folder,"tree-mixed"),false,(_,_)=>{},default));
        Check(run!=null&&run.Traces.Count>0,"mixed tree solve");
        small.Delete(source);small.Delete(resistance);
        var u=new Block("Velocity","BC_velocity",new(),new BoundarySignal("cm/s","linear",1,"0,15\n0.002,18\n0.004,15",null).Encode());
        small.Nodes.Add(u);small.Connect.Execute(((object)inlet,(object)u.Left));
        TreeModel.Trial(arm.Parameters)["duration"]=.004;TreeModel.Trial(arm.Parameters)["steps"]=20;
        var vel=await Task.Run(()=>TreeRun.Run(TreeRun.Compile(small),small.Export(),Path.Combine(folder,"velocity"),default));
        Check(vel.Traces.Any(x=>x.Name==inlet.Name+"_m_s"&&x.Y.Max()>.15&&x.Y.Max()<.181),"velocity in cm/s");
    }
}
