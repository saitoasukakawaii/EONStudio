using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

internal static class ZeroModels
{
    static readonly Lazy<JsonObject> Library=new(()=>{
        var path=Project.Asset("engine/native-models.json");
        return File.Exists(path)?JsonNode.Parse(File.ReadAllBytes(path))!.AsObject():new();
    });
    public static JsonObject Examples=>Library.Value["examples"]?.AsObject()??new();
    public static bool Special(string kind)=>kind is "Z_Cuff" or "Z_MynardHeart" or "Z_Diaphragm";
    public static string Kind(string type)=>"Z_"+type.Replace('/','_');
    public static string Type(string kind)=>kind[2..].Split('_')[0];
    public static bool Extended(string kind)=>kind.StartsWith("Z_",StringComparison.Ordinal);
    public static JsonObject? Schema(string kind)=>Extended(kind)?Project.Entry(kind)?["fields"]?.AsObject():null;
    internal static void Register(JsonObject catalog){
        var library=Library.Value;
        if(library["fields"] is not JsonObject fields)return;
        foreach(var (key,def) in fields){
            var name=Kind(key);
            var defaults=library["defaults"]?[key];
            var ports=def!["from"]==null?new JsonArray("p"):new JsonArray("in","out");
            catalog[name]=new JsonObject{["ports"]=ports,["defaults"]=defaults?.DeepClone()??new JsonObject(),
                ["fields"]=def.DeepClone(),["importOnly"]=defaults==null||catalog.ContainsKey(key)};
        }
        catalog["Z_Net"]=new JsonObject{["ports"]=new JsonArray("p"),["defaults"]=new JsonObject(),["fields"]=new JsonObject(),["importOnly"]=true};
    }
    internal static void Check(string kind,JsonObject data,bool strict){
        var schema=Schema(kind)??throw new InvalidDataException("未知的 0D 模块 "+kind);
        foreach(var (key,value) in data){
            var field=schema[key]??throw new InvalidDataException("未识别的参数 "+key);
            if(key is "name" or "from" or "to" or "type"||value==null)throw new InvalidDataException("非法参数 "+key);
            if(field["type"]!.ToString()=="text"){
                if(value.GetValueKind()!=JsonValueKind.String||value.ToString().Length is 0 or >128)throw new InvalidDataException("请核对 "+key);
            }else if(value.GetValueKind()!=JsonValueKind.Number||!double.IsFinite(TreeModel.Value(value)))throw new InvalidDataException("请核对 "+key);
        }
        if(strict)foreach(var (key,field) in schema)
            if(key is not ("type" or "name" or "from" or "to")&&field!["optional"]?.GetValue<bool>()==false&&!data.ContainsKey(key))
                throw new InvalidDataException(kind+" 缺少参数 "+key);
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
        foreach(var (name,model) in ZeroModels.Examples){
            string label=name switch{"cuff_arm"=>"上臂袖带","cuff_wrist"=>"腕部袖带","mynard"=>"Mynard 四腔心",_=>name};
            var item=new MenuItem{Header=label,ToolTip=model!["title"]?.ToString()};
            item.Click+=(_,_)=>{
                if(active!=null)return;
                try{
                    var imported=ZeroModels.Import(model.AsObject());
                    if(Discard())LoadGraph(imported,null);
                }catch(Exception ex){Message(ex.Message,true);}
            };
            ZeroCases.Items.Add(item);
        }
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
