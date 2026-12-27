using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;

public partial class MainWindow
{
    internal async Task CheckRegulation(string folder)
    {
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请使用新的调节测试目录");
        Directory.CreateDirectory(folder);
        draftFolder=Path.Combine(folder,"recovery");
        var log=Path.Combine(folder,"checks.txt");
        void Done(string message)=>File.AppendAllText(log,message+Environment.NewLine);
        Task Shot(FrameworkElement content,string name)=>CaptureWorkflow(content,folder,name);
        void Reject(Action action,string reason){
            try{action();}catch(InvalidDataException){return;}
            throw new InvalidDataException("缺少校验 "+reason);
        }
        JsonObject Params(JsonObject p,string key)=>TreeModel.States(p)[key]["load"]!["params"]!.AsObject();
        JsonObject Wave(JsonObject input,int id)=>input["waves"]!.AsArray().Single(w=>w!["node"]!.GetValue<int>()==id)!.AsObject();
        var token=CancellationToken.None;
        var demo=TreeSample("RegulatedOutlets");
        var bytes=demo.Export();
        string input=Path.Combine(folder,"双出口末梢调节.eon");
        File.WriteAllBytes(input,bytes);
        var reloaded=Graph.Load(input);
        reloaded.Export(true);
        LoadGraph(reloaded,null);
        var tree=graph.Nodes.Single();
        var original=graph.Export();
        var editor=new TreeWindow(this,graph,tree,"n3");
        editor.Show();
        try{
            var panel=editor.Regulation!;
            Check(panel.Toggle.IsChecked==true&&panel.Clock.Text.Contains("每 3 拍")&&panel.Clock.Text.Contains("2.4 s"),"auto interval T=0.8");
            Check(panel.Inputs["referenceFlow"].Text=="0.75","mL/s conversion");
            await Shot((FrameworkElement)editor.Content,"outlet-rcr");
            editor.HeartRate.Text="0";Reject(()=>editor.Snapshot(),"invalid heart rate");
            panel.Inputs["tau"].Text="23.5";
            editor.HeartRate.Text="75";
            Check(panel.Error==null&&OutletRegulation.Read(Params(editor.Snapshot(),"DistalWK.out")).Tau==23.5,"edit during interval error");
            panel.Inputs["tau"].Text="24";
            editor.HeartRate.Text="120";Check(panel.Clock.Text.Contains("每 4 拍")&&panel.Clock.Text.Contains("0.5 s"),"live heart rate");
            editor.HeartRate.Text="75";
            foreach(var (key,text) in new[]{("tau","0"),("updateCycles","3.5"),("gain","0.55"),("referenceFlow","-1"),("radiusTolerance","1")}){
                var field=panel.Inputs[key];string previous=field.Text;
                field.Text=text;
                Reject(()=>editor.Snapshot(),key);
                editor.OutletPicker!.SelectedValue="RC";
                Check(editor.OutletPicker.SelectedValue?.ToString()=="RCR"&&editor.Regulation==panel,"invalid edit changed load");
                field.Text=previous;
            }
            panel.Inputs["tau"].Text="300";
            Check(panel.Clock.Text.Contains("每 37 拍")&&panel.Clock.Text.Contains("29.6 s"),"slow interval");
            panel.Inputs["updateCycles"].Text="2";
            panel.Inputs["referenceFlow"].Text="2.25";
            panel.Pulse.IsChecked=false;
            panel.Toggle.IsChecked=false;
            var draft=editor.Snapshot();
            var closed=OutletRegulation.Read(Params(draft,"DistalWK.out"));
            Check(!closed.Enabled&&closed.Tau==300&&closed.UpdateCycles==2&&!closed.Pulsatility&&
                Math.Abs(closed.ReferenceFlow-2.25e-6)<1e-20,"toggle preserves parameters");
            Check(OutletRegulation.Active(Params(draft,"DistalTree.out")),"neighbour modified");
            panel.Toggle.IsChecked=true;
            Check(OutletRegulation.Active(Params(editor.Snapshot(),"DistalWK.out")),"reactivation");
        }finally{editor.Close();}
        Check(graph.Export().SequenceEqual(original),"cancel changed project");
        var states=TreeModel.States(tree.Parameters);
        var source=states["DistalWK.out"];var target=states["DistalTree.out"];
        var kept=TreeWindow.CopyBoundary(source,target,false);
        var copied=TreeWindow.CopyBoundary(source,target,true);
        Check(TreeModel.Value(kept["load"]!["params"]!["regulation"]!["tau"])==40&&
              TreeModel.Value(copied["load"]!["params"]!["regulation"]!["tau"])==24,"bulk copy policy");
        copied["load"]!["params"]!["regulation"]!["tau"]=10d;
        Check(TreeModel.Value(source["load"]!["params"]!["regulation"]!["tau"])==24,"bulk alias");
        Done("Per-port clocks, units, invalid input, cancel, off/on, bulk copy OK");
        var treeEditor=new TreeWindow(this,graph,tree,"n4");treeEditor.Show();
        try{
            var port=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).Single(p=>p.Name=="n4");
            var detail=treeEditor.LoadEditor(port)!;detail.Show();
            try{
                Check(detail.Regulation.Clock.Text.Contains("手动每 4 拍"),"manual interval");
                await Shot((FrameworkElement)detail.Content,"outlet-small-tree");
                detail.Regulation.Inputs["tau"].Text="-2";
                Check(!detail.Apply.IsEnabled,"invalid tau in detail");
                detail.Regulation.Inputs["tau"].Text="44";
                Check(detail.Apply.IsEnabled,"detail edit");
                treeEditor.ApplyLoad(port,detail);
                treeEditor.HeartRate.Text="120";
                ApplyTree(tree,treeEditor.Snapshot(),treeEditor.EditedHeartRate);
            }finally{detail.Close();}
        }finally{treeEditor.Close();}
        Check(OutletRegulation.Read(Params(graph.Nodes.Single().Parameters,"DistalTree.out")).Tau==44,"apply");
        Check(BoundaryPorts.Period(graph)==.5,"apply heart rate");
        NavigateHistory(false);
        Check(BoundaryPorts.Period(graph)==.8,"undo heart rate");
        Check(OutletRegulation.Read(Params(graph.Nodes.Single().Parameters,"DistalTree.out")).Tau==40,"undo");
        var fast=Graph.Restore(original);fast.Settings["hr"]=120d;
        Check(OutletRegulation.Read(Wave(TreeRun.Compile(fast),3)["params"]!.AsObject()).Interval(BoundaryPorts.Period(fast))==4,"heart rate");
        var longTrial=Graph.Restore(original);
        TreeModel.Trial(longTrial.Nodes.Single().Parameters)["duration"]=1800d;
        Check(Wave(TreeRun.Compile(longTrial),1)["repeat"]?.GetValue<bool>()==true,"compact wave");
        var malformed=Graph.Restore(original);
        Params(malformed.Nodes.Single().Parameters,"DistalTree.out")["regulation"]!["tau"]=-1;
        Reject(()=>TreeRun.Compile(malformed),"negative tau");
        Reject(()=>MixedDrivers.Compile(Graph.Restore(original)),"unsupported 0D lowering");
        Done("Small-tree dialog, apply, undo, HR change, long waveform and unsupported solver safeguards OK");

