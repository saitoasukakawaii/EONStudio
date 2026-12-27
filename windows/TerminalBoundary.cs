using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

// A one-port load on the main canvas uses the same {kind,params} contract as
// an internal tree outlet. It owns no time grid and has no downstream 0D port.
internal sealed partial class TerminalBoundary:Window
{
    internal static void CheckPort(Block vessel,Port end){
        if(!JointNetwork.Vessel(vessel)||(vessel.IsTree?end.Inlet:end.Name!="out"))
            throw new InvalidDataException("1D 出口负载只能连接一个血管出口");
    }
    internal static double DurationOf(Graph graph){
        if(!TreeRun.Standalone(graph))return MixedRegulation.Duration(graph.Settings,BoundaryPorts.Period(graph));
        var first=graph.Nodes.FirstOrDefault(b=>b.IsTree);
        var seconds=first==null?graph.Settings["duration_s"]:TreeModel.Trial(first.Parameters)["duration"];
        return seconds==null?.02:TreeModel.Value(seconds);
    }
    internal JsonObject Values{get;private set;}
    internal readonly ComboBox Picker=new(){Height=32,DisplayMemberPath="Value",SelectedValuePath="Key"};
    internal RegulationEditor Regulation{get;private set;}=null!;
    readonly StackPanel body=new();
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
    readonly Button apply=new(){Content="应用到工作台",IsDefault=true};
    readonly Dictionary<TextBox,string> invalid=[];
    readonly Dictionary<string,JsonObject> drafts=[];
    readonly string name,route;
    readonly double period,duration;
    readonly bool readOnly;
    readonly bool coupled;
    bool changing;
    string Model=>Values["kind"]!.ToString();
    JsonObject Parameters=>Values["params"]!.AsObject();

