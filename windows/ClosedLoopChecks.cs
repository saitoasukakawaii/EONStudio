using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace EONStudio;

public partial class MainWindow
{
    internal async Task CheckClosedLoop(string folder)
    {
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请使用新的闭环检查目录");
        Directory.CreateDirectory(folder);
        draftFolder=Path.Combine(folder,"recovery");
        string FileOf(string name)=>Path.Combine(folder,name);
        void Done(string text)=>File.AppendAllText(FileOf("checks.txt"),text+Environment.NewLine);
        Task Shot(FrameworkElement content,string name)=>CaptureWorkflow(content,folder,name);
        LoadJoint("heartRegulated");FitLater();
        Check(graph.Route=="mixed","heart route");
        var control=JointExample("heartControl");
        var saved=graph.Export();
        Project.Save(FileOf("四腔心脏闭环-开启调节.eon"),saved);
        Project.Save(FileOf("四腔心脏闭环-关闭对照.eon"),control.Export());
        var on=MixedDrivers.Compile(Graph.Load(FileOf("四腔心脏闭环-开启调节.eon")));
        var off=MixedDrivers.Compile(Graph.Load(FileOf("四腔心脏闭环-关闭对照.eon")));
        Check(on.Model.SequenceEqual(off.Model)&&on.Regulation.Count==2&&off.Regulation.Count==0&&
              on.Drivers.Count==0&&off.Drivers.Count==0&&saved.SequenceEqual(graph.Export()),"matched hydraulics");
        var wk=graph.Nodes.Single(n=>n.Id=="WK");
        Tree.SelectedItem=wk;
        await Shot((FrameworkElement)Content,"closed-loop-canvas");
        var edit=LoadDialog.ForPair(this,graph,wk);
        edit.Show();
        try{
            Check(edit.Regulation.Clock.Text.Contains("自动每 6 拍"),"coupled HR");
            await Shot((FrameworkElement)edit.Content,"closed-loop-settings");
            edit.Regulation.Inputs["tau"].Text="32";
            Check(edit.Regulation.Clock.Text.Contains("自动每 4 拍"),"changed HR/interval");
            edit.Regulation.Toggle.IsChecked=false;
            ApplyBoundary(wk,edit.Values);
        }finally{edit.Close();}
        Check(MixedDrivers.Compile(graph).Regulation.Single()!["name"]!.ToString()=="Tree","individual off");
        NavigateHistory(false);
        Check(MixedDrivers.Compile(graph).Regulation.Count==2,"undo");
        Done("Editor, save, reopen, independent switch, undo and identical hydraulic inputs OK");

        async Task<Result> Solve(MixedPlan plan,string name){
            var dir=FileOf(name);
            var result=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,plan,dir,false,(_,_)=>{},default))
                ??throw new InvalidDataException("Missing result");
            var replay=await Task.Run(()=>RunArchive.Open(dir,default));
            Check(result.Status==replay.Status&&result.Traces.Count==replay.Traces.Count&&result.Traces.Zip(replay.Traces)
                .All(p=>p.First.Name==p.Second.Name&&p.First.X.SequenceEqual(p.Second.X)&&p.First.Y.SequenceEqual(p.Second.Y)),"replay "+name);
            Done(name+" "+result.Status);
            return replay;
        }
        var activeRun=await Solve(on,"Regulated");
        var study=await Task.Run(()=>RunControl(RuntimeFiles.Bundled,FileOf("Regulated"),FileOf("Control"),(_,_)=>{},default));
        var baseline=await Task.Run(()=>RunArchive.Open(FileOf("Control"),default));
        Check(study.Count==40&&study.Updates==11&&study.Rows.Single(t=>t.Name=="WK · 净流量").Difference>2&&
              study.Rows.Single(t=>t.Name=="Tree · 净流量").Difference< -1&&study.ControlBudget<1e-4&&study.ActiveBudget<1e-4,"paired control");
        study.Export(FileOf("逐拍对照.csv"));
        var valve=study.Rows.Single(t=>t.Name=="AV · 流量");
        Check(valve.Method=="native_0d_flux"&&Math.Abs(valve.Control*study.Period-65.902)<.02&&
              Math.Abs(valve.Active*study.Period-66.603)<.02,"valve stroke volumes");
        var compare=new RegulationCompareDialog(this,study);
        compare.Show();
        try{
            compare.Signals.SelectedItem=study.Rows.Single(r=>r.Name=="Root · 压力");
            await Shot((FrameworkElement)compare.Content,"paired-root");
            compare.Signals.SelectedItem=study.Rows.Single(r=>r.Name=="WK · 净流量");
            await Shot((FrameworkElement)compare.Content,"paired-wk");
            compare.Signals.SelectedItem=valve;
            compare.Signals.ScrollIntoView(valve);
            await Shot((FrameworkElement)compare.Content,"paired-av");
        }finally{compare.Close();}
        Done("Full-duration passive control, matched beat integrals, overlay and CSV OK");
        Trace Signal(string name)=>activeRun.Traces.Single(t=>t.Name==name);
        Check(!baseline.Traces.Any(t=>t.Hold)&&Signal("WK_updates").Y[^1]==6&&Signal("Tree_updates").Y[^1]==5,"schedules");
        Check(Signal("WK_Rdc").Y[^1]<Signal("WK_Rdc").Y[0]&&Signal("Tree_Rdc").Y[^1]>Signal("Tree_Rdc").Y[0],"DC response");
        Check(Signal("Tree_beat_q").X.Length==40&&Signal("WK_beat_p").X[^1]==32,"signed means");
        foreach(var t in baseline.Traces){
            var paired=Signal(t.Name);
            Check(t.X.SequenceEqual(paired.X)&&t.Y.TakeWhile((y,i)=>t.X[i]<=4.8).SequenceEqual(
                paired.Y.TakeWhile((y,i)=>paired.X[i]<=4.8)),"pre-refresh identity "+t.Name);
        }
        Check(Signal("d0_0d_Root_p").Y.TakeLast(200).Average()<baseline.Traces.Single(t=>t.Name=="d0_0d_Root_p").Y.TakeLast(200).Average(),"root pressure change");
        Check(Signal("d0_0d_AV_q").Y.Max()>0&&Signal("d0_0d_LV_v").Y.Min()>0,"cardiac state channels");
        Done("Matched before the first switch, signed outlet flows, heart channels and independent schedules OK");
        DisplayResult(activeRun,FileOf("Regulated"),false);
        Check(FeedbackCompare.Visibility==Visibility.Visible,"control action");
        Practical.IsChecked=true;
        foreach(var (key,name,lo,hi) in new[]{("d0_0d_Root_p","root-pressure",70d,115d),("d2_bed_arterial_in","wk-flow",-20d,155d)}){
            Channels.SelectedItem=Signal(key);
            CompareWith(baseline,"Control");
            Check(VisibleCurves().Length==2,"matched overlay "+name);
            Chart.Plot.Axes.SetLimits(30.4,32,lo,hi);Chart.Refresh();
            await Shot((FrameworkElement)Content,"closed-loop-"+name);
            Waveforms.Export(FileOf(name+".csv"),false,VisibleCurves(),default);
        }
        Channels.SelectedItem=Signal("WK_Rdc");
        Comparison.SelectedItem=Signal("Tree_Rdc");Overlay(this,new RoutedEventArgs());
        Check(VisibleCurves().All(t=>t.Hold)&&VisibleCurves().Length==2,"DC overlay");
        await Shot((FrameworkElement)Content,"closed-loop-impedance");
        await Task.Run(()=>{
            foreach(var key in new[]{"Control","Regulated"}){
                var zip=FileOf(key+".zip");
                ResultPackage.Write(FileOf(key),zip,default);
                var copy=ResultPackage.Read(zip,FileOf("Imported"+key),default);
                Check(copy.Snapshot.Route=="mixed"&&copy.Output.Traces.Any(t=>t.Hold)==(key=="Regulated"),"package "+key);
            }
        });
        Done("Matched overlays and both verified result package imports OK");
        var periodic=JointExample("heartRegulated");
        periodic.Settings["periodic"]=new JsonObject{["phases"]=40,["max_cycles"]=9,["consecutive"]=1,
            ["pressure_abs_pa"]=1e7,["flow_abs_m3_s"]=1d,["volume_abs_m3"]=1d,["area_abs_m2"]=1d};
        var full=await Solve(MixedDrivers.Compile(periodic),"Periodic");
        Check(full.Audit is {FullDuration:true,Converged:true}&&full.Audit.Rows.Count==9&&full.Audit.Rows[^1].Stable==8,"no early stop");
        var pStudy=await Task.Run(()=>RunControl(RuntimeFiles.Bundled,FileOf("Periodic"),FileOf("PeriodicControl"),(_,_)=>{},default));
        Check(pStudy.Count==9&&pStudy.Rows.Count==24&&pStudy.Periodic&&pStudy.Updates==2&&
              pStudy.Rows.Single(t=>t.Name=="AV · 流量").On.Means.Length==9,"periodic control");
        var profiles=await Task.Run(()=>RunArchive.LoadProfiles(FileOf("Periodic"),default));
        Check(profiles.Times.Length==40&&profiles.Vessels.Length==5,"periodic profiles with absolute channels");
        Waveforms.Export(FileOf("periodic-beats.csv"),true,[full.Traces.Single(t=>t.Name=="Tree_beat_q")],default);
        Check(File.ReadLines(FileOf("periodic-beats.csv")).First().StartsWith("time_s,"),"absolute x axis");
        Done("9 full beats despite stability from beat 2, periodic controls, phase profiles and elapsed-time exports OK");
        Graph Unloaded(){
            var g=JointExample("heartControl");
            g.Settings["duration_s"]=2.4;
            foreach(string name in new[]{"WK","VenaWK","DrainWK"})g.Delete(g.Nodes.Single(n=>n.Id==name));
            return g;
        }
        var linked=Unloaded();
        var artery=linked.Nodes.Single(n=>n.Id=="Arterial");
        var load=new Block("SysBed","RCR",new Point(1480,67),
            new JsonObject{["Rp"]=.13,["Rd"]=1.93,["C"]=.31,["Vinit"]=24.5,["V0"]=0d,["Pext"]=0d});
        linked.Nodes.Add(load);
        linked.Edges.Add(new(artery.Terminals.Single(t=>t.Name=="n3"),load.Left));
        linked.Edges.Add(new(load.Right!,linked.Nodes.Single(n=>n.Id=="Cava").Left));
        var treeEditor=new TreeWindow(this,linked,artery,"n3");treeEditor.Show();
        try{
            Check(treeEditor.HeartRate.IsReadOnly&&treeEditor.Regulation!=null,"external RCR editor");
            var box=treeEditor.Regulation!;
            box.Toggle.IsChecked=true;
            box.Inputs["tau"].Text="8";box.Inputs["referenceFlow"].Text="26";
            Check(box.Clock.Text.Contains("自动每 1 拍"),"dynamic clock");
            artery.Parameters=treeEditor.Snapshot();
            await Shot((FrameworkElement)treeEditor.Content,"closed-loop-rcr");
        }finally{treeEditor.Close();}
        var branchPlan=MixedDrivers.Compile(Graph.Restore(linked.Export()));
        Check(branchPlan.Regulation.Single()!["name"]!.ToString()=="SysBed","branch binding");
        var linkedRun=await Solve(branchPlan,"Branch");
        Check(linkedRun.Traces.Single(t=>t.Name=="SysBed_updates").Y[^1]==3,"direct RCR updates");
        var branchStudy=await Task.Run(()=>RunControl(RuntimeFiles.Bundled,FileOf("Branch"),FileOf("BranchControl"),(_,_)=>{},default));
        Check(branchStudy.Rows.Single(t=>t.Name=="SysBed · 净流量").Difference>0,"direct RCR comparison");
        var single=Unloaded();
        var a1=single.Nodes.Single(n=>n.Id=="Arterial");
        foreach(string kind in new[]{"R","RC","RCR","RCRL","multiWK","singleTree"}){
            var block=TerminalBoundary.Create(kind);
            block["params"]!["regulation"]=new OutletRegulation(true,8,1,.15,3e-6,false).Encode();
            TreeModel.States(a1.Parameters)["branch3.out"]["load"]=block;
            var lowered=MixedDrivers.Compile(Graph.Restore(single.Export()));
            Check(lowered.Regulation.Single()!["label"]!.ToString()=="Arterial.n3","internal "+kind);
            if(kind=="singleTree"){
                var result=await Solve(lowered,"SingleInternal");
                Check(result.Traces.Single(t=>t.Name=="Arterial.n3_updates").Y[^1]==3,"internal tree updates");
            }
        }
        var terminal=new Block("Distal","BC_terminal",new Point(1480,67),TerminalBoundary.Create("RCRL"));
        single.Nodes.Add(terminal);
        single.Edges.Add(new(a1.Terminals.Single(p=>p.Name=="n3"),terminal.Left));
        terminal.Parameters["params"]!["regulation"]=new OutletRegulation(true,8,1,.15,3e-6,false).Encode();
        var external=MixedDrivers.Compile(Graph.Restore(single.Export()));
        Check(external.Regulation.Single()!["name"]!.ToString()=="Distal","external overrides internal");
        var terminalRun=await Solve(external,"SingleExternal");
        Check(terminalRun.Traces.Single(t=>t.Name=="Distal_updates").Y[^1]==3,"external RCRL updates");
        Done("Direct RCR and downstream storage, all six internal loads, external RCRL precedence, signed comparison OK");
        var adaptive=JointExample("heartRegulated");adaptive.Settings["duration_s"]=2.4;
        adaptive.Settings["adaptive"]=new JsonObject{["pressure_abs_pa"]=250d,["volume_abs_m3"]=5e-8,["relative"]=.02};
        foreach(var n in adaptive.Nodes.Where(n=>JointNetwork.Pair(n.Kind)))n.Parameters["regulation"]!["updateCycles"]=1;
        var adapted=await Solve(MixedDrivers.Compile(adaptive),"Adaptive");
        Check(adapted.Steps!=null&&adapted.Traces.Single(t=>t.Name=="Tree_updates").Y[^1]==3,"adaptive updates");
        var aStudy=await Task.Run(()=>RunControl(RuntimeFiles.Bundled,FileOf("Adaptive"),FileOf("AdaptiveControl"),(_,_)=>{},default));
        Check(aStudy.Count==3&&aStudy.ActiveBudget<1e-4,"adaptive control and storage");
        Done("Adaptive step-doubling and independent observation clocks OK");
        foreach(var table in new[]{"regulation.csv","regulation_hemodynamics.csv","regulation_cardiac.csv","lumped.csv"}){
            var target=Path.Combine(folder,"ImportedRegulated","output",table);
            long length=new FileInfo(target).Length;
            File.AppendAllText(target,"0\n");
            bool rejected=false;
            try{RunArchive.Open(FileOf("ImportedRegulated"),default);}
            catch(InvalidDataException){rejected=true;}
            finally{using var f=File.OpenWrite(target);f.SetLength(length);}
            Check(rejected,"unsigned "+table);
        }
        Done("Replayed packages reject modified beat logs, sampled heart channels and feedback state");
        var slow=JointExample("heartSlow");
        var every=JointExample("heartEvery");
        var automatic=MixedDrivers.Compile(slow);
        var frequent=MixedDrivers.Compile(every);
        Check(automatic.Model.SequenceEqual(frequent.Model)&&automatic.Regulation.Count==2&&
            automatic.Regulation.All(r=>OutletRegulation.Read(r!.AsObject(),"parameters").Interval(.8)==37)&&
            frequent.Regulation.All(r=>OutletRegulation.Read(r!.AsObject(),"parameters").Interval(.8)==1),"long schedules");
        Project.Save(FileOf("慢调节-480拍-自动间隔.eon"),slow.Export());
        Project.Save(FileOf("慢调节-480拍-每拍检查.eon"),every.Export());
        if(Environment.GetEnvironmentVariable("EON_CHECK_LONG_HEART")=="1"){
            var longRun=await Solve(automatic,"SlowAuto");
            var longStudy=await Task.Run(()=>RunControl(RuntimeFiles.Bundled,FileOf("SlowAuto"),FileOf("SlowControl"),(_,_)=>{},default));
            Check(longStudy.Count==480&&longStudy.Updates==24&&longRun.Traces.Single(t=>t.Name=="Tree_updates").Y[^1]==12,
                "480 beat automatic schedule");
            longStudy.Export(FileOf("慢调节-逐拍对照.csv"));
            var comparison=new RegulationCompareDialog(this,longStudy);
            comparison.Show();
            try{
                comparison.Signals.SelectedItem=longStudy.Rows.Single(r=>r.Name=="WK · 净流量");
                await Shot((FrameworkElement)comparison.Content,"paired-slow");
            }finally{comparison.Close();}
            await Task.Run(()=>{
                foreach(var key in new[]{"SlowAuto","SlowControl"}){
                    var zip=FileOf(key+".zip");
                    ResultPackage.Write(FileOf(key),zip,default);
                    var copy=ResultPackage.Read(zip,FileOf("Imported"+key),default);
                    Check(copy.Output.Traces.Single(t=>t.Name=="d0_0d_AV_q_mean").X.Length==480,"long replay "+key);
                }
            });
            Done("480 beats, 37 beat interval, 24 updates, matched control and both long archives OK");
        }
        File.WriteAllText(FileOf("passed.txt"),"closed loop passed");
    }
}
