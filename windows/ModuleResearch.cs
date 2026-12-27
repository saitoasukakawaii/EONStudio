using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

public partial class ModuleDialog
{
    static readonly ModeInfo[] Studies=[
        new("liang-fig5","Liang 2012    图 5 · 端压对照","EONCardio1D","用开放端读图重建射血入口。两组使用相同入口，全反射端未参与入口拟合。各算 6 拍，比较末拍压力与最后三次周期间变化。"),
        new("liang-hold","Liang 2013    图 7c · 55 拍校准对照","EONCardioCoupling","固定协议，使用图 7c 校准过的模型。31 秒起加载，比较第 55 拍的袖带振荡与数字化曲线，检查最后三次周期间变化。计算约需数十分钟，可取消。"),
        new("branch","袖带与下游分叉响应","EONCardio1D","比较正常传压和零传压下的总压差。阈值时差受网格和采样影响。"),
        new("heart-loss","心脏与狭窄闭环","EONWaveAnalysis","55 段动脉第 5 段加入狭窄压降，双向联算 20 拍。"),
        new("lesion","病变与直管对照","EONWaveAnalysis","同一入口和 RCR 负载。中心面积比小于 100% 为狭窄，大于 100% 为扩张。入口 CSV 为 t,q_m3_s。"),
        new("wave","病变三点波分析","EONWaveAnalysis","等间距单周期数据，末端不重复。表头 t,prox_p,mid_p,dist_p，可追加 prox_q,mid_q,dist_q，单位为 s、Pa、m³/s。"),
        new("wave-beat","全周期波分析","EONWaveAnalysis","读取当前单树端口压力和流量。周期内区间数须为整数。可输入测点编号，留空时使用所有端口。"),
        new("wave-track","路径追踪","EONWaveAnalysis","基于当前单入口动脉树的弹性波速，要求完整的阻力或 RCR 末端。测点为所选血管的下游节点编号。")];
    Graph? model;
    Result? signals;
    readonly Dictionary<string,Func<JsonNode?>> values=[];
    readonly Dictionary<string,TextBox> inputs=[];
    readonly Dictionary<string,CheckBox> flags=[];
    readonly List<ComboBox> probes=[];
    internal ModuleDialog(MainWindow owner,string id,Graph graph,Result? result){
        InitializeComponent();Owner=owner;model=graph;signals=result;
        var modes=Items.Concat(Studies).ToArray();
        Mode.ItemsSource=modes;Mode.SelectedItem=modes.Single(m=>m.Id==id);
    }
    void ConfigureStudy(){
        values.Clear();inputs.Clear();flags.Clear();probes.Clear();Extra.Children.Clear();
        if(model==null)return;
        var id=Current.Id;
        Title="EONStudio   ·   "+Current.Title;
        void Caption(string label)=>Extra.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,
            Style=(Style)FindResource("Caption")});
        void Changed()=>InvalidatePlot(this,new RoutedEventArgs());
        void Field(string key,string label,double? initial=null,bool text=false){
            Caption(label);
            var input=new TextBox{Text=initial is double x?BoundarySignal.Format(x):""};
            inputs.Add(key,input);Extra.Children.Add(input);
            input.TextChanged+=(_,_)=>Changed();
            values.Add(key,()=>string.IsNullOrWhiteSpace(input.Text)&&initial==null?null:
                text?JsonValue.Create(input.Text):JsonValue.Create(BoundarySignal.Number(input.Text)));
        }
        void Flag(string key,string label,bool on=false){
            var check=new CheckBox{Content=label,IsChecked=on,Margin=new Thickness(2,10,0,4)};
            flags.Add(key,check);Extra.Children.Add(check);check.Click+=(_,_)=>Changed();
            values.Add(key,()=>JsonValue.Create(check.IsChecked==true));
        }
        void FileField(string key,string label){
            string? path=null;
            var button=new Button{Content=label,Style=(Style)FindResource("Outline"),Margin=new Thickness(0,8,0,0)};
            button.Click+=(_,_)=>{
                if(path!=null){path=null;button.Content=label;Changed();return;}
                var file=new Microsoft.Win32.OpenFileDialog{Filter="采样表|*.csv"};
                if(file.ShowDialog(this)!=true)return;
                path=file.FileName;button.Content="×  "+Path.GetFileName(path);Changed();
            };
            Extra.Children.Add(button);
            values.Add(key,()=>ReadCsv(path));
        }
        void Loss(){
            Field("lossLength","等效长度 (mm)",48);Field("lossPercent","面积损失 (%)",75);
            Field("viscosity","黏度 (mPa·s)",4);Field("kt","分离损失系数 Kt",1.52);
        }
        switch(id){
            case "zero-arm":case "one-arm":case "zero-wrist":case "one-wrist":
                bool arm=id.EndsWith("arm");
                Flag("compare","同时运行 0D / 1D 对照");
                Field("air_ml","参考气量 (mL)",arm?180:70);
                Field("start_s","开始时刻 (s)",1);Field("inflate_s","充气 (s)",2);
                Field("hold_s","平台 (s)",1);Field("deflate_s","放气 (s)",3);
                if(arm)Field("brachial","肱动脉传压系数",1);
                else{Field("radial","桡动脉传压系数",1);Field("ulnar","尺动脉传压系数",.85);}
                break;
            case "fit":
                Field("sigma","压力标准差 (mmHg)",2);Field("cutoff","Δχ² 阈值",5.99);Field("span","中心两侧范围 (%)",5);
                break;
            case "branch":Field("threshold","总压差阈值 (Pa)",10);break;
            case "heart-loss":Field("scale","末端阻力倍率",1);Loss();break;
            case "lesion":case "wave":
                if(id=="lesion"){
                    Field("ratio","中心与正常面积比 (%)",25);Field("length","病变长度 (mm)",48);
                    Field("rp","Rp (mmHg·s/mL)",1.8658);Field("rd","Rd (mmHg·s/mL)",14.0239);
                    Field("compliance","C (mL/mmHg)",.0234);Field("mean","平均流量 (mL/s)",6);Field("period","周期 (s)",1.1);
                    FileField("inlet","导入入口 CSV");
                }else{
                    FileField("model","导入三点 CSV");FileField("reference","导入参考 CSV");
                    if(signals!=null){
                        Flag("useProbes","使用当前结果的三点通道");
                        foreach(var quantity in new[]{"Pa","m³/s"})foreach(var point in new[]{"近端","中心","远端"}){
                            Caption(point+"  ·  "+quantity);
                            var source=signals.Traces.Where(t=>t.Unit==quantity).ToArray();
                            var list=new ComboBox{ItemsSource=source,DisplayMemberPath="Name",MinHeight=32};
                            if(source.Length>probes.Count%3)list.SelectedIndex=probes.Count%3;
                            list.SelectionChanged+=(_,_)=>Changed();probes.Add(list);Extra.Children.Add(list);
                        }
                    }
                    Flag("loss","回放狭窄压降");Loss();
                }
                Field("area","两端参考面积 (mm²)",20);Field("rho","血液密度 (kg/m³)",1060);
                Flag("spectrum","分析频谱",true);Field("speed","共同波速 (m/s)",5);
                Field("bins","谐波数",8);Field("floor","相对幅值阈值",.0001);Field("timing","计时误差 (ms)",0);
                Flag("symmetric","对称散射");break;
            case "wave-track":
                Field("probe","测点节点",2);Field("fraction","相对位置",.5);Field("horizon","追踪时长 (s)",.3);
                Field("floor","幅值阈值",.001);Field("via","途经节点（可选）");break;
            case "wave-beat":
                Field("beat","倒数第几拍",1);Field("nodes","测点编号，逗号分隔",null,true);
                Field("station","绘图节点，例如 n1，留空首站",null,true);
                Field("speed","统一手动波速 (m/s)，留空自动");
                Field("bins","谐波数",8);Field("events","事件筛选阈值",.01);Flag("smooth","平滑处理");
                Field("shoulder","肩峰时间 (ms)");Field("timing","计时误差 (s)");Field("valve","瓣膜关闭时间 (s)");
                Field("tau","历史时间常数 (s)");Field("pout","下游压力 (Pa)",0);
                Field("rcR","储库阻力 (Pa·s/m³)");Field("rcC","顺应性 (m³/Pa)");Field("rcInf","远端压力 (Pa)",0);
                Field("rcInitial","初始压力 (Pa)",10000);Field("distance","自定义路径长度 (m)");
                Field("up","上游节点");Field("down","下游节点");break;
        }
    }
    static string? ReadCsv(string? path){
        if(path==null)return null;
        if(new FileInfo(path).Length>2000000)throw new InvalidDataException("CSV 超过 2 MB");
        return File.ReadAllText(path);
    }
    internal void SelectProbes()=>flags["useProbes"].IsChecked=true;
    internal JsonObject? ReadRequest(double factor,string? csv){
        if(model==null||values.Count==0)return null;
        string id=Current.Id;
        var body=new JsonObject{["kind"]=id=="lesion"?"periodic":id};
        foreach(var (key,read) in values)if(read() is JsonNode value)body[key]=value;
        if(id=="fit")body["model"]=ReadCsv(csv);
        if(id.StartsWith("zero-")||id.StartsWith("one-"))body["peak"]=factor;
        if(body["useProbes"]?.GetValue<bool>()==true){
            var list=probes.Select(b=>b.SelectedItem as Trace).ToArray();
            body["model"]=NetworkAnalysis.Three(list,BoundaryPorts.Period(model));
        }
        if(id is "wave-track" or "wave-beat")NetworkAnalysis.Prepare(body,model,signals);
        return body;
    }
    static async Task<Results> Analyze(JsonObject body,string dir,CancellationToken token){
        var result=await DesktopWorker.Run("research",body,dir,token);
        return result.Deserialize<Results>()??throw new InvalidDataException("分析结果为空");
    }
}
