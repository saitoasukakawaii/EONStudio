using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

internal partial class LoadDialog : Window
{
    readonly string kind;
    readonly JsonObject meta;
    readonly JsonArray? sections;
    readonly Dictionary<TextBox,string> errors=[];
    readonly bool readOnly;
    bool changing;
    int selected;
    internal JsonObject Values {get;}
    internal RegulationEditor Regulation {get;}
    internal static bool Supports(string? kind)=>kind is "singleTree" or "pairedTree" or "multiWK" or "pairedMultiWK";
    internal static LoadDialog ForPair(Window owner,Graph graph,Block node,bool viewOnly=false){
        string PortName(string end,string fallback){
            var peers=TreeRun.Peers(graph,node.Id,end);
            return peers.Count==0?fallback+"（未连接）":string.Join("、",peers.Select(p=>p.Id+"."+p.Name));
        }
        string route=PortName("in","动脉出口")+"   →   "+node.Id+"   →   "+PortName("out","静脉入口");
        return new LoadDialog(owner,node.Kind[3..],node.Parameters,node.Id,route,viewOnly,
            BoundaryPorts.Period(graph),TerminalBoundary.DurationOf(graph),!TreeRun.Standalone(graph));
    }

    public LoadDialog(Window owner,string model,JsonObject parameters,string name,string route,bool viewOnly=false,
                      double period=.8,double duration=.02,bool coupled=false)
    {
        InitializeComponent();
        Owner=owner;kind=model;readOnly=viewOnly;
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-32);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-42);
        Values=parameters.DeepClone().AsObject();
        meta=TreeModel.Loads[kind]!.AsObject();
        sections=Values["sections"] as JsonArray;
        string title=kind switch {
            "pairedMultiWK"=>"动静脉 WK","pairedTree"=>"配对结构树",
            "multiWK"=>"多支路 WK",_=>"单端小血管树"};
        Heading.Text=title+"   /   "+name;
        Title=Heading.Text+"   ·   EONStudio";
        Route.Text=route;Route.ToolTip=route;
        Explanation.Text=kind switch {
            "pairedMultiWK"=>"两端流量均以流入微循环为正。各支路由 wa × Qa + wv × Qv 驱动，支路压降 p 按相同权重叠加到两端。点击支路可查看参数。",
            "multiWK"=>"近端阻力 Rp 与各单元串联，端口总压降为各段压降之和。点击支路可查看参数。",
            "pairedTree"=>"红色动脉逐级分叉，叶端直接接入对应的蓝色静脉，再逐级汇合。图中只展开前几级，长度不按比例。",
            _=>"红色动脉逐级分叉，叶端通向同一远端压力。图中只展开前几级，长度不按比例。"};
        Regulation=new RegulationEditor(Values,period,()=>duration,viewOnly);
        RegulationSlot.Children.Add(Regulation);
        Regulation.Edited+=Refresh;
        if(kind=="singleTree")InitConvolution(coupled);
        Fields(Common,Values,meta["fields"]!.AsObject());
        if(sections!=null){
            Sections.Visibility=Visibility.Visible;
            Picker.SelectionChanged+=(_,_)=>{
                if(changing||Picker.SelectedIndex<0)return;
                if(errors.Count>0){
                    changing=true;Picker.SelectedIndex=selected;changing=false;
                    errors.Keys.First().Focus();return;
                }
                Switch(Picker.SelectedIndex);
            };
            Diagram.Choose=i=>{Picker.SelectedIndex=i;Picker.BringIntoView();};
            Add.Click+=(_,_)=>Resize(true);Remove.Click+=(_,_)=>Resize(false);
            Switch(0);
        }else Refresh();
        if(readOnly)Apply.Visibility=Visibility.Collapsed;
        Apply.Click+=(_,_)=>{if(Valid())DialogResult=true;};
    }

    void InitConvolution(bool coupled){
        ConvolutionPanel.Visibility=Visibility.Visible;
        Convolution.IsEnabled=Adaptive.IsEnabled=AllSingles.IsEnabled=!readOnly;
        Convolution.SelectedIndex=Values["convolution"]?.ToString()=="impedance"?1:0;
        var tol=Values["tailTolerance"]==null?0:TreeModel.Value(Values["tailTolerance"]);
        Adaptive.IsChecked=tol>0;
        Tolerance.Text=BoundarySignal.Format(tol>0?tol:1e-4);
        if(coupled){
            Adaptive.IsEnabled=Tolerance.IsEnabled=false;
            TailHint.Text="耦合计算按实际步长保留卷积历史，自动检查核精度。此处的尾项容差只用于独立或联合 1D 计算。";
            Convolution.SelectionChanged+=(_,_)=>{Values["convolution"]=Convolution.SelectedIndex==1?"impedance":"admittance";Refresh();};
            return;
        }
        void Update(){
            bool adaptive=Adaptive.IsChecked==true;
            Tolerance.IsEnabled=adaptive&&!readOnly;
            TailHint.Text=adaptive?"按每个出口的卷积核选择历史长度。相对尾项容差建议从 0.0001 开始，需与完整历史核对波形。":"保留完整历史，适用于基准计算。";
            errors.Remove(Tolerance);
            Tolerance.ClearValue(ForegroundProperty);
            Values["convolution"]=Convolution.SelectedIndex==1?"impedance":"admittance";
            try{
                double value=adaptive?BoundarySignal.Number(Tolerance.Text):0;
                if(adaptive && !(value is >0 and <=.01))throw new InvalidDataException();
                Values["tailTolerance"]=value;
            }catch(Exception e) when(e is InvalidDataException or FormatException){
                errors[Tolerance]="相对尾项容差须大于 0 且不超过 0.01";
                Tolerance.Foreground=Brushes.Firebrick;
            }
        }
        Update();
        Convolution.SelectionChanged+=(_,_)=>{Update();Refresh();};
        Adaptive.Checked+=(_,_)=>{Update();Refresh();};
        Adaptive.Unchecked+=(_,_)=>{Update();Refresh();};
        Tolerance.TextChanged+=(_,_)=>{Update();Refresh();};
    }

    void Fields(Panel panel,JsonObject data,JsonObject specs)
    {
        foreach(var (key,description) in specs){
            var field=description!;
            string label=field["label"]!.ToString(),unit=field["unit"]!.ToString();
            var line=new DockPanel{Margin=new Thickness(0,3,0,3),MinHeight=33};
            var caption=new StackPanel{Width=157,VerticalAlignment=VerticalAlignment.Center};
            caption.Children.Add(new TextBlock{Text=label,Foreground=(Brush)FindResource("Ink"),TextWrapping=TextWrapping.Wrap});
            caption.Children.Add(new TextBlock{Text=unit is "" or "1"?key:key+"   ·   "+unit,FontSize=11,Foreground=(Brush)FindResource("Muted")});
            line.Children.Add(caption);panel.Children.Add(line);
            if(field["type"]!.ToString()=="boolean"){
                var toggle=new CheckBox{IsChecked=data[key]!.GetValue<bool>(),IsEnabled=!readOnly,VerticalAlignment=VerticalAlignment.Center};
                AutomationProperties.SetName(toggle,label);
                toggle.Click+=(_,_)=>{data[key]=toggle.IsChecked==true;Refresh();};
                line.Children.Add(toggle);continue;
            }
            var box=new TextBox{Text=data[key]!.ToString(),IsReadOnly=readOnly,ToolTip=label+"  "+unit,FontSize=12};
            AutomationProperties.SetName(box,label+" "+key);
            box.TextChanged+=(_,_)=>{
                try{
                    double n=BoundarySignal.Number(box.Text);
                    var domain=field["domain"]?.ToString();
                    if(domain=="positive"&&n<=0||domain=="nonnegative"&&n<0||
                       field["max"]!=null&&n>TreeModel.Value(field["max"]))throw new InvalidDataException();
                    data[key]=n;errors.Remove(box);box.ClearValue(ForegroundProperty);
                }catch(Exception ex) when(ex is InvalidDataException or FormatException){
                    errors[box]="请检查"+label+"（"+key+"）的取值";
                    box.Foreground=Brushes.Firebrick;
                }
                Refresh();
            };
            line.Children.Add(box);
        }
    }
    void Switch(int index){
        changing=true;
        selected=index;
        if(Picker.Items.Count!=sections!.Count)
            Picker.ItemsSource=Enumerable.Range(1,sections.Count).Select(i=>$"支路 {i}  /  {sections.Count}").ToArray();
        Picker.SelectedIndex=index;
        Branch.Children.Clear();
        Fields(Branch,sections[index]!.AsObject(),meta["section"]!.AsObject());
        changing=false;Refresh();
    }
    void Resize(bool add){
        if(errors.Count!=0||readOnly||sections==null)return;
        if(add&&sections.Count<64)sections.Add(sections[^1]!.DeepClone());
        else if(!add&&sections.Count>1)sections.RemoveAt(sections.Count-1);
        else return;
        Switch(add?sections.Count-1:Math.Min(selected,sections.Count-1));
    }
    bool Valid(){
        string? error=Regulation.Error??errors.Values.FirstOrDefault();
        if(error==null){
            try{TreeModel.CheckLoad(kind,Values);}
            catch(InvalidDataException ex){error=ex.Message;}
        }
        Apply.IsEnabled=error==null;
        Hint.Foreground=error==null?(Brush)FindResource("Muted"):Brushes.Firebrick;
        Hint.Text=error??(readOnly?"外接负载只读，请在主画布双击对应模块修改。":
            sections!=null?"可在右侧选择任意支路。示意图中省略的支路仍参与求解。":"调整分叉参数可预览树形。应用后才会写入当前模型。");
        return error==null;
    }
    void Refresh(){
        if(sections!=null){
            Add.IsEnabled=!readOnly&&errors.Count==0&&sections.Count<64;
            Remove.IsEnabled=!readOnly&&errors.Count==0&&sections.Count>1;
            Badge.Text=$"{sections.Count} 条支路";
        }else Badge.Text=kind=="pairedTree"?"动脉 → 静脉":$"Pout   {TreeModel.Value(Values["Pout"]):G5} Pa";
        if(Valid())Diagram.Update(kind,Values,selected);
    }
}
