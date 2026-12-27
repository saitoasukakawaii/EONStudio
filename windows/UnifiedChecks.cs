using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using static EONStudio.CanvasStudy;

namespace EONStudio;

public partial class MainWindow
{
    static void CheckZeroSummary(string key,JsonObject config,bool snapshot,JsonObject summary){
        if(key is "cuff_arm" or "cuff_wrist"){
            Check(summary["mode"]?.ToString()=="cuff_transient"&&summary["duration_s"]!.GetValue<double>()==8&&
                Math.Abs(summary["volume_max_residual_ml"]!.GetValue<double>())<1e-7,"cuff duration or volume balance");
            return;
        }
        if(snapshot){
            Check(config["min_cycles"]!.GetValue<int>()==11&&config["max_cycles"]!.GetValue<int>()==11&&
                config["steps_per_cycle"]!.GetValue<int>()==10000&&summary["cycles"]!.GetValue<int>()==11,
                "KS reference must preserve the original beat 11");
            return;
        }
        int required=config["stable_cycles"]?.GetValue<int>()??1;
        if(key is "ks_simple" or "ks_full")Check(required==3&&config["tol"]!.GetValue<double>()==.001,"KS periodic settings");
        Check(summary["converged"]!.GetValue<bool>()&&summary["stable_cycles"]!.GetValue<int>()>=required&&
            summary["beat_error"]!.GetValue<double>()<=config["tol"]!.GetValue<double>(),
            $"periodic convergence failed at beat {summary["cycles"]}, error {summary["beat_error"]} ({summary["beat_error_channel"]})");
    }

