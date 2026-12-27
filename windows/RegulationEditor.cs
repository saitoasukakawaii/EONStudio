using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

// Shared by the terminal inspector and the two-ended load dialog. Its target
// is always the enclosing editor's draft. Opening a legacy file adds no fields.
internal sealed class RegulationEditor:Border
{
    internal readonly CheckBox Toggle=new(){Content="启用末梢调节",FontSize=14,FontWeight=FontWeights.SemiBold};
    internal readonly CheckBox Pulse=new(){Content="计入压力搏动",Margin=new Thickness(0,6,0,4)};
    internal readonly Dictionary<string,TextBox> Inputs=[];
    internal readonly TextBlock Clock=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
    readonly TextBlock hint=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
    readonly StackPanel settings=new(){Margin=new Thickness(0,6,0,0)};
    readonly JsonObject target;
    readonly string property;
    double period;
    readonly Func<double> duration;
    readonly bool readOnly;
    OutletRegulation valid;
    string flowText;
    internal string? Error{get;private set;}
    internal event Action? Edited;
    static Brush ColorOf(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static readonly Brush Ink=ColorOf("#244661"),Teal=ColorOf("#006C67"),Amber=ColorOf("#935200");

    internal RegulationEditor(JsonObject draft,double beat,Func<double> seconds,bool viewOnly=false,string key="regulation"){
        target=draft;property=key;period=beat;duration=seconds;readOnly=viewOnly;
        valid=OutletRegulation.Read(target,property);
        Background=ColorOf("#EFF8F7");BorderBrush=ColorOf("#BEDFDC");BorderThickness=new Thickness(1);
        Padding=new Thickness(10);Margin=new Thickness(0,9,0,8);CornerRadius=new CornerRadius(7);
        var body=new StackPanel();Child=body;
        Toggle.Foreground=Teal;Toggle.IsChecked=valid.Enabled;Toggle.IsEnabled=!viewOnly;
        AutomationProperties.SetAutomationId(Toggle,"RegulationEnabled");
        Toggle.ToolTip="只作用于当前负载。每拍推进半径状态，在指定心拍末按阈值更新阻抗。";
        body.Children.Add(Toggle);body.Children.Add(Clock);body.Children.Add(settings);
        void Field(string name,string label,double initial,string tip){
            var row=new DockPanel{Margin=new Thickness(0,2,0,2)};
            var caption=new TextBlock{Text=label,Width=128,FontSize=12,Foreground=Ink,
                VerticalAlignment=VerticalAlignment.Center,ToolTip=tip};
            var box=new TextBox{Text=BoundarySignal.Format(initial),IsReadOnly=viewOnly,ToolTip=tip,
                FontSize=12,Padding=new Thickness(6,4,5,4),Background=Brushes.White};
            AutomationProperties.SetName(box,label);
            AutomationProperties.SetAutomationId(box,"Regulation_"+name);
            Inputs.Add(name,box);
            row.Children.Add(caption);row.Children.Add(box);settings.Children.Add(row);
            box.TextChanged+=(_,_)=>Change();
        }
        Field("tau","时间常数 τ (s)",valid.Tau,"半径响应时间常数，独立于 Windkessel 的 RC 时间常数。");
        Field("updateCycles","更新间隔 (拍)",valid.UpdateCycles,"0 为自动。每隔 N 个完整心动周期检查一次阻抗，半径变化超过阈值才更新。");
        Field("gain","调节增益",valid.Gain,"范围 0–0.5。限制目标半径相对于基准半径的变化幅度。");
        flowText=(valid.ReferenceFlow*1e6).ToString("G15",System.Globalization.CultureInfo.InvariantCulture);
        Field("referenceFlow","参考流量 (mL/s)",BoundarySignal.Number(flowText),"输入非负流量。0 先取初始稳态流量绝对值，再尝试首个有流量的完整心拍。");
        flowText=Inputs["referenceFlow"].Text;
        Field("radiusTolerance","半径比阈值",valid.RadiusTolerance,"范围 [0, 1)。半径比相对上次生效值的绝对变化须超过此值。");
        Pulse.IsChecked=valid.Pulsatility;Pulse.IsEnabled=!viewOnly;Pulse.Foreground=Ink;
        Pulse.ToolTip="在流量和半径估算的剪切刺激中加入压力最大正斜率与平均压力之比的影响。";
        settings.Children.Add(Pulse);
        settings.Children.Add(new TextBlock{FontSize=12,Foreground=Ink,TextWrapping=TextWrapping.Wrap,
            Text="间隔填 0 自动换算，参考流量填 0 自动估计。"});
        settings.Children.Add(hint);
        Toggle.Checked+=(_,_)=>Change();Toggle.Unchecked+=(_,_)=>Change();
        Pulse.Checked+=(_,_)=>Change();Pulse.Unchecked+=(_,_)=>Change();
        Preview();
    }
    void Change(){
        if(readOnly)return;
        Error=null;
        foreach(var field in Inputs.Values)field.ClearValue(Control.ForegroundProperty);
        TextBox? current=null;
        try{
            double Value(string key){
                current=Inputs[key];
                return BoundarySignal.Number(current.Text);
            }
            if(Toggle.IsChecked==true){
                double n=Value("updateCycles");
                if(n is <0 or >uint.MaxValue||n!=Math.Truncate(n))throw new InvalidDataException("间隔应为非负整数，0 表示自动");
                double tau=Value("tau"),gain=Value("gain"),flow=Value("referenceFlow"),tol=Value("radiusTolerance");
                current=null;
                var next=new OutletRegulation(true,tau,(uint)n,gain,
                    Inputs["referenceFlow"].Text==flowText?valid.ReferenceFlow:flow*1e-6,Pulse.IsChecked==true,tol).Validate();
                next.Interval(period);
                valid=next;
                flowText=Inputs["referenceFlow"].Text;
            }else valid=valid with{Enabled=false};
            target[property]=valid.Encode();
        }catch(Exception ex) when(ex is InvalidDataException or FormatException){
            if(current!=null)current.Foreground=Brushes.Firebrick;
            Error=ex.Message;
        }
        Preview();Edited?.Invoke();
    }
    internal void SetPeriod(double beat){
        period=beat;
        // A valid edit made while the HR field was empty may still be pending.
        if(!readOnly&&Error!=null)Change();else Preview();
    }
    internal void Preview(){
        bool on=Toggle.IsChecked==true;
        settings.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        Clock.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        if(!on)return;
        Clock.Foreground=Teal;hint.Foreground=Ink;
        if(Error!=null){Clock.Foreground=Brushes.Firebrick;Clock.Text=Error;hint.Text="";return;}
        uint n;
        try{n=valid.Interval(period);}
        catch(InvalidDataException e){Clock.Foreground=Brushes.Firebrick;Clock.Text=e.Message;hint.Text="";return;}
        double gap=n*period;
        Clock.Text=$"T = {period:G5} s   ·   τ/T = {valid.Tau/period:G5}\n{(valid.UpdateCycles==0?"自动":"手动")}每 {n} 拍检查一次  ·  {gap:G6} s";
        double total;
        try{total=duration();}catch(InvalidDataException){total=0;}
        var beats=Math.Floor(total/period*(1+16*OutletRegulation.Epsilon));
        var opportunities=Math.Floor(beats/n);
        var tips=new List<string>();
        if(total<=0)tips.Add("请设置有效的计算时长。");
        else if(total<=gap*(1+8*OutletRegulation.Epsilon))tips.Add($"时长需超过 {gap:G6} s 才能观察更新后的波形。");
        else if(valid.Gain==0||valid.RadiusTolerance>=valid.Gain)tips.Add("当前增益和阈值下，阻抗会保持初值。");
        else tips.Add($"本次最多检查 {opportunities:G6} 次，超过阈值才更新。");
        if(gap>valid.Tau)tips.Add("间隔超过 τ，可能漏掉快速变化。");
        if(total<=gap||tips.Count>1||valid.RadiusTolerance>=valid.Gain)hint.Foreground=Amber;
        hint.Text=string.Join(" ",tips);
    }
    internal void EnsureValid(){
        if(Error!=null){BringIntoView();throw new InvalidDataException("末梢调节 · "+Error);}
        if(valid.Enabled)valid.Interval(period);
    }
}
