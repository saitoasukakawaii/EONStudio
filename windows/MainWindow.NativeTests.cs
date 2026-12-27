using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow
{
    internal void LoadNativeExample()=>LoadGraph(ZeroSolver.Example(),null);
    internal static async Task CaptureWorkflow(FrameworkElement content,string folder,string name)
    {
        await Task.Delay(450);
        await content.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        content.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(folder,name+".png"));png.Save(file);
    }

    internal async Task CheckNative(string folder,bool onlyFigure=false)
    {
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请使用新的原生测试输出目录");
        Directory.CreateDirectory(folder);
        draftFolder=Path.Combine(folder,"recovery");
        Task Capture(FrameworkElement content,string name)=>CaptureWorkflow(content,folder,name);
        foreach(var cases in new[]{new ZeroOptions(2,1,2),new ZeroOptions(2,2,2,1)}){
            bool rejected=false;
            try{cases.Validate();}catch(InvalidDataException){rejected=true;}
            Check(rejected,"invalid solver controls");
        }
        if(!onlyFigure){
            bool loadOnly=Environment.GetEnvironmentVariable("EON_LOAD_ONLY")=="1";
            if(!loadOnly)await CheckUnified(folder,Capture);
            if(!loadOnly && Environment.GetEnvironmentVariable("EON_UNIFIED_ONLY")=="1"){
                File.WriteAllText(Path.Combine(folder,"passed.txt"),"unified passed");return;
            }
            await CheckLoadDiagrams(Capture);
            if(loadOnly){
                File.WriteAllText(Path.Combine(folder,"passed.txt"),"load schematics passed");return;
            }
            await CheckVariable(folder,Capture);
            if(Environment.GetEnvironmentVariable("EON_VARIABLE_ONLY")=="1"){
                File.WriteAllText(Path.Combine(folder,"passed.txt"),"variable passed");return;
            }
            await CheckPairedLoops(folder,Capture);
            if(Environment.GetEnvironmentVariable("EON_PAIRED_ONLY")=="1"){
                File.WriteAllText(Path.Combine(folder,"passed.txt"),"bed loops passed");return;
            }
            await CheckJoint(folder,Capture);
            if(Environment.GetEnvironmentVariable("EON_JOINT_ONLY")=="1"){
                File.WriteAllText(Path.Combine(folder,"passed.txt"),"joint passed");return;
            }
            await CheckTrees(folder,Capture);
        }
        LoadNativeExample();
        Width=1340;Height=820;
        await Task.Delay(250);FitLater();
        await Capture((FrameworkElement)Content,"canvas");
        var bytes=graph.Export(true);
        var restored=Graph.Restore(bytes);
        Check(restored.Nodes.Count==6&&restored.Edges.Count==6,"0D round trip");
        var cfg=ZeroSolver.Compile(restored);
        restored.Edges.Add(new Link(restored.Nodes[1].Output,restored.Nodes[3].Left));
        bool ambiguous=false;
        try{ZeroSolver.Compile(restored);}catch(InvalidDataException){ambiguous=true;}
        Check(ambiguous,"ambiguous branch must be rejected");
        var dir=Path.Combine(folder,"zero");
        var result=await Task.Run(()=>ZeroSolver.Run(cfg,bytes,dir,default));
        Check(result.Traces.Count==9&&result.Traces.All(t=>t.X.Length==800),"0D series");
        var lv=result.Traces.Single(t=>t.Name=="P_LV");
        Check(lv.Y.Max()-lv.Y.Min()>1000,"LV pulse");
        Practical.IsChecked=true;
        DisplayResult(result,dir,false,true);
        await Capture((FrameworkElement)Content,"result");
        var click=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
            RoutedEvent=Control.PreviewMouseDoubleClickEvent
        };
        Chart.RaiseEvent(click);
        Check(click.Handled,"native double click");
        var figure=OwnedWindows.OfType<NativeFigure>().Single();
        await Capture((FrameworkElement)figure.Content,"figure");
        var source=Chart.Plot.GetPlottables<ScottPlot.Plottables.Scatter>().First();
        var before=source.Color;
        await figure.CheckEditing(folder,Capture);
        Check(source.Color==before&&source.LegendText==figure.Data.Curves[0].Name,"modified a preview");
        figure.Close();
        if(onlyFigure){
            Check(!System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
                .Any(m=>m.ModuleName=="WebView2Loader.dll"),"unexpected WebView2 in plot");
            File.WriteAllText(Path.Combine(folder,"passed.txt"),"WPF figures passed");return;
        }
        graph.Zero=new ZeroOptions(240,4,4,1e-6);RecordEdit();
        var saved=Path.Combine(folder,"custom.eon");
        Project.Save(saved,graph.Export());
        var reopened=Graph.Load(saved);
        Check(reopened.Zero==graph.Zero&&reopened.Export(true).SequenceEqual(bytes),"zero settings round trip");
        var custom=await Task.Run(()=>ZeroSolver.Run(ZeroSolver.Compile(reopened),reopened.Export(),Path.Combine(folder,"custom"),default));
        Check(custom.Traces.All(t=>t.X.Length==240)&&custom.Status.Contains("4 拍"),"requested cycle count");
        NavigateHistory(false);Check(graph.Zero==new ZeroOptions(),"zero settings undo");
        var separate=new Graph();
        var p=new Block("P","Pressure",new Point(0,0));
        var r=new Block("R","R",new Point(200,0));
        separate.Nodes.Add(p);separate.Nodes.Add(r);
        separate.Connect.Execute(((object)p.Left,(object)r.Left));
        separate.Connect.Execute(((object)r.Left,(object)p.Output));
        Check(separate.Edges.Count==1,"two contact points must not duplicate an endpoint");
        Search.Text="阻力";Check(Palette.Children.Count>=2,"search");Search.Clear();
        Insert("R",new Point(260,150));Check(graph.Nodes.Count==7&&displayed==null,"edit invalidation");
        NavigateHistory(false);Check(graph.Nodes.Count==6,"undo");
        await CheckBoundaryModels(folder,Capture);
        Width=1080;Height=690;
        LoadGraph(Graph.Load(Project.Asset("pulse.eon")),null);
        var run=Path.Combine(folder,"coupled");
        var input=graph.Export(true);
        var mixed=await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,input,run,false,(_,_)=>{},default));
        Check(mixed!=null&&mixed.Traces.Count==4,"coupled run");
        DisplayResult(mixed!,run,false);
        await Capture((FrameworkElement)Content,"coupled");
        Check(!System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
            .Any(m=>m.ModuleName=="WebView2Loader.dll"),"unexpected WebView2");
        File.WriteAllText(Path.Combine(folder,"passed.txt"),result.Status+" / "+mixed!.Status);
    }

    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}

    async Task CheckBoundaryModels(string folder,Func<FrameworkElement,string,Task> Capture)
    {
        LoadGraph(BoundaryPorts.Example(),null);
        await Task.Delay(250);FitLater();
        await Capture((FrameworkElement)Content,"boundary");
        var c=graph.Nodes.Single(n=>n.Kind=="C");
        var flow=graph.Nodes.Single(n=>n.Kind=="BC_flow");
        var ext=graph.Nodes.Single(n=>n.Kind=="BC_pressure");
        var ground=graph.Nodes.Single(n=>n.Kind=="Ground");
        Check(c.Reference!=null&&c.Reference.Anchor.Y>c.Left.Anchor.Y,"reference not drawn");
        var dialog=new BoundaryDialog(this,flow,BoundaryPorts.Period(graph));
        dialog.Show();await Capture((FrameworkElement)dialog.Content,"signal");dialog.Close();
        string reject="";
        graph.Rejected+=text=>reject=text;
        void Reject(Port a,Port b){
            reject="";graph.Connect.Execute(((object)a,(object)b));
            Check(reject!=""&&graph.Edges.Count==4,"accepted invalid connection "+a.Label+" "+b.Label);
        }
        Reject(c.Reference!,ground.Left);Reject(c.Left,ground.Left);Reject(flow.Left,c.Reference!);
        Reject(flow.Output,graph.Nodes.Single(n=>n.Kind=="R").Right!);
        void Invalid(Action action){
            try{action();}catch(InvalidDataException){return;}
            throw new InvalidDataException("invalid boundary was accepted");
        }
        Invalid(()=>BoundarySignal.Parse("0,0\n0,1"));
        Invalid(()=>BoundarySignal.Read("BC_flow",ext.Parameters));
        Invalid(()=>BoundarySignal.Read(flow.Kind,flow.Parameters).Samples(1));
        Invalid(()=>BoundaryPorts.Coupled(graph));
        Check(Math.Abs(BoundarySignal.Scale("m³/s")*8e-5-80)<1e-10,"flow conversion");
        Check(Math.Abs(BoundarySignal.Scale("dyn/cm²")*1333.22387415-1)<1e-10,"pressure conversion");
        var baseline=graph.Export();
        var changed=BoundarySignal.Read(flow.Kind,flow.Parameters) with {Method="linear"};
        ApplyBoundary(flow,changed.Encode());
        Check(history.Dirty&&Tree.SelectedItem is Block {Id:"Inlet"},"boundary edit selection");
        NavigateHistory(false);Check(graph.Export().SequenceEqual(baseline),"boundary edit undo");
        NavigateHistory(true);Check(graph.Nodes.Single(n=>n.Id=="Inlet").Parameters["method"]!.ToString()=="linear","boundary edit redo");
        LoadBoundaryExample();
        Project.Save(Path.Combine(folder,"demo.eon"),graph.Export());
        var demo=await Task.Run(()=>ZeroSolver.Run(ZeroSolver.Compile(graph),graph.Export(),Path.Combine(folder,"demo"),default));
        Check(demo.Status.Contains("已收敛"),"boundary example must converge with default settings");
        graph.Zero=new ZeroOptions(240,4,4,1e-6);
        flow=graph.Nodes.Single(n=>n.Kind=="BC_flow");
        ext=graph.Nodes.Single(n=>n.Kind=="BC_pressure");
        foreach(string integrator in new[]{"backward_euler","rk4"}){
            graph.Settings["integrator"]=integrator;
            if(integrator=="rk4"){
                var q=BoundarySignal.Read(flow.Kind,flow.Parameters);
                flow.Parameters=(q with {Method="quadratic",Unit="L/min",Text=BoundarySignal.ConvertCsv(q.Text,.06)}).Encode();
                ext.Parameters=new BoundarySignal("Pa","linear",1,"0,0\n0.4,666.611937075\n0.8,0",null).Encode();
                for(int k=0;k<graph.Edges.Count;k++)graph.Edges[k]=new(graph.Edges[k].B,graph.Edges[k].A);
            }
            string name="boundary-"+integrator;
            var path=Path.Combine(folder,name+".eon");
            var savedGraph=graph.Export();
            Project.Save(path,savedGraph);
            var model=Graph.Load(path);
            var config=ZeroSolver.Compile(model);
            Check(savedGraph.SequenceEqual(model.Export()),"boundary round trip and immutable compilation");
            var outDir=Path.Combine(folder,name);
            var solved=await Task.Run(()=>ZeroSolver.Run(config,savedGraph,outDir,default));
            var pt=solved.Traces.Single(t=>t.Name=="P_C1");
            var vt=solved.Traces.Single(t=>t.Name=="V_C1");
            Check(pt.X.Length==240,"boundary steps");
            for(int i=0;i<pt.X.Length;i++){
                double t=pt.X[i],reference=integrator=="rk4"?5*(1-Math.Abs(t-.4)/.4):3-3*Math.Cos(2*Math.PI*t/.8);
                Check(Math.Abs(pt.Y[i]/133.322387415-vt.Y[i]*1e6-reference)<.0002,"exterior pressure mismatch at "+t);
            }
        }
        var constant=BoundaryPorts.Example();
        var source=constant.Nodes.Single(n=>n.Kind=="BC_flow");
        var referenceNode=constant.Nodes.Single(n=>n.Kind=="BC_pressure");
        source.Parameters=(BoundarySignal.Default(source.Kind) with {Value=80}).Encode();
        referenceNode.Parameters=(BoundarySignal.Default(referenceNode.Kind) with {Value=0}).Encode();
        var compliance=constant.Nodes.Single(n=>n.Kind=="C");
        compliance.Parameters["Pext"]=2d;compliance.Parameters["Vinit"]=78d;
        var equilibrium=await Task.Run(()=>ZeroSolver.Run(ZeroSolver.Compile(constant),constant.Export(),Path.Combine(folder,"steady"),default));
        Check(equilibrium.Traces.Single(t=>t.Name=="Q_R1").Y.All(q=>Math.Abs(q-80e-6)<1e-12),"constant supply equilibrium");
        var storage=BoundaryPorts.Example();
        storage.Delete(storage.Nodes.Single(n=>n.Kind=="R"));
        storage.Delete(storage.Nodes.Single(n=>n.Kind=="BC_pressure"));
        var tank=storage.Nodes.Single(n=>n.Kind=="C");
        storage.Connect.Execute(((object)tank.Reference!,(object)storage.Nodes.Single(n=>n.Kind=="Ground").Left));
        storage.Nodes.Single(n=>n.Kind=="BC_flow").Parameters=
            new BoundarySignal("mL/s","linear",1,"0,0\n0.2,10\n0.4,0\n0.6,-10\n0.8,0",null).Encode();
        var volume=await Task.Run(()=>ZeroSolver.Run(ZeroSolver.Compile(storage),storage.Export(true),Path.Combine(folder,"storage"),default));
        var values=volume.Traces.Single(t=>t.Name=="V_C1").Y;
        Check(Math.Abs((values.Max()-values.Min())*1e6-2)<.01,"direct injection without artificial branch");
        foreach(var type in new[]{"BC_flow","BC_pressure"}){
            var circuit=new Graph();
            Block Add(string id,string kind){
                var node=new Block(id,kind,new Point());circuit.Nodes.Add(node);return node;
            }
            var supply=Add("Supply",type);var j=Add("J","Junction");
            var load=Add("Load","R");var zero=Add("Zero","Ground");
            var value=type=="BC_flow"?15d:75d;
            supply.Parameters=(BoundarySignal.Default(type) with {Value=value}).Encode();
            load.Parameters["R"]=1d;
            circuit.Connect.Execute(((object)j.Left,(object)supply.Output));
            circuit.Connect.Execute(((object)load.Left,(object)j.Output));
            circuit.Connect.Execute(((object)zero.Left,(object)load.Right!));
            var response=await Task.Run(()=>ZeroSolver.Run(ZeroSolver.Compile(circuit),circuit.Export(true),Path.Combine(folder,type),default));
            Check(response.Traces.Single(t=>t.Name=="Q_Load").Y.All(q=>Math.Abs(q-value*1e-6)<1e-12),"junction "+type);
        }
        var pulse=Graph.Load(Project.Asset("pulse.eon"));
        var bridge=pulse.Edges.Single(e=>e.A.Id=="proximal"&&e.B.Id=="aorta");
        pulse.Disconnect.Execute(bridge);pulse.Connect.Execute(((object)bridge.B,(object)bridge.A));
        Check(pulse.Edges.Count==4,"mixed 0D/1D branch link");
        var oldPressure=pulse.Nodes.Single(n=>n.Id=="inlet");
        var newPressure=new Block("inlet","BC_pressure",oldPressure.Location,(BoundarySignal.Default("BC_pressure") with {Value=85}).Encode());
        pulse.Delete(oldPressure);pulse.Nodes.Add(newPressure);
        pulse.Connect.Execute(((object)newPressure.Output,(object)pulse.Nodes.Single(n=>n.Id=="proximal").Left));
        var original=pulse.Export(true);
        var lowered=BoundaryPorts.Coupled(pulse);
        Check(original.SequenceEqual(pulse.Export(true))&&Project.Parse(lowered)["nodes"]!.AsArray().Any(n=>n!["id"]!.ToString()=="inlet"&&
            n["type"]!.ToString()=="Pressure"&&n["params"]!["P"]!.GetValue<double>()==85),"mixed pressure lowering");
        await Task.Run(()=>Runner.Run(RuntimeFiles.Bundled,lowered,Path.Combine(folder,"converted"),true,(_,_)=>{},default));
    }
}
