using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

internal sealed partial class TreeWindow
{
    void GeometryActions(JsonObject vessel){
        Heading("几何与连接");
        if(vessel["vesselType"]?.ToString()!="vein")
            details.Children.Add(Button("狭窄、动脉瘤与 3D 管腔",EditShape,"Outline"));
        foreach(var end in ports.Where(p=>p.Label==current&&Linked(p)==null)){
            var action=Button(end.Inlet?"在入口汇聚  ·  自定义 N → M":"从出口分叉  ·  自定义 N → M",()=>Junction(end),"Outline");
            action.Margin=new Thickness(2,7,0,0);details.Children.Add(action);
        }
    }
    Window Popup(string title,StackPanel body)=>new(){Owner=this,Title=title,Content=body,
        WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=445,SizeToContent=SizeToContent.Height,
        FontFamily=FontFamily,Background=Brushes.White,Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)}};
    internal static JsonObject CopyBoundary(JsonObject source,JsonObject? target,bool copyRegulation){
        var result=source.DeepClone().AsObject();
        result.Remove("linkedRcr");
        if(target?["linkedRcr"] is JsonObject linked)result["linkedRcr"]=linked.DeepClone();
        if(copyRegulation)return result;
        var previous=target?["load"]?["params"];
        if(OutletRegulation.Supports(result["load"]?["kind"]?.ToString())){
            var values=result["load"]!["params"]!.AsObject();
            values.Remove("regulation");
            if(previous?["regulation"]!=null)values["regulation"]=previous["regulation"]!.DeepClone();
        }else if(OutletRegulation.Active(previous)){
            throw new InvalidDataException("所选出口中含有已启用调节的负载。请取消勾选这些出口或先关闭调节。");
        }
        return result;
    }
    void Batch(Terminal source){
        Flush();
        var host=new StackPanel{Margin=new Thickness(18)};
        var dialog=Popup("批量指定边界  ·  "+source.Name,host);
        var all=new CheckBox{Content="选择全部同类未连接端口",Margin=new Thickness(5,0,0,8)};
        var list=new StackPanel();
        var options=ports.Where(p=>p.Inlet==source.Inlet&&p.Key!=source.Key&&Linked(p)==null)
            .ToDictionary(p=>p.Key,p=>new CheckBox{Content=p.ToString(),Margin=new Thickness(5)});
        if(options.Count==0)throw new InvalidDataException("没有可复制的同类端口");
        foreach(var item in options.Values)list.Children.Add(item);
        all.Click+=(_,_)=>{foreach(var item in options.Values)item.IsChecked=all.IsChecked;};
        host.Children.Add(all);host.Children.Add(new ScrollViewer{MaxHeight=360,Content=list});
        var include=new CheckBox{Content="同时覆盖调节开关和参数",Margin=new Thickness(5,9,0,9),
            ToolTip="默认保留目标出口各自的调节设置。勾选后用本出口的调节设置覆盖所选出口。"};
        if(OutletRegulation.Supports(states[source.Key]["load"]?["kind"]?.ToString()))host.Children.Add(include);
        host.Children.Add(Button("覆盖勾选的边界",()=>dialog.DialogResult=true,"Primary"));
        if(dialog.ShowDialog()!=true)return;
        var copies=options.Where(o=>o.Value.IsChecked==true).ToDictionary(o=>o.Key,
            o=>CopyBoundary(states[source.Key],states.GetValueOrDefault(o.Key),include.IsChecked==true));
        foreach(var (key,copy) in copies)states[key]=copy;
        RefreshList();
        Tip($"已更新 {copies.Count} 个端口。应用到工作台后可撤销。");
    }
    void Junction(Terminal end){
        Flush();
        var panel=new StackPanel{Margin=new Thickness(22)};
        var dialog=Popup("自定义连接  ·  "+end.Name,panel);
        var input=new TextBox{Text=end.Inlet?"2":"1"};var output=new TextBox{Text=end.Inlet?"1":"2"};
        panel.Children.Add(Text("流入支数"));panel.Children.Add(input);panel.Children.Add(Text("流出支数"));panel.Children.Add(output);
        panel.Children.Add(Text("包括当前血管，合计 3–64 端。超过四端会插入真实的 Link 短管。新支管继承当前血管几何，须核对边界与材料。",13,"#476787"));
        panel.Children.Add(Button("生成支管",()=>dialog.DialogResult=true,"Primary"));
        if(dialog.ShowDialog()==true)Branch(end,int.Parse(input.Text),int.Parse(output.Text));
    }
    internal void Branch(Terminal end,int n,int m){
        if(n is <1 or >63||m is <1 or >63||n+m is <3 or >64||Linked(end)!=null)
            throw new InvalidDataException("请使用未外接的端口，至少一进一出，合计 3–64 端");
        int links=Math.Max(0,(n+m-3)/2);
        if(Vessels.Count+n+m-1+links>256)throw new InvalidDataException("生成后超过 256 段上限");
        var prototype=Vessel(end.Label);var next=NewId();
        var labels=Vessels.Select(Id).ToHashSet();
        var chain=new int[links+1];
        for(int i=0;i<=links;i++)chain[i]=i==(end.Inlet?links:0)?end.Number:next++;
        var added=new List<JsonObject>();
        void Segment(string prefix,int a,int b){
            int seq=1;while(!labels.Add(prefix+seq))seq++;
            var part=prototype.DeepClone().AsObject();part["label"]=prefix+seq;
            part.Remove("inlet");part.Remove("outletType");part["sn"]=a;part["tn"]=b;
            if(prefix=="Link"){part["L"]=.001;part["M"]=2;}
            added.Add(part);
        }
        for(int i=0;i<links;i++)Segment("Link",chain[i],chain[i+1]);
        // Place all inputs before all outputs, preserving at least one incoming and
        // outgoing branch at every junction. The two chain ends have three slots.
        for(int i=0;i<n+m;i++){
            if(i==(end.Inlet?n+m-1:0))continue;
            int k=i<3?0:Math.Min(links,1+(i-3)/2);
            if(i<n)Segment("In",next++,chain[k]);else Segment("Out",chain[k],next++);
        }
        var network=Vessels.DeepClone().AsArray();
        foreach(var v in added)network.Add(v);
        TreeModel.ValidateTopology(network);
        SaveStep();draft["config"]!["network"]=network;
        foreach(var port in TreeModel.Ports(network).Where(p=>!states.ContainsKey(p.Key))){
            if(end.Inlet==port.Inlet&&states.TryGetValue(end.Key,out var fallback))states[port.Key]=fallback.DeepClone().AsObject();
            else states[port.Key]=BoundarySignal.Default("BC_pressure").Encode();
        }
        Refresh(null);canvas.Fit();Tip($"生成 {n} 进 {m} 出，含 {links} 根连接管。请核对新端口的边界条件。");
    }
    void EditShape(){
        Flush();
        var dialog=new LumenWindow(this,Vessel(current),!ports.Any(p=>p.Label==current));
        if(dialog.ShowDialog()==true)Split(dialog.Profile());
    }
    internal void Split((double x,double r)[] profile){
        var old=Vessel(current);
        if(ports.Any(p=>p.Label==current)||old["vesselType"]?.ToString()=="vein")
            throw new InvalidDataException("请在内部动脉设置病变，保留原端口及其外接条件");
        var network=Vessels.DeepClone().AsArray();
        int pos=Vessels.IndexOf(old);network.RemoveAt(pos);
        int node=old["sn"]!.GetValue<int>(),next=NewId();
        double length=TreeModel.Value(old["L"]);int count=profile.Length-1;
        var labels=Vessels.Select(Id).ToHashSet();
        for(int i=0;i<count;i++){
            var v=old.DeepClone().AsObject();
            int j=1;while(!labels.Add("Lesion"+j))j++;
            v["label"]=i==0?current:"Lesion"+j;
            v["sn"]=node;node=i==count-1?old["tn"]!.GetValue<int>():next++;v["tn"]=node;
            v.Remove("R0");v.Remove("inlet");v.Remove("outletType");
            v["Rp"]=profile[i].r;v["Rd"]=profile[i+1].r;
            double fraction=profile[i+1].x-profile[i].x;
            v["L"]=length*fraction;v["M"]=Math.Max(2,(int)Math.Round(TreeModel.Value(old["M"])*fraction));
            if(i>0&&v["R_proximal"]!=null)v["R_proximal"]=0;
            if(i<count-1&&v["R_distal"]!=null)v["R_distal"]=0;
            network.Insert(pos+i,v);
        }
        TreeModel.ValidateTopology(network);
        SaveStep();draft["config"]!["network"]=network;Refresh(null);canvas.Select(current,true);
        Tip($"已生成 {count} 段渐缩血管，保持总长。请检查网格和稳定步长。");
    }
}