    async Task CheckUnified(string folder,Func<FrameworkElement,string,Task> capture){
        var root=Path.Combine(folder,"unified");
        Directory.CreateDirectory(root);
        var errors=new List<string>();
        foreach(var (key,config,snapshot) in ZeroModels.Presets()){
            try{
                var g=ZeroModels.Import(config);var restored=Graph.Restore(g.Export());
                var cfg=ZeroSolver.Compile(restored);
                if(Environment.GetEnvironmentVariable("EON_ALL_MODELS")=="1"||snapshot||key is "ks_simple" or "ks_full" or "cuff_arm" or "cuff_wrist" or "R_R" or "ph4" or "mynard" or "regazzoni"){
                    var dir=Path.Combine(root,"sample-"+key);
                    var result=await Task.Run(()=>ZeroSolver.Run(cfg,restored.Export(),dir,default));
                    Check(result.Traces.Count>0,"missing results");
                    CheckZeroSummary(key,cfg,snapshot,JsonNode.Parse(File.ReadAllBytes(Path.Combine(dir,"summary.json")))!.AsObject());
                    if(key=="cuff_arm"){
                        LoadGraph(restored,null);FitLater();await capture((FrameworkElement)Content,"cuff-canvas");
                        Check(result.Traces.Any(t=>t.Name=="cuff_mmhg"),"missing cuff pressure");
                    }
                }
            }catch(Exception ex){errors.Add(key+" "+ex.Message);}
        }
        File.WriteAllLines(Path.Combine(root,"imports.txt"),errors);
        Check(ZeroModels.Examples.Count>=26&&errors.Count==0,string.Join("; ",errors));
        LoadNativeExample();Editor.SelectAll();
        SelectionAction("copy");SelectionAction("paste");
        Check(graph.Nodes.Count==12&&graph.Edges.Count==12,"clipboard subgraph copy "+Status.Text);
        NavigateHistory(false);Check(graph.Nodes.Count==6&&graph.Edges.Count==6,"clipboard undo");
        LoadTreeSample("Tree55");Editor.SelectAll();SelectionAction("copy");SelectionAction("paste");
        Check(graph.Nodes.Count==2,"tree copy "+Status.Text);NavigateHistory(false);
        var tree55=TreeSample("Tree55");
        var block=tree55.Nodes.Single(n=>n.IsTree);
        var vessels=TreeModel.Vessels(block.Parameters);
        var ports=TreeModel.Ports(vessels);
        var branch=new TreeWindow(this,tree55,block);
        branch.Show();branch.Branch(ports.First(p=>!p.Inlet),3,5);
        var branched=branch.Snapshot();
        Check(TreeModel.Ports(TreeModel.Vessels(branched)).Count==ports.Count+6,"N/M topology");
        branch.Close();
        var v=vessels.First(x=>ports.All(p=>p.Label!=x!["label"]!.ToString()))!;
        var lesion=new TreeWindow(this,tree55,block,v["label"]!.ToString());
        lesion.Show();
        var shape=new LumenWindow(lesion,v.AsObject(),true);
        shape.Show();shape.SetChange(-.5);shape.Export(Path.Combine(root,"lumen.stl"));
        await capture((FrameworkElement)shape.Content,"lumen");shape.Close();
        lesion.Split(LumenWindow.Shape(.01,.009,.5,.4,-.45,2));
        var split=lesion.Snapshot();Check(TreeModel.Vessels(split).Count==64,"spline expansion");
        lesion.Close();
        var waveHome=Path.Combine(root,"waves");
        var waveKey="check-"+Guid.NewGuid().ToString("N");
        var wave=new{unit="Pa",text="0,10000\n1,10000",method="linear",harmonics=1};
        await DesktopWorker.Run("waves",new{action="save",name=waveKey,wave},waveHome,default);
        var loaded=await DesktopWorker.Run("waves",new{action="get",name=waveKey},waveHome,default);
        Check(loaded["wave"]!["text"]!.ToString()==wave.text,"wave library");
        await DesktopWorker.Run("waves",new{action="delete",name=waveKey},waveHome,default);
        var solved=await Task.Run(()=>Solve(tree55,Path.Combine(root,"tree55"),default));
        foreach(var id in new[]{"wave-beat","wave-track","fit","lesion","wave","zero-arm","one-wrist","branch","heart-loss"}){
            var panel=new ModuleDialog(this,id,tree55,solved);
            panel.Show();
            if(id=="wave")panel.SelectProbes();
            await panel.Execute(Path.Combine(root,"task-"+id));
            Check(panel.View.Items.Count>0,"empty analysis "+id);
            if(id is "wave-beat" or "zero-arm" or "fit")await capture((FrameworkElement)panel.Content,"analysis-"+id);
            if(id=="wave-beat"){
                var table=new ResultTable(panel,Path.Combine(root,"task-"+id));
                table.Show();await capture((FrameworkElement)table.Content,"data-table");table.Close();
            }
            panel.Close();
        }
        var model=ZeroSolver.Example();model.Zero=new(160,2,4);
        model.Solver="zero";
        var source=model.Export();
        Check(Graph.Restore(source).Solver=="zero","manual solver persistence");
        var fields=Fields(model);
        var resistance=fields.Single(f=>f.Owner=="SYS"&&f.Key=="R");
        var tree=TreeSample("Tree55");
        Check(Fields(tree).Any(f=>f.Owner.Contains(".out")&&f.Key=="Rd"),"tree load field");
        Check(Fields(tree).Any(f=>f.Owner.Contains("AscendingAorta")&&f.Key=="L"),"vessel field");
        var joint=JointExample("avWK");
        Check(Fields(joint).Any(f=>f.Owner.Contains("Bed")),"paired WK field");
        var baseline=await Task.Run(()=>Solve(model,Path.Combine(root,"base"),default));
        var altered=With(source,[resistance],[1.1]);
        var truth=await Task.Run(()=>Solve(altered,Path.Combine(root,"truth"),default));
        var channel=truth.Traces.Where(t=>t.Unit=="Pa").MaxBy(t=>Math.Abs(t.Y.Average()-baseline.Traces.Single(b=>b.Name==t.Name).Y.Average()))!;
        var target=Target.Create(channel,"均值",1,10000,"0",true);
        target=target with{Values=target.Observe(truth)};
        var signal=Target.Create(channel,"波形",2,10000,"",false);
        signal=signal with{Values=signal.Observe(truth)};
        foreach(var mode in new[]{"sensitivity","inverse","morris","sobol"}){
            var report=await Task.Run(()=>Compute(source,baseline,[resistance],mode=="inverse"?[target,signal]:[signal],
                mode,"gauss_newton",24,4,23,4,.002,Path.Combine(root,mode),_=>{},default));
            Check(report["native_evaluations"]!.GetValue<int>()>0,"no candidate solves");
            if(mode=="inverse")Check(Math.Abs(report["final_parameters"]![0]!.GetValue<double>()-1.1)<.005,"inverse failed to recover R");
        }
        Check(source.SequenceEqual(model.Export()),"study changed source");
        var window=new StudyWindow(this,model,true);
        window.Show();
        for(int i=0;i<400&&!window.Run.IsEnabled;i++)await Task.Delay(50);
        Check(window.Channel.Items.Count>0,"WPF baseline "+window.Status.Text);
        await capture((FrameworkElement)window.Content,"study");window.Close();
    }
}