        var linked=TreeSample("ADAN77");
        var owner=linked.Nodes.Single(n=>n.IsTree);
        var port38=TreeModel.Ports(TreeModel.Vessels(owner.Parameters)).Single(p=>p.Name=="n38");
        var before=Params(owner.Parameters,port38.Key).DeepClone();
        var external=new TreeWindow(this,linked,owner,"n38");external.Show();
        try{
            Check(external.Regulation?.Toggle.IsChecked==false,"legacy linked outlet");
            external.Regulation!.Toggle.IsChecked=true;
            external.Regulation.Inputs["tau"].Text="81";
            owner.Parameters=external.Snapshot();
        }finally{external.Close();}
        var linkedBody=TreeRun.Compile(Graph.Restore(linked.Export()));
        Check(OutletRegulation.Read(Wave(linkedBody,38)["params"]!.AsObject()).Tau==81,"linked RCR");
        linked.Edges.Clear();
        Check(JsonNode.DeepEquals(before,TreeRun.Resolve(linked,owner,port38,TreeModel.States(owner.Parameters)[port38.Key]).State!["load"]!["params"]),"linked fallback");
        Done("External RCR persisted and disconnected without changing the original boundary");

        var single=new Graph{Settings=new(){["duration_s"]=3.2,["hr"]=75d,["rho"]=1055d,["mu"]=.0049,["cfl"]=.5}};
        var inlet=new Block("Source","BC_flow",new Point(10,40),new BoundarySignal("mL/s","linear",1,"",1.1).Encode());
        var tube=new Block("Artery","Vessel1D",new Point(230,40),new JsonObject{
            ["L"]=.1,["M"]=8,["Pd"]=10000d,["R0"]=.002,["h0"]=.0002,["E"]=500000d});
        var terminal=new Block("Outlet",TerminalBoundary.Kind,new Point(450,40));
        single.Nodes.Add(inlet);single.Nodes.Add(tube);single.Nodes.Add(terminal);
        Reject(()=>BoundaryPorts.Check(single,tube.Left,terminal.Left),"terminal attached to vessel inlet");
        BoundaryPorts.Check(single,tube.Right!,terminal.Left);
        single.Edges.Add(new(inlet.Output,tube.Left));single.Edges.Add(new(tube.Right!,terminal.Left));
        Reject(()=>BoundaryPorts.Check(single,tube.Right!,terminal.Left),"duplicate terminal");
        var module=new TerminalBoundary(this,single,terminal);module.Show();
        try{
            Check(module.Picker.Items.Count==6&&module.Regulation.Toggle.IsChecked==false,"new canvas terminal defaults");
            module.Regulation.Toggle.IsChecked=true;
            module.Regulation.Inputs["tau"].Text="24";
            module.Regulation.Inputs["referenceFlow"].Text="0.75";
            module.Picker.SelectedValue="singleTree";
            module.Picker.SelectedValue="RCRL";
            Check(module.Regulation.Clock.Text.Contains("每 3 拍"),"load switch lost clock");
            await Shot((FrameworkElement)module.Content,"outlet-module");
            terminal.Parameters=module.Values.DeepClone().AsObject();
        }finally{module.Close();}
        terminal.Parameters["params"]!["Pout"]=9000d;
        var standalone=Graph.Restore(single.Export());
        standalone.Export(true);
        Check(TreeRun.Standalone(standalone),"wrong standalone solver");
        LoadGraph(standalone,null);
        Tree.SelectedItem=standalone.Nodes.Single(n=>n.Kind==TerminalBoundary.Kind);
        await Shot((FrameworkElement)Content,"outlet-canvas");
        var externalConfig=TreeRun.Compile(standalone);
        var standaloneInput=standalone.Export();
        File.WriteAllBytes(Path.Combine(folder,"单段血管和四元负载.eon"),standaloneInput);
        var standaloneOutput=await Task.Run(()=>TreeRun.Run(externalConfig,standaloneInput,Path.Combine(folder,"terminal"),token));
        Check(standaloneOutput.Traces.Single(t=>t.Name=="Artery.out_updates").Y[^1]==1,"standalone outlet update");
        var study=CanvasStudy.Fields(standalone).Single(f=>f.Owner=="Outlet/regulation"&&f.Key=="tau");
        var point=Graph.Restore(standaloneInput);
        study.Set(point,25);
        Check(OutletRegulation.Read(Wave(TreeRun.Compile(point),2)["params"]!.AsObject()).Tau==25,"study terminal");
        Check(OutletRegulation.Read(Wave(externalConfig,2)["params"]!.AsObject()).Tau==24,"study alias");
        Done(standaloneOutput.Status);
        var withTree=RegulationExample.Create();
        var clip=new Block("Load",TerminalBoundary.Kind,new Point(430,40));
        withTree.Nodes.Add(clip);
        withTree.Edges.Add(new(withTree.Nodes[0].Terminals.Single(t=>t.Name=="n3"),clip.Left));
        Check(!OutletRegulation.Active(Wave(TreeRun.Compile(Graph.Restore(withTree.Export())),3)["params"]),"external load did not override internal regulation");
        withTree.Delete(clip);
        Check(OutletRegulation.Active(Wave(TreeRun.Compile(withTree),3)["params"]),"local fallback not restored");
        Done("Canvas outlet, independent vessel, parameter study and external override OK");

