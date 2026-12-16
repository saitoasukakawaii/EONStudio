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
        InitializeEditing();
        AddSelectionMenu(Log);
        AddSelectionMenu(Errors);
        Palette.ItemsSource = Project.Catalog.Where(p=>p.Key!="Network1D").Select(p=>p.Key);
        Palette.SelectedItem = "Vessel1D";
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
        var snapshot=node.Parameters.ToJsonString();
        bool Apply(ParameterEdit edit)
        {
            var key=edit.Parameter;
            if(active!=null||invalidField||!graph.Nodes.Contains(node)||snapshot!=node.Parameters.ToJsonString()||
                node.Parameters[key] is not JsonValue value||
                !double.TryParse(value.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var before)||
                before!=edit.Before||!ValidScalar(key,edit.After))return false;
            Tree.SelectedItem=node;
            if(key=="M")node.Parameters[key]=(int)edit.After;
            else node.Parameters[key]=edit.After;
            RecordEdit();Inspect(node);return true;
        }
        AssistantWindow.Open(this,"插入节点参数",SelectedParameters)
            .AskAbout(node.Label+"  "+snapshot,node.Label,edit=>Task.FromResult(Apply(edit)));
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
        ? block.Kind+"  "+block.Parameters.ToJsonString() : "");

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

    void BindGraph(Graph next,string? selected)
    {
        graph.ConnectionsChanged-=RecordConnections;
        graph=next;
        graph.ConnectionsChanged+=RecordConnections;
        invalidSnapshot=false;
        Tree.ItemsSource=graph.Nodes;
        Links.ItemsSource=graph.Edges;
        Editor.DataContext=graph;
        Tree.SelectedItem=graph.Nodes.FirstOrDefault(n=>n.Id==selected)
            ?? graph.Nodes.FirstOrDefault(n=>n.Kind=="Vessel1D") ?? graph.Nodes.FirstOrDefault();
        Inspect(Tree.SelectedItem as Block);
        ModelTab.IsActive=true;
        ClearChart();
    }

    void UndoEdit(object sender,RoutedEventArgs e) => NavigateHistory(false);
    void RedoEdit(object sender,RoutedEventArgs e) => NavigateHistory(true);

    void FitLater() => Dispatcher.InvokeAsync(() =>
    {
        if (graph.Nodes.Count>0 && Editor.IsVisible) Editor.FitToScreen();
    },DispatcherPriority.ContextIdle);

    void Fit(object sender,RoutedEventArgs e) { ModelTab.IsActive = true; FitLater(); }

    void Message(string text, bool error = false)
    {
        Status.Text = text;
        var box = error ? Errors : Log;
        if (box.Text.Length > 80000) box.Text = box.Text[^50000..];
        box.AppendText($"[{DateTime.Now:HH:mm:ss}]  {text}\n");
        box.ScrollToEnd();
        if (error) ErrorTab.IsActive = true;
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
            if (Discard()) LoadGraph(next,sample ? null : path);
        }
        catch (Exception ex) { Message(ex.Message,true); }
    }
    void ForkExample(object sender,RoutedEventArgs e) => ReadFile(Project.Asset("fork.eon"),true);
    void Example(object sender,RoutedEventArgs e) => ReadFile(Project.Asset("pulse.eon"),true);
    void Open(object sender,RoutedEventArgs e)
    {
        OpenFileDialog dialog = new() { Filter="EON v2|*.eon" };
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
                SaveFileDialog dialog = new() { Filter="EON v2|*.eon", DefaultExt=".eon" };
                if (dialog.ShowDialog(this)!=true) return false;
                path = dialog.FileName;
            }
            var bytes = graph.Export();
            Project.Save(path,bytes);
            history.Record(bytes);
            history.MarkSaved();
            invalidSnapshot=false;
            filename=path;
            ClearDraft();
            RefreshEditing();
            Message("已保存 "+path);
            return true;
        }
        catch (Exception ex) { Message(ex.Message,true); return false; }
    }

    void Add(object sender,RoutedEventArgs e)
    {
        if (graph.Nodes.Count>=256) { Message("已达到 256 个节点上限",true); return; }
        string kind = (string)Palette.SelectedItem;
        int i=1;
        while (graph.Nodes.Any(n=>n.Id==kind+i)) i++;
        var position = Editor.ViewportLocation + (Vector)Editor.ViewportSize/2 - new Vector(74,40);
        while (graph.Nodes.Any(n=>(n.Location-position).Length<40)) position+=new Vector(24,55);
        var block = new Block(kind+i,kind,position);
        graph.Nodes.Add(block);
        RecordEdit();
        Tree.SelectedItem = block;
        ModelTab.IsActive = true;
        FitLater();
    }

    void Remove(object sender,RoutedEventArgs e)
    {
        if (Tree.SelectedItem is Block item) { graph.Delete(item); RecordEdit(); }
    }
    void Unlink(object sender,RoutedEventArgs e)
    {
        if (Links.SelectedItem is Link line) graph.Disconnect.Execute(line);
    }
    void SelectBlock(object sender,SelectionChangedEventArgs e) => Inspect(Tree.SelectedItem as Block);
    void Settings(object sender,RoutedEventArgs e)
    {
        if (invalidField) { Message("请先修正红色输入框",true); return; }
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

    static string Unit(string key,bool vessel) => key switch
    {
        "P" => "mmHg", "Pd" or "Pinit" or "P_pa" or "initial_pressure_pa" => "Pa",
        "E" => "Pa", "R0" or "h0" => "m", "V0" or "Vinit" => "mL",
        "L" when vessel => "m", "Rp" or "Rd" when vessel => "m",
        "L" => "mmHg·s²/mL", "R" or "Rp" or "Rd" => "mmHg·s/mL",
        "C" => "mL/mmHg", "Ep" or "Ea" => "mmHg/mL", "hr" => "bpm",
        "rho" => "kg/m³", "mu" => "Pa·s", _ when key.EndsWith("_s") => "s", _ => ""
    };

    static bool ValidScalar(string key,double number) =>
        double.IsFinite(number) && (number>0 || key is "P" or "P_pa" or "Pd" or "V0" or "initial_pressure_pa") &&
        (key is not ("M" or "field_stride") || number==Math.Truncate(number) &&
            (key=="M" ? number is >=2 and <=4000 : number is >=1 and <=100000));

    void Inspect(Block? item)
    {
        history.EndGroup();
        Fields.Children.Clear();
        invalidField=false;
        RefreshEditing();
        Heading.Text = item?.Label ?? "计算参数";
        if (item==null)
        {
            var mode=graph.Settings.ContainsKey("periodic") ? "周期计算" : "瞬态计算";
            Fields.Children.Add(new TextBlock { Text=mode, Margin=new Thickness(4,4,4,8) });
            var edit=new Button { Content="编辑计算参数" };
            edit.Click+=Settings;
            Fields.Children.Add(edit);
            return;
        }
        var values=item.Parameters;
        var display=values.DeepClone().AsObject();
        foreach (var (key,value) in display)
        {
            string unit = Unit(key,item.Kind.EndsWith("1D"));
            Fields.Children.Add(new TextBlock { Text = key + (unit.Length>0 ? "   ["+unit+"]" : ""),
                Margin=new Thickness(2,6,2,3) });
            if (value is not JsonValue scalar)
            {
                Fields.Children.Add(new TextBlock { Text=value?.ToJsonString(),TextWrapping=TextWrapping.Wrap });
                continue;
            }
            if (key=="activation")
            {
                ComboBox options = new() { ItemsSource=
                    new[]{"liang_ventricle","liang_atrium"}, SelectedItem=value.ToString() };
                options.SelectionChanged+=(_,_)=>
                {
                    if (options.SelectedItem is not string choice) return;
                    values[key]=choice;
                    RecordEdit();
                };
                Fields.Children.Add(options);
                continue;
            }
            TextBox field = new() { Text=scalar.ToString(), Padding=new Thickness(5) };
            AddSelectionMenu(field);
            field.LostKeyboardFocus+=(_,_)=>history.EndGroup();
            field.TextChanged+=(_,_) =>
            {
                bool ok = double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double number)
                    && ValidScalar(key,number);
                if (ok)
                {
                    if (key is "M" or "field_stride") values[key]=(int)number;
                    else values[key]=number;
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

    async void Run(object sender,RoutedEventArgs e)
    {
        if (active!=null) return;
        bool checkOnly = sender==Validate;
        using var job = new CancellationTokenSource();
        SetBusy(job);
        LogTab.IsActive=true;
        try
        {
            if (invalidField) throw new InvalidDataException("请先修正红色输入框");
            var input=graph.Export(true);
            var tools=Tools.Load();
            var dir=Path.Combine(Tools.Home,"runs",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
            lastRun=dir;
            ClearChart();
            Message("编译工程   "+dir);
            void Report(bool error,string line) => Dispatcher.InvokeAsync(()=>Message(line,error));
            var result=await Task.Run(()=>Runner.Run(tools,input,dir,checkOnly,Report,job.Token));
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