    internal TerminalBoundary(Window owner,Graph graph,Block block,bool viewOnly=false){
        Owner=owner;name=block.Id;readOnly=viewOnly;coupled=!TreeRun.Standalone(graph);
        Values=block.Parameters.DeepClone().AsObject();Check(Values);
        duration=DurationOf(graph);period=BoundaryPorts.Period(graph);
        Title="1D 出口负载   /   "+name+"   ·   EONStudio";
        Width=478;MinWidth=395;Height=Math.Min(810,SystemParameters.WorkArea.Height-42);MinHeight=400;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");FontSize=13;Background=Brushes.White;
        Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)};
        var panel=new DockPanel();
        Content=new Border{Background=Brushes.White,Padding=new Thickness(20,16,16,16),Child=panel};
        void Add(FrameworkElement item,Dock side=Dock.Top){DockPanel.SetDock(item,side);panel.Children.Add(item);}
        Add(new TextBlock{Text="1D 出口负载   /   "+name,FontSize=17,FontWeight=FontWeights.SemiBold,Foreground=(Brush)FindResource("Ink")});
        var peer=TreeRun.Peers(graph,name,"p").SingleOrDefault();
        route=(peer?.Label??"等待连接血管出口")+"   →   "+name+"   →   远端压力";
        Add(new TextBlock{Text=route,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,12),Foreground=(Brush)FindResource("Muted")});
        Picker.ItemsSource=TreeModel.Loads.Where(p=>OutletRegulation.Supports(p.Key)&&p.Value!["paired"]!.GetValue<bool>()==false)
            .ToDictionary(p=>p.Key,p=>p.Value!["title"]!.ToString());
        Picker.SelectedValue=Model;Picker.IsEnabled=!readOnly;
        AutomationProperties.SetName(Picker,"选择 1D 出口负载");
        Picker.SelectionChanged+=(_,_)=>{
            if(changing||Picker.SelectedValue is not string next||next==Model)return;
            if(!Valid()){
                changing=true;Picker.SelectedValue=Model;changing=false;return;
            }
            // A change of hydraulic model preserves the outlet's slow clock.
            var slow=Parameters["regulation"]?.DeepClone();
            drafts[Model]=Values;
            Values=drafts.GetValueOrDefault(next)??Create(next);
            if(slow==null)Parameters.Remove("regulation");else Parameters["regulation"]=slow;
            RenderFields();
        };
        Add(Picker);
        var actions=new DockPanel{Margin=new Thickness(0,11,0,0)};
        apply.Style=(Style)FindResource("Primary");apply.Visibility=readOnly?Visibility.Collapsed:Visibility.Visible;
        apply.Click+=(_,_)=>{if(Valid())DialogResult=true;};
        var cancel=new Button{Content=readOnly?"关闭":"取消",IsCancel=true,Margin=new Thickness(5,0,5,0)};
        DockPanel.SetDock(apply,Dock.Right);DockPanel.SetDock(cancel,Dock.Right);
        actions.Children.Add(apply);actions.Children.Add(cancel);actions.Children.Add(status);Add(actions,Dock.Bottom);
        body.Margin=new Thickness(0,2,7,5);
        panel.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body});
        RenderFields();
    }
    bool Valid(){
        string? error=Regulation.Error??invalid.Values.FirstOrDefault();
        if(error==null)try{Check(Values);}catch(InvalidDataException e){error=e.Message;}
        apply.IsEnabled=error==null;
        status.Text=error??(readOnly?"双击主画布负载可编辑":$"计算时长 {duration:G6} s   ·   SI 参数");
        status.Foreground=error==null?(Brush)FindResource("Muted"):Brushes.Firebrick;
        return error==null;
    }
    void RenderFields(){
        body.Children.Clear();invalid.Clear();
        Regulation=new RegulationEditor(Parameters,period,()=>duration,readOnly);
        Regulation.Edited+=()=>Valid();body.Children.Add(Regulation);
        if(LoadDialog.Supports(Model)){
            string title=Model=="multiWK"?$"多支路 WK  ·  {Parameters["sections"]!.AsArray().Count} 条支路":
                "单端小血管树  ·  "+(Parameters["convolution"]?.ToString()=="impedance"?"阻抗 Z":"导纳 Y");
            body.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,5)});
            var details=new Button{Content="结构示意与参数",Style=(Style)FindResource("Outline")};
            details.Click+=(_,_)=>{
                if(!Valid())return;
                var dialog=new LoadDialog(this,Model,Parameters,name,route,readOnly,period,duration,coupled);
                dialog.AllSingles.Visibility=Visibility.Collapsed;
                if(dialog.ShowDialog()==true&&!readOnly){Values["params"]=dialog.Values.DeepClone();RenderFields();}
            };
            body.Children.Add(details);
        }else{
            if(Model=="RCRL")body.Children.Add(new TextBlock{Text="Rp 串联 C ∥ (Rd + I)，仅调节 Rd。",Margin=new Thickness(0,4,0,8)});
            foreach(var (key,spec) in TreeModel.Loads[Model]!["fields"]!.AsObject()){
                var line=new DockPanel{Margin=new Thickness(0,4,0,4)};
                string label=$"{spec!["label"]} {key}  ({spec["unit"]})";
                line.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Width=209,FontSize=12});
                var box=new TextBox{IsReadOnly=readOnly,Text=Parameters[key]!.ToString()};
                AutomationProperties.SetName(box,label);
                box.TextChanged+=(_,_)=>{
                    try{
                        Parameters[key]=BoundarySignal.Number(box.Text);
                        invalid.Remove(box);box.ClearValue(Control.ForegroundProperty);
                    }catch(InvalidDataException){
                        invalid[box]="请检查 "+key;box.Foreground=Brushes.Firebrick;
                    }
                    Valid();
                };
                line.Children.Add(box);body.Children.Add(line);
            }
        }
        Valid();
    }
}

public partial class MainWindow
{
    void TerminalInspector(Block block){
        NodeHint.Text="接在一个 1D 血管出口。双击可选择模型并设置本出口的末梢调节。";
        var button=new Button{Content="编辑出口负载与末梢调节",Style=(Style)FindResource("Primary"),Margin=new Thickness(0,9,0,8)};
        button.Click+=(_,_)=>EditTerminal(block);Fields.Children.Add(button);
        string kind=block.Parameters["kind"]!.ToString();
        var reg=OutletRegulation.Read(block.Parameters["params"]!.AsObject());
        string label=reg.Enabled?$"调节已启用   ·   τ {reg.Tau:G5} s\n每 {reg.Interval(BoundaryPorts.Period(graph))} 拍检查一次":"调节未启用";
        Fields.Children.Add(new TextBlock{Text=TreeModel.Loads[kind]!["title"]+"\n"+label,TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(4),Foreground=reg.Enabled?Brushes.Teal:Brushes.SlateGray});
    }
    void EditTerminal(Block item){
        if(active!=null||invalidField||!graph.Nodes.Contains(item))return;
        try{
            var dialog=new TerminalBoundary(this,graph,item);
            if(dialog.ShowDialog()==true)ApplyBoundary(item,dialog.Values);
        }catch(Exception ex){Message(ex.Message,true);}
    }
}