        var pair=JointNetwork.PairExample("pairedMultiWK");
        var bed=pair.Nodes.Single(n=>JointNetwork.Pair(n.Kind));
        var pairEditor=LoadDialog.ForPair(this,pair,bed);pairEditor.Show();
        try{
            pairEditor.Regulation.Toggle.IsChecked=true;
            pairEditor.Regulation.Inputs["tau"].Text="8";
            pairEditor.Regulation.Inputs["referenceFlow"].Text="0.2";
            Check(pairEditor.Apply.IsEnabled,"paired WK switch");
            bed.Parameters=pairEditor.Values.DeepClone().AsObject();
            await Shot((FrameworkElement)pairEditor.Content,"outlet-paired");
        }finally{pairEditor.Close();}
        var pairSaved=Graph.Restore(pair.Export());
        var pairBody=TreeRun.Compile(pairSaved);
        Check(pairBody["waves"]!.AsArray().Count(w=>OutletRegulation.Active(w!["params"]))==1,"paired counted twice");
        var secondDir=Path.Combine(folder,"paired");
        var paired=await Task.Run(()=>TreeRun.Run(pairBody,pairSaved.Export(),secondDir,token));
        Check(paired.Traces.Single(t=>t.Name.EndsWith("_updates")).Y[^1]==1,"paired updates");
        Check(paired.Traces.Any(t=>t.Name=="Arterial.n2_Rdc"),"joint labels");
        Done(paired.Status);

