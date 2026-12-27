using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow : Window
{
    void InspectMesh(object sender, RoutedEventArgs e) => new MeshWindow { Owner=this }.Show();
    Graph graph = new();
    string? filename, lastRun;
    CancellationTokenSource? active;
    bool invalidField;

    public MainWindow()
    {
        InitializeComponent();
        Editor.SelectedItems=new System.Collections.ObjectModel.ObservableCollection<Block>();
        InitializeEditing();
        jobTimer.Tick+=(_,_)=>ShowTime();
        SizeChanged+=(_,_)=>ResultPane.MaxHeight=Math.Max(248,ActualHeight-430);
        AddSelectionMenu(Log);
        AddSelectionMenu(Errors);
        PopulateZeroExamples();
        BuildPalette();
        PreviewKeyDown+=Shortcuts;
        Editor.SetBinding(Nodify.NodifyEditor.SelectedItemProperty,
            new Binding("SelectedItem") { Source=Tree, Mode=BindingMode.TwoWay });
        LoadGraph(Graph.Load(Project.Asset("pulse.eon")),null);
        Loaded += (_,_)=>FitLater();
    }

    void OpenAssistant(object sender,RoutedEventArgs e) =>
        AssistantWindow.Open(this,"插入节点参数",SelectedParameters);

    void AskAbout(string text) =>
        AssistantWindow.Open(this,"插入节点参数",SelectedParameters).AskAbout(text);

    void AskBlock(object sender,RoutedEventArgs e)
    {
        if(sender is not MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement { DataContext: Block node } } })return;
        var snapshot=ContextParameters(node);
        bool Apply(ParameterEdit edit)
        {
            var key=edit.Parameter;
            if(BoundarySignal.IsSource(node.Kind)||JointNetwork.Pair(node.Kind)||node.Kind==TerminalBoundary.Kind||active!=null||invalidField||!graph.Nodes.Contains(node)||snapshot!=node.Parameters.ToJsonString()||
                node.Parameters[key] is not JsonValue value||
                !double.TryParse(value.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var before)||
                before!=edit.Before||!ValidScalar(key,edit.After,node))return false;
            Tree.SelectedItem=node;
            if(key=="M")node.Parameters[key]=(int)edit.After;
            else node.Parameters[key]=edit.After;
            RecordEdit();Inspect(node);return true;
        }
        AssistantWindow.Open(this,"插入节点参数",SelectedParameters)
            .AskAbout(node.Label+"  "+snapshot+"  "+Project.Entry(node.Kind)?["fields"]?.ToJsonString(),node.Label,edit=>Task.FromResult(Apply(edit)));
    }

    void AddSelectionMenu(TextBox box)
    {
        var menu=new ContextMenu();
        var ask=new MenuItem { Header="询问 AI · 选中文字" };
        string snapshot="";
        menu.Opened+=(_,_)=>{snapshot=box.SelectedText;ask.IsEnabled=!string.IsNullOrWhiteSpace(snapshot);};
        ask.Click+=(_,_)=>AskAbout(snapshot);
        menu.Items.Add(ask);
        menu.Items.Add(new Separator());
        foreach(var command in new[]{System.Windows.Input.ApplicationCommands.Cut,System.Windows.Input.ApplicationCommands.Copy,
                System.Windows.Input.ApplicationCommands.Paste,System.Windows.Input.ApplicationCommands.SelectAll})
            menu.Items.Add(new MenuItem {Command=command,CommandTarget=box,Header=command.Text});
        box.ContextMenu=menu;
    }

    Task<string> SelectedParameters() => Task.FromResult(Tree.SelectedItem is Block block
        ? block.Kind+"  "+ContextParameters(block)+"  "+Project.Entry(block.Kind)?["fields"]?.ToJsonString() : "");

    void LoadGraph(Graph next, string? path, bool recovered=false)
    {
        var bytes=next.Export();
        ClearDraft();
        history.Reset(bytes,recovered);
        filename=path;
        BindGraph(next,null);
        RefreshEditing();
        lastRun=null;
        Message($"已载入 {graph.Nodes.Count} 个节点和 {graph.Edges.Count} 条连接");
        FitLater();
    }

    static string ContextParameters(Block node)=>node.IsTree?node.TreeTitle:BoundarySignal.IsSource(node.Kind)?
        BoundarySignal.Read(node.Kind,node.Parameters).Summary:node.Parameters.ToJsonString();
    void RejectWire(string reason)=>Message(reason,true);
    bool bindingGraph;
    void BindGraph(Graph next,string? selected,bool keepPreview=false)
    {
        graph.ConnectionsChanged-=RecordConnections;
        graph.Rejected-=RejectWire;
        graph=next;
        graph.Orient();
        graph.ConnectionsChanged+=RecordConnections;
        graph.Rejected+=RejectWire;
        invalidSnapshot=false;
        bindingGraph=true;
        try{
            Tree.ItemsSource=graph.Nodes;
            Links.ItemsSource=graph.Edges;
            Editor.DataContext=graph;
            Tree.SelectedItem=graph.Nodes.FirstOrDefault(n=>n.Id==selected)
                ?? graph.Nodes.FirstOrDefault(n=>n.Kind=="Vessel1D") ?? graph.Nodes.FirstOrDefault();
        }finally{bindingGraph=false;}
        Inspect(Tree.SelectedItem as Block);
        if(keepPreview)return;
        LogPane.Visibility=Visibility.Collapsed;
        ClearChart();
    }

    void UndoEdit(object sender,RoutedEventArgs e) => NavigateHistory(false);
    void RedoEdit(object sender,RoutedEventArgs e) => NavigateHistory(true);

    bool fitQueued;
    void FitLater()
    {
        if(fitQueued)return;
        fitQueued=true;
        Dispatcher.InvokeAsync(FitCanvas,DispatcherPriority.ContextIdle);
    }

    void FitCanvas()
    {
        fitQueued=false;
        if (graph.Nodes.Count>0 && Editor.IsVisible)
        {
            var area=new Rect(graph.Nodes[0].Location,new Size(graph.Nodes[0].Width,graph.Nodes[0].Height));
            foreach(var n in graph.Nodes)area.Union(new Rect(n.Location,new Size(n.Width,n.Height)));
            area.Inflate(46,18);
            Editor.FitToScreen(area);
        }
    }

    void Fit(object sender,RoutedEventArgs e) => FitLater();

    void Message(string text, bool error = false)
    {
        Status.Text = text;
        var box = error ? Errors : Log;
        if (box.Text.Length > 80000) box.Text = box.Text[^50000..];
        box.AppendText($"[{DateTime.Now:HH:mm:ss}]  {text}\n");
        if(box.IsVisible)box.ScrollToEnd();
        if (error) ViewLog(true);
    }

    bool Discard()
    {
        // Recheck the actual model before leaving, even for changes made outside commands.
        try
        {
            if (!invalidField && !invalidSnapshot && !history.Dirty &&
                graph.Export().AsSpan().SequenceEqual(history.Current)) return true;
        }
        catch (Exception ex) { Message(ex.Message,true); }
        var choice = MessageBox.Show(this,"保存当前工程的更改？","EON Studio",MessageBoxButton.YesNoCancel);
        return choice==MessageBoxResult.No || (choice==MessageBoxResult.Yes && SaveProject(false));
    }

    void ClosingWindow(object? sender,CancelEventArgs e)
    {
        if (active!=null)
        {
            active.Cancel();
            Message("正在取消任务，结束后可关闭窗口");
            e.Cancel=true;
        }
        else if (!Discard()) e.Cancel=true;
        else ClearDraft();
    }

    void New(object sender,RoutedEventArgs e)
    {
        if (Discard()) LoadGraph(new Graph { Settings=new JsonObject
            { ["duration_s"]=0.02, ["macro_dt_s"]=0.0004, ["field_stride"]=10 } },null);
    }

    void ReadFile(string path,bool sample)
    {
        try
        {
            var next = Graph.Load(path);
            if (Discard()){LoadGraph(next,sample ? null : path);if(!sample)Remember(path);}
        }
        catch (Exception ex) { Message(ex.Message,true); }
    }
    void ForkExample(object sender,RoutedEventArgs e) => ReadFile(Project.Asset("fork.eon"),true);
    void Example(object sender,RoutedEventArgs e) => ReadFile(Project.Asset("pulse.eon"),true);
    void Open(object sender,RoutedEventArgs e)
    {
        OpenFileDialog dialog = new() { Filter="EON 工程|*.eon" };
        if (dialog.ShowDialog(this)==true) ReadFile(dialog.FileName,false);
    }
    void Save(object sender,RoutedEventArgs e) => SaveProject(false);
    void SaveAs(object sender,RoutedEventArgs e) => SaveProject(true);

    bool SaveProject(bool ask)
    {
        try
        {
            if (invalidField) throw new InvalidDataException("请先修正红色输入框");
            var path = filename;
            if (ask || path==null)
            {
                SaveFileDialog dialog = new() { Filter="EON 工程|*.eon", DefaultExt=".eon" };
                if (dialog.ShowDialog(this)!=true) return false;
                path = dialog.FileName;
            }
            var bytes = graph.Export();
            Project.Save(path,bytes);
            history.Record(bytes);
            history.MarkSaved();
            invalidSnapshot=false;
            filename=path;
            Remember(path);
            ClearDraft();
            RefreshEditing();
            Message("已保存 "+path);
            return true;
        }
        catch (Exception ex) { Message(ex.Message,true); return false; }
    }

    void Remove(object sender,RoutedEventArgs e)
    {
        SelectionAction("delete");
    }

    void DeleteBlockFromMenu(object sender,RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement { DataContext: Block item } } })
            SelectionAction("delete",item);
    }

    void DeleteBlock(Block item)
    {
        if (active!=null || Editor.IsDragging || !graph.Nodes.Contains(item)) return;
        if (invalidField && Tree.SelectedItem!=item) { Message("请先修正红色输入框",true); return; }
        graph.Delete(item);
        RecordEdit();
        Message($"已删除模块 {item.Id} 和相关连接，可按 Ctrl+Z 撤销");
    }
    void Unlink(object sender,RoutedEventArgs e)
    {
        if (Links.SelectedItem is Link line) graph.Disconnect.Execute(line);
    }
    void SelectBlock(object sender,SelectionChangedEventArgs e) { if(!bindingGraph)Inspect(Tree.SelectedItem as Block); }
    void Settings(object sender,RoutedEventArgs e)
    {
        if (active!=null)return;
        if (invalidField) { Message("请先修正红色输入框",true); return; }
        if(TreeRun.Standalone(graph)&&graph.Nodes.Any(n=>n.IsTree)){OpenTree(Tree.SelectedItem is Block {IsTree:true} selected?selected:graph.Nodes.First(n=>n.IsTree));return;}
        if(ZeroSolver.Applies(graph)){ZeroSettings();return;}
        var dialog = new SolverDialog(graph.Settings) { Owner=this };
        if (dialog.ShowDialog()!=true || JsonNode.DeepEquals(graph.Settings,dialog.Edited)) return;
        ApplySettings(dialog.Edited);
    }

    void ApplySettings(JsonObject settings)
    {
        graph.Settings=settings;
        if (Tree.SelectedItem==null) Inspect(null);
        RecordEdit();
        Message("计算参数已更新，请重新检查工程并运行");
    }

    internal static string Unit(string key,bool vessel) => key switch
    {
        "peak_mmhg" or "Pinit" when !vessel=>"mmHg","air_ml"=>"mL","P" or "Pext" when !vessel => "mmHg","Pext" => "Pa","K"=>"mmHg·s²/mL²","Qinit"=>"mL/s",
        "S"=>"mmHg·s/mL","Slope"=>"s/mL","beta"=>"1/mmHg", "Pd" or "Pinit" or "P_pa" or "initial_pressure_pa" => "Pa",
        "E" => "Pa", "R0" or "h0" => "m", "V0" or "Vinit" => "mL",
        "L" when vessel => "m", "Rp" or "Rd" when vessel => "m",
        "L" => "mmHg·s²/mL", "R" or "Rp" or "Rd" => "mmHg·s/mL",
        "C" => "mL/mmHg", "Ep" or "Ea" => "mmHg/mL", "hr" => "bpm",
        "Ptm0" or "Pzf" or "Pactive" or "Kpc"=>"mmHg","Amin" or "Amax"=>"cm²","length"=>"cm",
        "Kvo" or "Kvc"=>"cm²/(dyn·s)","CQ"=>"mL/(s·√mmHg)","a" or "b"=>"1/mmHg",
        "min_deg" or "max_deg" or "ref_deg"=>"°","Vpc0" or "Phi" or "Vextra"=>"mL",
        "start" or "rise" or "fall" or "tau1" or "tau2" or "tau" or "Tmax" or "transition"=>"s",
        "rho" => "kg/m³", "mu" => "Pa·s", _ when key.EndsWith("_s") => "s", _ => ""
    };

    static bool ValidScalar(string key,double number,Block? item)
    {
        if(item!=null && Project.Entry(item.Kind)?["fields"] is JsonObject definitions)
        {
            if(definitions[key] is not JsonObject field || !double.IsFinite(number))return false;
            if(field["type"]?.ToString()=="integer")return number==Math.Truncate(number) && number is >=2 and <=4000;
            return field["domain"]?.ToString() switch
            {
                "signed"=>true, "nonnegative"=>number>=0, "positive"=>number>0, _=>false
            };
        }
        return
        double.IsFinite(number) && (number>0 || key is "P" or "P_pa" or "Pd" or "V0" or "initial_pressure_pa") &&
        (key is not ("M" or "field_stride") || number==Math.Truncate(number) &&
            (key=="M" ? number is >=2 and <=4000 : number is >=1 and <=100000));
    }

    void Inspect(Block? item)
    {
        history.EndGroup();
        Fields.Children.Clear();
        InspectorScroll.ScrollToTop();
        InspectEquations(item);
        invalidField=false;
        RefreshEditing();
        Links.ItemsSource=item==null?graph.Edges:graph.Edges.Where(l=>l.A.Id==item.Id||l.B.Id==item.Id).ToList();
        Heading.Text = item==null?"计算参数":item.Icon.Title+"   ·   "+item.Id;
        NodeHint.Text=item==null?"选择元件查看参数，或编辑全局工况。":item.Right==null?
            "两侧为同一压力节点 p 的接线点。":"in 为入口，out 为出口。悬停端口查看方向。";
        if (item==null)
        {
            var mode=ZeroSolver.Applies(graph)?"0D 周期计算":graph.Settings.ContainsKey("periodic") ? "周期计算" : "瞬态计算";
            Fields.Children.Add(new TextBlock { Text=mode, Margin=new Thickness(4,4,4,8) });
            var edit=new Button { Content="编辑计算参数" };
            edit.Click+=Settings;
            Fields.Children.Add(edit);
            return;
        }
        if(item.Kind==TerminalBoundary.Kind){TerminalInspector(item);return;}
        if(JointNetwork.Pair(item.Kind)){PairInspector(item);return;}
        if(item.IsTree){ShowTreeInspector(item);return;}
        if(item.Kind=="C")NodeHint.Text="左右共用血流端 p。下方 ref 接地或压力边界，未接时参考压力为零。参考压力与外压 Pext 相加。";
        if(item.NoHydraulicPorts)NodeHint.Text=item.Kind=="Z_Cuff"?"当前回路的受压段共用此时程，无需连线。":"通过下方腔室名称关联，无需单独连线。";
        if(item.Kind=="Z_Net")NodeHint.Text="支路之间的隐式连接节点。";
        if(item.Kind=="Ground"){
            NodeHint.Text="接地为 0 mmHg，可连接支路或 C.ref。";
            return;
        }
        if(BoundarySignal.IsSource(item.Kind)){
            NodeHint.Text=item.Kind=="BC_flow"?"正值表示流入。可直接接 C.p 或连接节点，也可接支路。":"可接支路、连接节点或 C.ref。直接向 C.p 供压需经过支路。";
            if(item.Kind=="BC_velocity")NodeHint.Text="轴向速度，仅供 1D 端口。";
            if(!ZeroSolver.Applies(graph)&&!TreeRun.Standalone(graph))NodeHint.Text+=" 耦合时按实际子步读取波形，速度仅用于血管端。";
            BoundarySummary(item);
            var edit=new Button{Content="编辑边界与波形",Style=(Style)FindResource("Outline")};
            edit.Click+=(_,_)=>EditBoundary(item);Fields.Children.Add(edit);return;
        }
        if(item.Kind=="Pressure"&&CanEditBoundary(item)){
            var edit=new Button{Content="编辑边界与波形",Style=(Style)FindResource("Outline")};
            edit.Click+=(_,_)=>EditBoundary(item);Fields.Children.Add(edit);
        }
        if(item.Kind=="Junction"&&ZeroSolver.Applies(graph)){
            NodeHint.Text="连接节点 p。仅耦合使用 P_pa 初猜，独立 0D 根据支路方程求压。";
            return;
        }
        var values=item.Parameters;
        var display=values.DeepClone().AsObject();
        foreach (var (key,value) in display)
        {
            var vessel=item.Kind.EndsWith("1D");
            string unit = Project.Entry(item.Kind)?["fields"]?[key]?["unit"]?.ToString()??Unit(key,vessel);
            var caption=Project.Entry(item.Kind)?["fields"]?[key]?["label"]?.ToString()??FieldTitle(key,vessel);
            Fields.Children.Add(new TextBlock { Text = (caption.Length==0?key:caption+"   "+key)+(unit is "" or "1"?"":"   ("+unit+")"),Foreground=Brushes.SlateGray,FontSize=12,
                Margin=new Thickness(2,6,2,3) });
            if (value is not JsonValue scalar)
            {
                Fields.Children.Add(new TextBlock { Text=value?.ToJsonString(),TextWrapping=TextWrapping.Wrap });
                continue;
            }
            if(ZeroModels.Extended(item.Kind)&&scalar.GetValueKind()==System.Text.Json.JsonValueKind.String){
                var text=new TextBox{Text=value.ToString(),IsReadOnly=key=="activation"};
                text.TextChanged+=(_,_)=>{if(!string.IsNullOrWhiteSpace(text.Text)){values[key]=text.Text;RecordEdit(item.Id+"."+key);}};
                Fields.Children.Add(text);continue;
            }
            if (key=="activation")
            {
                ComboBox options = new() { ItemsSource=
                    new[]{"liang_ventricle","liang_atrium"}, SelectedItem=value.ToString() };
                options.SelectionChanged+=(_,_)=>
                {
                    if (options.SelectedItem is not string choice) return;
                    values[key]=choice;
                    InspectEquations(item);
                    RecordEdit();
                };
                Fields.Children.Add(options);
                continue;
            }
            TextBox field = new() { Uid=key,Text=scalar.ToString(), Padding=new Thickness(5) };
            AddSelectionMenu(field);
            field.LostKeyboardFocus+=(_,_)=>history.EndGroup();
            field.TextChanged+=(_,_) =>
            {
                bool ok = double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double number)
                    && ValidScalar(key,number,item);
                if (ok)
                {
                    bool lawChanged=(key is "beta" or "K" or "L") && (TreeModel.Value(values[key])>0)!=(number>0);
                    if (key is "M" or "field_stride") values[key]=(int)number;
                    else values[key]=number;
                    if(lawChanged)InspectEquations(item);
                    field.ClearValue(Control.BorderBrushProperty);
                }
                else field.BorderBrush=Brushes.Crimson;
                field.Tag=!ok;
                invalidField=Fields.Children.OfType<TextBox>().Any(f=>f.Tag is true);
                Status.Text=invalidField ? "无效输入，切换节点将恢复上次有效值" : "参数已修改";
                if (ok) RecordEdit(item.Id+"."+key);
                else RefreshEditing();
            };
            Fields.Children.Add(field);
        }
    }

    void Configure(object sender,RoutedEventArgs e)
    {
        try
        {
            var choice=MessageBox.Show(this,
                "选择“是”使用随包工具，将清除已保存的外部路径。\n选择“否”设置外部工具。\n选择“取消”保留当前配置。",
                "求解工具",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
            if (choice==MessageBoxResult.Cancel) return;
            if (choice==MessageBoxResult.Yes)
            {
                RuntimeFiles.Verify(RuntimeFiles.Root,default);
                if (File.Exists(Tools.Config)) File.Delete(Tools.Config);
                Message("已切换至随包工具");
                return;
            }
            Tools tools;
            try { tools=Tools.Load(); }
            catch (Exception) { tools=RuntimeFiles.Bundled; }
            string? Pick(string title,string filter,string current)
            {
                OpenFileDialog picker=new() { Title=title, Filter=filter, FileName=File.Exists(current) ? current : "" };
                return picker.ShowDialog(this)==true ? picker.FileName : null;
            }
            var python=Pick("选择 Python 3 解释器","Python|*.exe",tools.Python);
            if (python==null) return;
            var compiler=Pick("选择 EONCardioCoupling 图编译器","Compiler|*.py",tools.Compiler);
            if (compiler==null) return;
            var solver=Pick("选择求解器（仅检查工程时可取消）","Solver|*.exe",tools.Solver);
            new Tools(python,compiler,solver ?? tools.Solver).Save();
            Message("已保存工具路径");
        }
        catch (Exception ex) { Message(ex.Message,true); }
    }

    void ShowFolder(object sender,RoutedEventArgs e)
    {
        try
        {
            string dir = lastRun ?? Path.Combine(Tools.Home,"runs");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute=true });
        }
        catch (Exception ex) { Message(ex.Message,true); }
    }

    void Cancel(object sender,RoutedEventArgs e) => active?.Cancel();

    Task<Result> RunLocal(string route,string dir,Func<Task<Result>> solve,CancellationToken token)
    {
        var model=Path.GetFileName(filename)??graph.Nodes.FirstOrDefault(n=>n.IsTree)?.Id??"未命名工程";
        return Task.Run(async()=>{
            var result=await solve();
            RunArchive.CompleteLocal(dir,route,model,result,token);
            return result;
        },token);
    }

    async void Run(object sender,RoutedEventArgs e)
    {
        if (active!=null) return;
        bool checkOnly = sender==Validate;
        using var job = new CancellationTokenSource();
        SetBusy(job);
        LogPane.Visibility=Visibility.Collapsed;
        try
        {
            if (invalidField) throw new InvalidDataException("请先修正红色输入框");
            graph.ValidateRoute();
            byte[] input;
            var dir=Path.Combine(Tools.Home,"runs",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
            if(TreeRun.Standalone(graph)){
                var body=await Task.Run(()=>{graph.Export(true);return TreeRun.Compile(graph);},job.Token);
                if(checkOnly){Message("血管树拓扑及边界映射检查通过，运行时由求解器检查物理参数");return;}
                input=graph.Export();Message("正在计算 1D 血管树…");
                var solved=await RunLocal("1D",dir,()=>TreeRun.Run(body,input,dir,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();DisplayResult(solved,dir,false,true);Message(solved.Status);return;
            }
            if(ZeroSolver.Applies(graph))
            {
                graph.Export(true);
                var cfg=ZeroSolver.Compile(graph);
                if(checkOnly){Message("0D 端口和支路检查通过，运行时将核对数值参数");return;}
                input=graph.Export();
                Message("正在运行 0D 集总模型…");
                var output=await RunLocal("0D",dir,()=>ZeroSolver.Run(cfg,input,dir,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();
                if(displayed==null&&Cgs.IsChecked!=true)Practical.IsChecked=true;
                DisplayResult(output,dir,false,true);Message(output.Status);
                return;
            }
            var plan=await Task.Run(()=>MixedDrivers.Compile(graph),job.Token);
            var tools=Tools.Load();
            Message("编译工程   "+dir);
            void Report(bool error,string line) => Dispatcher.InvokeAsync(()=>Message(line,error));
            var result=await Task.Run(()=>Runner.Run(tools,plan,dir,checkOnly,Report,job.Token));
            job.Token.ThrowIfCancellationRequested();
            if (result==null) { Message("工程已通过上游编译检查"); return; }
            DisplayResult(result,dir,false);
            Message(result.Status);
        }
        catch (OperationCanceledException) { Message("任务已取消"); }
        catch (Exception ex) { Message(ex.Message,true); }
        finally { SetBusy(null); }
    }

    internal async Task Smoke(Tools tools)
    {
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        string dir=Path.Combine(Path.GetTempPath(),"Studio smoke "+Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var assistant=new AssistantWindow(this,"插入节点参数",SelectedParameters);
        assistant.Show();
        await assistant.Smoke();
        assistant.Close();
        await SmokeEditing(dir);
        var file=Path.Combine(dir,"roundtrip.eon");
        Project.Save(file,graph.Export(true));
        var copy=Graph.Load(file);
        if (copy.Nodes.Count!=5 || copy.Edges.Count!=4 || Editor.Items.Count!=5 || Fields.Children.Count<2)
            throw new InvalidDataException("Graph view not initialized");
        var settings=new SolverDialog(copy.Settings) { Owner=this };
        settings.Show();
        settings.SmokeEdit();
        settings.Close();
        if (copy.Settings.ContainsKey("periodic") || copy.Settings.ContainsKey("coupling"))
            throw new InvalidDataException("Dialog changed the graph before applying");
        copy.Settings=settings.Edited;
        Project.Save(file,copy.Export(true));
        copy=Graph.Load(file);
        if (!JsonNode.DeepEquals(copy.Settings,settings.Edited))
            throw new InvalidDataException("Settings did not survive save and reload");
        await Runner.Run(tools,copy.Export(true),dir,true,(_,_)=>{},default);
        var compiled=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!["settings"]!;
        if (compiled["periodic"]!["phases"]!.GetValue<int>()!=16 ||
            compiled["coupling"]!["linear_solver"]!.GetValue<string>()!="sparse_gmres" ||
            compiled["coupling"]!["gmres_restart"]!.GetValue<int>()!=12 ||
            compiled["coupling"]!["rel_flow_tol"]!.GetValue<double>()!=0 ||
            compiled["coupling"]!["abs_flow_tol_m3_s"]!=null)
            throw new InvalidDataException("Settings missing in compiled graph");
        var edge=copy.Edges[0];
        copy.Disconnect.Execute(edge);
        copy.Connect.Execute(((object)edge.A,(object)edge.B));
        copy.Connect.Execute(((object)edge.B,(object)edge.A));
        if (copy.Edges.Count!=4) throw new InvalidDataException("Connection editing failed");
        copy.Export(true);
        await SmokeResults(dir);
        Directory.Delete(dir,true);
    }
}
