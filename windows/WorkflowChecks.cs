using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow
{
    internal async Task CheckWorkflow(string folder)
    {
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("工作流验收需要空目录");
        Directory.CreateDirectory(folder);
        draftFolder=Path.Combine(folder,"recovery");
        WindowState=WindowState.Normal;Width=1360;Height=820;
        var log=Path.Combine(folder,"workflow.txt");
        async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        void Measure(string name,int repeats,Action<int> step){
            for(int i=0;i<3;i++)step(i);
            var watch=new Stopwatch();
            var elapsed=new double[repeats];
            long start=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<repeats;i++){
                watch.Restart();step(i);watch.Stop();elapsed[i]=watch.Elapsed.TotalMilliseconds;
            }
            var bytes=(GC.GetAllocatedBytesForCurrentThread()-start)/repeats;
            Array.Sort(elapsed);
            File.AppendAllText(log,$"{name}   n={repeats}   median {elapsed[repeats/2]:F3} ms   p95 {elapsed[(int)(repeats*.95)]:F3} ms   {bytes} B/op\n");
        }
        await CheckEquations(folder,log);
        LoadTreeSample("ADAN77");await Idle();
        var firstButton=Palette.Children.OfType<Button>().First();
        string[] queries=["RCR","55","压力","袖带",""];
        Measure("palette",40,i=>{
            Search.Text=queries[i%queries.Length];BuildPalette();Palette.UpdateLayout();
        });
        Search.Clear();BuildPalette();
        Check(Palette.Children.Contains(firstButton)&&firstButton.Visibility==Visibility.Visible,"palette recreated");
        var snapshot=graph.Export();
        Measure("restore",25,_=>Graph.Restore(snapshot));
        var tree=graph.Nodes.First(b=>b.IsTree);
        var original=tree.Location;
        Measure("move",25,i=>{
            tree.Location=original+new Vector(i+1,0);
            Editor.RaiseEvent(new Nodify.Events.ItemsMovedEventArgs([tree],new Vector(1,0))
                {RoutedEvent=Nodify.NodifyEditor.ItemsMovedEvent});
        });
        Check(history.Current.AsSpan().SequenceEqual(graph.Export()),"layout snapshot mismatch");
        graph.Solver=graph.Route;RecordEdit();
        string route=graph.Solver;
        var values=tree.Parameters.DeepClone().AsObject();
        TreeModel.Trial(values)["steps"]=50;
        ApplyTree(tree,values);
        Check(graph.Solver==route&&TreeModel.Value(TreeModel.Trial(graph.Nodes.First(n=>n.IsTree).Parameters)["steps"])==50,"manual route lost on tree edit");
        var sink=graph.Nodes.Single(n=>n.Id=="Pout");
        ApplyBoundary(sink,new BoundarySignal("Pa","linear",1,"",421).Encode());
        Check(graph.Solver==route&&Graph.Restore(history.Current).Solver==route,"manual route lost on boundary edit");
        LoadNativeExample();await Idle();
        var t=Enumerable.Range(0,64000).Select(i=>i*.000125).ToArray();
        var p=t.Select(x=>12000+2000*Math.Sin(2*Math.PI*x)).ToArray();
        p[227]=45000;p[228]=-20;
        var result=new Result("预览计算完成",Enumerable.Range(1,96).Select(i=>new Trace($"n{i}_Pa",t,p,"Pa")).ToList(),false);
        DisplayResult(result,folder,false,true);Practical.IsChecked=true;await Idle();
        Measure("channel",30,i=>Channels.SelectedIndex=i%3);
        Measure("units",30,i=>Practical.IsChecked=i%2==0);
        await Idle();
        await CheckChooser(folder,"n72 压力",LocateChannel);
        Check(Channels.SelectedIndex==71,"jump to trace");
        var thin=Preview(curves[0]);
        Check(thin.X.Length<=2050&&thin.X[0]==t[0]&&thin.X[^1]==t[^1]&&thin.Y.Min()==-20&&thin.Y.Max()==45000&&
            thin.X.Zip(thin.X.Skip(1)).All(v=>v.First<v.Second),"preview extrema or order");
        var preview=FigureData.Snapshot(Chart.Plot)!;
        var full=FullResolution(Chart,preview);
        Check(full.Curves.Single().Y.SequenceEqual(VisibleCurves().Single().Y)&&full.Curves.Single().X.SequenceEqual(t)&&
            !ReferenceEquals(full.Curves[0].X,t),"independent full resolution figure");
        Overlay(this,new RoutedEventArgs());
        var names=curves.Select(c=>c.Name).ToArray();
        await CaptureWorkflow((FrameworkElement)Content,folder,"preview");
        Width=1050;Height=660;ComparePanel.Visibility=Visibility.Visible;
        await CaptureWorkflow((FrameworkElement)Content,folder,"narrow");
        Width=1360;Height=820;
        DisplayResult(result,folder,false,true);
        Check(names.Length==2&&curves.Select(c=>c.Name).SequenceEqual(names),"lost channel selection");
        var block=graph.Nodes[0];block.Location+=new Vector(3,0);
        Editor.RaiseEvent(new Nodify.Events.ItemsMovedEventArgs([block],new Vector(3,0))
            {RoutedEvent=Nodify.NodifyEditor.ItemsMovedEvent});
        Check(displayed==result&&curves.Count==2&&history.Current.SequenceEqual(graph.Export()),"move invalidated results");
        NavigateHistory(false);Check(displayed==result,"move undo invalidated results");
        NavigateHistory(true);Check(displayed==result,"move redo invalidated results");
        graph.Solver="zero";RecordEdit();
        Check(displayed==null&&previews.Count==0,"model edit retained stale curves");
        await CheckChooser(folder,graph.Nodes[^1].Id,LocateNode);
        Check(Tree.SelectedItem==graph.Nodes[^1],"jump to block");
        await CheckReplay(folder);
        LoadGraph(Graph.Load(Project.Asset("pulse.eon")),null);
        await SmokeEditing(folder);
        PopulateRecent();
        Check(RecentFiles.Items.Count>=3,"recent projects");
        Remember(null);PopulateRecent();
        Check(RecentFiles.Items.Count==1,"clear recent list");
        await SmokeResults(folder);
        await Idle();
        File.WriteAllText(Path.Combine(folder,"passed.txt"),"workflow passed");
    }

    async Task CheckEquations(string folder,string log)
    {
        var rows=Palette.Children.OfType<Button>().Where(b=>b.Tag is string).ToArray();
        var keys=rows.Select(b=>(string)b.Tag).ToArray();
        Check(keys.ToHashSet().SetEquals(Project.Kinds.Concat(TreeModel.Trees.Select(p=>p.Key))),"palette coverage");
        var formulas=new HashSet<string>();
        foreach(var button in rows){
            string kind=(string)button.Tag;
            var law=ModuleEquations.For(kind)??throw new InvalidDataException("Missing equations for "+kind);
            Check(law.Notes.Length>0&&law.Lines.Length>0&&button.ContextMenu!=null,"empty model guide "+kind);
            var exported=law.CopyText.Split(Environment.NewLine);
            Check(exported.SequenceEqual(law.Lines.Select(line=>"$"+line+"$")),"formula copy text "+kind);
            foreach(var line in law.Lines)formulas.Add(line);
        }
        foreach(var (name,_) in ZeroModels.Examples)
            foreach(var module in ZeroModels.Examples[name]!["modules"]!.AsArray()){
                var type=module!["type"]!.ToString();
                var key=ZeroModels.Kind(type=="Chamber"?type+"/"+module["activation"]:type);
                var law=ModuleEquations.For(key,module.AsObject())??throw new InvalidDataException("Missing equations for "+key);
                foreach(var line in law.Lines)formulas.Add(line);
            }
        foreach(string method in BoundarySignal.Methods.Keys){
            var wave=new BoundarySignal("mL/s",method,1,"0,0\n0.25,12\n0.5,9\n1,0",null);
            var spec=ModuleEquations.For("BC_flow",wave.Encode())!;
            Check(spec.Notes.Contains(BoundarySignal.Methods[method])&&spec.Lines.Length>=3,"wave guide "+method);
            foreach(var line in spec.Lines)formulas.Add(line);
        }
        if(ZeroModels.Schema("Z_Bed")!=null){
            Check(ZeroModels.Schema("Z_Bed")!["R0"]!["unit"]!.ToString()=="mmHg·s/mL","bed resistance unit");
            Check(ZeroModels.Schema("Z_MynardValve")!["rho"]!["unit"]!.ToString()=="g/cm³","valve density unit");
        }
        foreach(var line in formulas)Check(EquationImage.Render(line,21).IsFrozen,"unrendered formula "+line);
        File.AppendAllText(log,$"module equations   {rows.Length} palette items   {formulas.Count} distinct expressions\n");
        LoadNativeExample();
        var first=graph.Nodes.First(n=>n.Kind=="RCR"||n.Kind=="C");
        Tree.SelectedItem=first;
        var before=graph.Export();
        EquationCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(equationWindow!=null&&EquationCard.IsVisible,"missing formula window");
        await CaptureWorkflow((FrameworkElement)Content,folder,"module-inspector");
        var rcr=rows.Single(b=>Equals(b.Tag,"RCR"));
        var preview=EquationTip("三元负载  ·  RCR",ModuleEquations.For("RCR")!,true);
        preview.PlacementTarget=rcr;preview.IsOpen=true;
        try{
            Check(preview.Content is StackPanel panel&&panel.Children.OfType<Border>().Single().Child is Image,
                "tooltip formula preview");
        }finally{preview.IsOpen=false;}
        ((MenuItem)rcr.ContextMenu!.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(graph.Export().SequenceEqual(before)&&equationTitle!.Contains("RCR"),"preview modified graph");
        await CaptureWorkflow((FrameworkElement)equationWindow!.Content,folder,"module-equations");
        var add=rows.Single(b=>Equals(b.Tag,"C"));
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Tree.SelectedItem is Block {Kind:"C"}&&ReferenceEquals(equationWindow.Tag,selectedEquations),"formula selection");
        Fields.Children.OfType<TextBox>().Single(b=>Equals(b.Uid,"beta")).Text="0.01";
        Check(selectedEquations!.Lines[0].Contains(@"\ln")&&ReferenceEquals(equationWindow.Tag,selectedEquations),"nonlinear compliance");
        equationWindow.Width=400;equationWindow.Height=390;
        await CaptureWorkflow((FrameworkElement)equationWindow.Content,folder,"module-nonlinear");
        Tree.SelectedItem=first;
        Check(!selectedEquations!.Lines[0].Contains(@"\ln"),"stale nonlinear formula");
        equationWindow.Close();
        Tree.SelectedItem=null;
        Check(EquationCard.Visibility==Visibility.Collapsed,"equations without selection");
    }

    async Task CheckChooser(string folder,string search,RoutedEventHandler show)
    {
        static IEnumerable<T> Descendants<T>(DependencyObject root){
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T item)yield return item;
                foreach(var match in Descendants<T>(child))yield return match;
            }
        }
        var action=Dispatcher.InvokeAsync(async()=>{
            var finder=OwnedWindows.Cast<Window>().Single(w=>w.IsVisible);
            try{
                var border=(Border)finder.Content;
                var panel=(DockPanel)border.Child;
                panel.Children.OfType<TextBox>().Single().Text=search;
                await CaptureWorkflow(border,folder,finder.Title);
                var enter=Descendants<Button>(panel).Single(b=>b.IsDefault);
                Check(enter.IsEnabled,"empty search");
                enter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }finally{if(finder.IsVisible)finder.Close();}
        },DispatcherPriority.ApplicationIdle);
        show(this,new RoutedEventArgs());
        await (await action);
    }

    static void CheckResultPackage(string folder,ArchivedRun run,byte[] snapshot,Result result)
    {
        string route=run.Route;
        string archive=Path.Combine(folder,route+".zip");
        string root=Path.Combine(folder,route+" 导入");
        string target=Path.Combine(root,"reopened");
        ResultPackage.Write(run.Folder,archive,default);
        var imported=ResultPackage.Read(archive,target,default);
        var opened=RunArchive.List(root,default).Single();
        Check(imported.Standalone&&opened.Route==route&&opened.Folder==target&&
            imported.Snapshot.Export().SequenceEqual(snapshot)&&result.Status==imported.Output.Status&&
            result.Traces.Count==imported.Output.Traces.Count&&result.Traces.Zip(imported.Output.Traces).All(pair=>
                pair.First.Name==pair.Second.Name&&pair.First.X.SequenceEqual(pair.Second.X)&&pair.First.Y.SequenceEqual(pair.Second.Y)),
            "package replay "+route);
        var again=Path.Combine(folder,route+"-copy.zip");
        ResultPackage.Write(target,again,default);
        void Reject(Action<ZipArchive> change,string name){
            File.Copy(archive,again,true);
            using(var zip=ZipFile.Open(again,ZipArchiveMode.Update))change(zip);
            var dest=Path.Combine(root,name);
            bool rejected=false;
            try{ResultPackage.Read(again,dest,default);}catch(InvalidDataException){rejected=true;}
            Check(rejected&&!Directory.Exists(dest)&&RunArchive.List(root,default).Count==1&&
                !Directory.EnumerateFileSystemEntries(Path.Combine(root,".imports")).Any(),"package rejection "+name);
        }
        Reject(zip=>zip.CreateEntry("../untrusted.csv"),"outside");
        Reject(zip=>zip.CreateEntry(RunArchive.Index),"ambiguous");
        Reject(zip=>zip.CreateEntry("input.eon"),"duplicate");
        Reject(zip=>zip.CreateEntry(route=="0D"?"waves.json":"model.csv"),"wrong-model");
        Reject(zip=>{
            using var stream=zip.GetEntry("summary.json")!.Open();
            stream.WriteByte(0);
        },"modified");
        var original=File.ReadAllBytes(archive);
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try{ResultPackage.Write(target,archive,cancelled.Token);throw new InvalidDataException("cancelled export");}
        catch(OperationCanceledException){}
        Check(original.SequenceEqual(File.ReadAllBytes(archive)),"cancel overwrote archive");
    }

    async Task CheckReplay(string folder)
    {
        string archive=Path.Combine(folder,"archive");
        foreach(var route in new[]{"0D","1D"}){
            var model=route=="0D"?ZeroSolver.Example():TreeSample("Arm5");
            if(route=="1D"){
                var trial=TreeModel.Trial(model.Nodes[0].Parameters);
                trial["duration"]=.004;trial["steps"]=20;
            }
            LoadGraph(model,null);
            var dir=Path.Combine(archive,route);
            var result=await RunLocal(route,dir,()=>CanvasStudy.Solve(model,dir,default),default);
            var run=RunArchive.List(archive,default).Single(r=>r.Route==route);
            var replay=RunArchive.Replay(run,default);
            Check(RunArchive.Snapshot(run).Export().SequenceEqual(model.Export())&&result.Status==replay.Status&&
                result.Traces.Count==replay.Traces.Count&&result.Traces.Zip(replay.Traces).All(pair=>
                    pair.First.Name==pair.Second.Name&&pair.First.Unit==pair.Second.Unit&&pair.First.X.SequenceEqual(pair.Second.X)&&
                    pair.First.Y.SequenceEqual(pair.Second.Y)),"history replay "+route);
            if(route=="0D"){
                DisplayResult(result,dir,false,true);
                var study=new StudyWindow(this,graph,false,currentSolution?displayed:null);
                study.Show();
                for(int i=0;i<100&&study.Channel.Items.Count==0;i++)await Task.Delay(25);
                Check(study.Status.Text.Contains("已复用")&&study.Channel.Items.Count==result.Traces.Count,"study baseline");
                study.Close();
                DisplayResult(replay,dir,true,true);
                Check(!currentSolution,"history used as study baseline");
            }
            await Task.Run(()=>CheckResultPackage(folder,run,model.Export(),result));
            var path=Path.Combine(dir,route=="0D"?"model.csv":"ports.csv");
            File.AppendAllText(path,"obsolete");
            bool rejected=false;
            try{RunArchive.Replay(run,default);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"tampered "+route);
        }
        var dialog=new HistoryDialog(RunArchive.List(archive,default)){Owner=this};
        dialog.Show();
        await CaptureWorkflow((FrameworkElement)dialog.Content,folder,"history");
        dialog.Filter.Text="Arm5 1D";
        Check(dialog.Selection?.Route=="1D"&&dialog.Entries.Items.Count==1,"history filter");
        dialog.Close();
    }
}