        LoadGraph(Graph.Load(input),null);
        var body=TreeRun.Compile(graph);
        var dir=Path.Combine(folder,"trial");
        var snapshot=graph.Export();
        var result=await Task.Run(()=>TreeRun.Run(body,snapshot,dir,token));
        RunArchive.CompleteLocal(dir,"1D","双出口末梢调节",result,token);
        var reopened=RunArchive.Replay(RunArchive.Describe(dir),token);
        var read3=reopened.Traces.Single(t=>t.Name=="n3_updates");
        var read4=reopened.Traces.Single(t=>t.Name=="n4_updates");
        Check(read3.Y.SequenceEqual(new double[]{0,0,0,1,1,1,2,2,2,3,3}),"3 beat schedule");
        Check(read4.Y.SequenceEqual(new double[]{0,0,0,0,1,1,1,1,2,2,2}),"4 beat schedule");
        Check(read3.X.SequenceEqual(read4.X)&&read3.X[^1]==8,"exact heartbeat grid");
        Check(result.Traces.Zip(reopened.Traces).All(t=>t.First.Y.SequenceEqual(t.Second.Y)),"replay");
        var package=Path.Combine(folder,"双出口结果.zip");
        ResultPackage.Write(dir,package,token);
        var imported=ResultPackage.Read(package,Path.Combine(folder,"imported"),token);
        Check(imported.Output.Traces.Single(t=>t.Name=="n4_Rdc").Y.SequenceEqual(reopened.Traces.Single(t=>t.Name=="n4_Rdc").Y),"package import");
        string feedback=Path.Combine(dir,"regulation.csv");
        var data=File.ReadAllBytes(feedback);
        File.AppendAllText(feedback,"0\n");
        try{Reject(()=>RunArchive.Replay(RunArchive.Describe(dir),token),"tampered feedback");}
        finally{File.WriteAllBytes(feedback,data);}
        DisplayResult(reopened,dir,false,true);
        Channels.SelectedItem=reopened.Traces.Single(t=>t.Name=="n3_Rdc");
        Practical.IsChecked=true;
        Check(VisibleCurves().Single().Unit=="mmHg·s/mL","practical unit conversion");
        Comparison.SelectedItem=reopened.Traces.Single(t=>t.Name=="n4_Rdc");
        Overlay(this,new RoutedEventArgs());
        Check(VisibleCurves().Length==2,"Rdc overlay");
        await Shot((FrameworkElement)Content,"regulation-results");
        var held=FullResolution(Chart,FigureData.Snapshot(Chart.Plot)!);
        Check(held.Curves.All(c=>c.Hold&&c.X.Length==11),"detached step data");
        NativeFigure.Open(this,held);
        var figure=OwnedWindows.OfType<NativeFigure>().Single();
        try{
            Check(figure.View.Plot.GetPlottables<ScottPlot.Plottables.Scatter>().All(
                s=>s.ConnectStyle==ScottPlot.ConnectStyle.StepHorizontal),"figure step style");
        }finally{figure.Close();}
        var measure=new MeasureDialog(VisibleCurves(),false,reopened.Status){Owner=this};
        measure.Show();
        try{
            Check(measure.Plot.Plot.GetPlottables<ScottPlot.Plottables.Scatter>().Single().ConnectStyle==
                ScottPlot.ConnectStyle.StepHorizontal,"measurement step style");
        }finally{measure.Close();}
        Done("Step transitions retained in plot and measurement windows");
        Done(reopened.Status);
        Done("Independent schedules, archive replay, result package, tamper detection, unit conversion and chart overlay OK");
        File.WriteAllText(Path.Combine(folder,"passed.txt"),"regulation passed");
    }
}
