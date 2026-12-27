using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

internal static partial class ZeroModels
{
    internal static IEnumerable<(string Key,JsonObject Model,bool Snapshot)> Presets(){
        foreach(var (key,node) in Examples){
            var model=node!.AsObject();
            if(key is "ks_simple" or "ks_full"){
                // The paper compares beat 11. Keep that input intact, including its time step.
                var periodic=model.DeepClone().AsObject();
                periodic["steps_per_cycle"]=key=="ks_simple"?50000:20000;
                periodic["max_cycles"]=120;
                periodic["stable_cycles"]=3;
                yield return (key,periodic,false);
                yield return (key+"_beat11",model,true);
            }else yield return (key,model,false);
        }
    }

    internal static Graph Import(JsonObject config){
        int Count(string k,int fallback)=>config[k]?.GetValue<int>()??fallback;
        var graph=new Graph{
            Settings=new JsonObject{["hr"]=config["hr"]!.DeepClone(),["integrator"]=config["integrator"]?.DeepClone()??"backward_euler"},
            Zero=new(Count("steps_per_cycle",800),Count("min_cycles",2),Count("max_cycles",80),
                config["tol"]==null?1e-5:TreeModel.Value(config["tol"]))};
        foreach(var key in new[]{"cycle_norm","stable_cycles","leaflet_contact"})if(config[key]!=null)
            graph.Settings[key]=config[key]!.DeepClone();
        var modules=config["modules"]!.AsArray();
        var map=new Dictionary<string,Block>();
        var links=new List<(Block branch,string from,string to)>();
        Block Add(string name,string kind,JsonObject data){
            int index=map.Count;
            int row=index/5,col=row%2==0?index%5:4-index%5;
            var block=new Block(name,kind,new Point(45+235*col,55+row*147),data);
            graph.Nodes.Add(block);map.Add(name,block);return block;
        }
        foreach(var item in modules){
            var m=item!.DeepClone().AsObject();var name=m["name"]?.ToString()??"Protocol";
            var type=m["type"]!.ToString();
            string kind=Kind(type=="Chamber"?type+"/"+m["activation"]:type);
            string? from=m["from"]?.ToString(),to=m["to"]?.ToString();
            foreach(string k in new[]{"type","name","from","to"})m.Remove(k);
            if(m.Any(p=>p.Key.StartsWith("studio",StringComparison.Ordinal)))throw new InvalidDataException("此 YAML 含独立波形，请在画布使用时变边界工程导入");
            if(type=="Pressure"&&m.Count==1)kind="Pressure";
            if(type=="C"&&m.All(x=>Project.Catalog["C"]!["fields"]?[x.Key]!=null))kind="C";
            var block=Add(name,kind,m);
            if(from!=null&&to!=null)links.Add((block,from,to));
        }
        Block Node(string name){
            if(map.TryGetValue(name,out var b)&&b.Right==null&&!Special(b.Kind))return b;
            string net="net_"+name;
            if(map.TryGetValue(net,out var existing)){
                if(existing.Kind!="Z_Net")throw new InvalidDataException("隐式节点名称冲突 "+net);
                return existing;
            }
            return Add(net,"Z_Net",new());
        }
        foreach(var (branch,from,to) in links){
            graph.Edges.Add(new(Node(from).Output,branch.Left));
            graph.Edges.Add(new(branch.Right!,Node(to).Left));
        }
        graph.Export(true);
        return graph;
    }
}

public partial class MainWindow
{
    void PopulateZeroExamples(){
        var references=new MenuItem{Header="KS 论文对照 · 固定第 11 拍（未收敛）"};
        foreach(var (name,model,snapshot) in ZeroModels.Presets()){
            string label=name switch{
                "ks_simple"=>"KS 简化模型 · 周期求解","ks_full"=>"KS 动态瓣膜 · 周期求解",
                "ks_simple_beat11"=>"KS 简化模型 · 第 11 拍","ks_full_beat11"=>"KS 动态瓣膜 · 第 11 拍",
                "sharma"=>"Sharma · 原始参数","sharma_sinus_fit"=>"Sharma · 窦部标定对照",
                "joint_sharma"=>"Sharma · 探索性参数",
                "cuff_arm"=>"上臂袖带","cuff_wrist"=>"腕部袖带","mynard"=>"Mynard 四腔心",_=>name};
            var item=new MenuItem{Header=label,ToolTip=model["title"]?.ToString()};
            item.Click+=(_,_)=>{
                if(active!=null)return;
                try{
                    var imported=ZeroModels.Import(model);
                    if(Discard())LoadGraph(imported,null);
                }catch(Exception ex){Message(ex.Message,true);}
            };
            (snapshot?references:ZeroCases).Items.Add(item);
        }
        if(references.HasItems)ZeroCases.Items.Add(references);
    }
    async void ImportZero(object sender,RoutedEventArgs e){
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="0D 模型|*.yaml;*.yml;*.json"};
        if(dialog.ShowDialog(this)!=true||active!=null)return;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try{
            if(new FileInfo(dialog.FileName).Length>1048576)throw new InvalidDataException("配置超过 1 MiB");
            var source=await File.ReadAllTextAsync(dialog.FileName,job.Token);
            var data=await DesktopWorker.Run("model",new{source},Tools.Home,job.Token);
            var next=ZeroModels.Import(data);
            if(Discard())LoadGraph(next,null);
        }catch(Exception ex){Message(ex.Message,true);}
        finally{SetBusy(null);}
    }
}
