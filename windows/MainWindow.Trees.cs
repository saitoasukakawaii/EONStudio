using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    static Block AddTree(Graph graph,string type,Point location)
    {
        int i=1;while(graph.Nodes.Any(n=>n.Id==type+"_"+i))i++;
        var id=type+"_"+i;
        if(!graph.Nodes.Any(n=>n.Kind.EndsWith("1D")))
            foreach(var (key,value) in TreeModel.Trees[type]!["settings"]!.AsObject())graph.Settings[key]=value!.DeepClone();
        var tree=new Block(id,TreeModel.Kind,location,TreeModel.Preset(type,id));
        if(graph.Nodes.FirstOrDefault(n=>n.IsTree) is Block previous)
            JointNetwork.ShareTime(TreeModel.Trial(previous.Parameters),TreeModel.Trial(tree.Parameters));
        graph.Nodes.Add(tree);return tree;
    }
    static Graph TreeSample(string type)
    {
        if(type=="RegulatedOutlets")return RegulationExample.Create();
        if(type.StartsWith("Willis33/",StringComparison.Ordinal))
            return WillisTrial(type["Willis33/".Length..]);
        var g=new Graph();
        var preset=type switch{
            "JCJ58-DC" or "JCJ58-raw" or "JCJ58-ref" or "JCJ58-Emid"=>"JCJ58",
            "Willis33-2"=>"Willis33","Matthys37-12"=>"Matthys37",_=>type};
        var tree=AddTree(g,preset,new Point(28,20));
        if(preset!=type){
            var trial=TreeModel.Trial(tree.Parameters);
            int beats=preset=="Willis33"?2:12;
            trial["duration"]=beats*TreeModel.Value(trial["duration"]);
            trial["steps"]=beats*trial["steps"]!.GetValue<int>();
            if(type=="JCJ58-Emid"){
                // Match Eh/r at the arithmetic mean radius. These are the
                // large-artery ff coefficients in Artery.cpp, not the bed's fa.
                foreach(var v in TreeModel.Vessels(tree.Parameters)){
                    double radius=(TreeModel.Value(v!["Rp"])+TreeModel.Value(v["Rd"]))/2;
                    v["E"]=(1.99925e6*Math.Exp(-2252.67*radius)+86525.1)*radius/TreeModel.Value(v["h0"]);
                }
            }
            if(type is "JCJ58-raw" or "JCJ58-DC"){
                // Freeze the legacy Studio comparison pair at the same datum.
                // Only leafR differs between these two diagnostic trials.
                foreach(var v in TreeModel.Vessels(tree.Parameters)){
                    v!["Pd"]=10000;v["Pext"]=0;
                }
                var map=TreeModel.Trees[preset]!["dcMatch"]?.AsObject();
                var states=TreeModel.States(tree.Parameters);
                var exits=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).Where(p=>!p.Inlet).ToList();
                if(map?.Count!=exits.Count || exits.Any(p=>map[p.Label]?["leafR"]==null))
                    throw new InvalidDataException("请使用包含 JCJ58 全部出口阻力对照数据的运行包");
                foreach(var exit in exits){
                    var state=states[exit.Key];
                    state["text"]="time_s,value\n0,10000\n1,10000";
                    var parameters=state["load"]!["params"]!;
                    parameters["Pa0"]=10000;parameters["Pout"]=0;
                    if(type=="JCJ58-DC")parameters["leafR"]=map[exit.Label]!["leafR"]!.DeepClone();
                }
            }
        }
        if(type!="ADAN77")return g;
        var port=tree.Terminals.Single(t=>t.Name=="n38");
        var terminal=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).Single(t=>t.Name=="n38");
        var load=TreeModel.States(tree.Parameters)[terminal.Key]["load"]!["params"]!;
        double V(string key)=>TreeModel.Value(load[key]);
        const double factor=133.322387415e6;
        double pc=V("Pout")+(V("Pa0")-V("Pout"))*V("Rd")/(V("Rp")+V("Rd"));
        var rcr=new Block("RCR1","RCR",new Point(391,54),new JsonObject{
            ["Rp"]=V("Rp")/factor,["Rd"]=V("Rd")/factor,["C"]=V("C")*factor,["Vinit"]=pc*V("C")*1e6});
        var sink=new Block("Pout","BC_pressure",new Point(636,54),new BoundarySignal("Pa","linear",1,"",V("Pout")).Encode());
        g.Nodes.Add(rcr);g.Nodes.Add(sink);
        g.Edges.Add(new(port,rcr.Left));g.Edges.Add(new(rcr.Right!,sink.Left));
        return g;
    }
    internal void LoadTreeSample(string type)=>LoadGraph(TreeSample(type),null);
    void TreeExample(object sender,RoutedEventArgs e){
        if(sender is MenuItem {Tag:string type}&&active==null&&Discard()){
            try{LoadTreeSample(type);}
            catch(InvalidDataException ex){MessageBox.Show(this,ex.Message,"血管树对照");}
        }
    }
    void ShowTreeInspector(Block tree)
    {
        NodeHint.Text=tree.TreeTitle+"。点击出口可设置负载和末梢调节。主画布连线优先，断开后恢复原条件。";
        var open=new Button{Content="编辑血管树与边界",Style=(Style)FindResource("Primary"),Margin=new Thickness(0,8,0,8)};
        open.Click+=(_,_)=>OpenTree(tree);Fields.Children.Add(open);
        var states=TreeModel.States(tree.Parameters);
        var rows=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).Select(p=>(p,source:TreeRun.Resolve(graph,tree,p,states[p.Key])));
        foreach(var (port,input) in rows.OrderByDescending(x=>x.source.Linked)){
            var text=new StackPanel();
            text.Children.Add(new TextBlock{Text=port.ToString(),TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=205,FontWeight=FontWeights.SemiBold});
            text.Children.Add(new TextBlock{Text=input.Linked?input.Origin:input.Caption,TextTrimming=TextTrimming.CharacterEllipsis,
                MaxWidth=205,FontSize=12,Foreground=input.Linked?System.Windows.Media.Brushes.DarkMagenta:System.Windows.Media.Brushes.SlateGray});
            if(!port.Inlet&&input.RegulationValues is JsonObject load&&OutletRegulation.Active(load)){
                var reg=OutletRegulation.Read(load);
                text.Children.Add(new TextBlock{Text=$"调节  ·  τ {reg.Tau:G4} s  ·  每 {reg.Interval(BoundaryPorts.Period(graph))} 拍检查",
                    FontSize=12,Foreground=System.Windows.Media.Brushes.Teal,MaxWidth=205,TextTrimming=TextTrimming.CharacterEllipsis});
            }
            var row=new Button{Content=text,HorizontalContentAlignment=HorizontalAlignment.Left,ToolTip=input.Issue??port+" · "+input.Caption};
            row.Click+=(_,_)=>OpenTree(tree,port.Name);Fields.Children.Add(row);
        }
    }
    void OpenTree(Block tree,string? focus=null)
    {
        if(active!=null||invalidField)return;
        try{
            var selected=focus??tree.Terminals.FirstOrDefault(p=>TreeRun.Peers(graph,tree.Id,p.Name).Count>0)?.Name;
            var editor=new TreeWindow(this,graph,tree,selected);
            if(editor.ShowDialog()==true&&editor.Result!=null)ApplyTree(tree,editor.Result,editor.EditedHeartRate);
        }catch(Exception ex){Message(ex.Message,true);}
    }
    void ApplyTree(Block tree,JsonObject values,double? heartRate=null)
    {
        var old=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).ToDictionary(p=>p.Name);
        var next=TreeModel.Ports(TreeModel.Vessels(values)).ToDictionary(p=>p.Key);
        var doc=graph.EditorDocument();
        foreach(var e in doc["edges"]!.AsArray())foreach(var end in new[]{e!["a"],e["b"]}){
            if(end!["node"]!.ToString()!=tree.Id)continue;
            var key=old[end["port"]!.ToString()].Key;
            if(!next.TryGetValue(key,out var match))throw new InvalidDataException(key+" 仍连接外部模块");
            end["port"]=match.Name;
        }
        doc["nodes"]!.AsArray().Single(n=>n!["id"]!.ToString()==tree.Id)!["params"]=values.DeepClone();
        if(TreeRun.Standalone(graph))foreach(var other in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TreeModel.Kind))
            JointNetwork.ShareTime(TreeModel.Trial(values),other!["params"]!["trial"]!.AsObject());
        if(heartRate is double rate){
            doc["settings"]!["hr"]=rate;
            foreach(var other in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TreeModel.Kind)){
                var config=other!["params"]!["config"]!;
                if(config["solver"]?["Period"]!=null)config["solver"]!["Period"]=60/rate;
            }
        }
        var replacement=graph.WithDocument(doc);
        if(history.Current.AsSpan().SequenceEqual(replacement.Export()))return;
        BindGraph(replacement,tree.Id);RecordEdit();Message("血管树、端口映射和试算边界已更新，可按 Ctrl+Z 撤销");
    }

    static Graph BedLoop(bool structured)
    {
        var g=JointNetwork.PairExample(structured?"pairedTree":"pairedMultiWK");
        var a=g.Nodes[0];var v=g.Nodes[1];var bed=g.Nodes[2];
        // Split the same 10 cm artery across two independent tree instances.
        // Each tree keeps its own local n1, n2 and its fallback boundary draft.
        var vessel=TreeModel.Vessels(a.Parameters)[0]!;
        vessel["M"]=5;vessel["L"]=.05;
        var feedTree=new Block("FeedTree",TreeModel.Kind,new Point(0,50),a.Parameters.DeepClone().AsObject());
        TreeModel.Trial(feedTree.Parameters)["id"]=feedTree.Id;
        g.Nodes.Add(feedTree);
        a.Location=new Point(343,50);bed.Location=new Point(686,82);v.Location=new Point(921,50);
        g.Settings["hr"]=150d;g.Settings["duration_s"]=.04;g.Settings["macro_dt_s"]=.002;
        g.Settings["max_0d_dt_s"]=.002;g.Settings["initial_pressure_pa"]=600d;g.Settings["field_stride"]=1;
        g.Settings["periodic"]=new JsonObject{["phases"]=20,["max_cycles"]=10,["consecutive"]=3};
        Block Add(string id,string kind,int x,int y,JsonObject p){
            var node=new Block(id,kind,new Point(x,y),p);g.Nodes.Add(node);return node;
        }
        var feed=Add("Feed","R",52,302,new(){["R"]=.12});
        var ret=Add("Return","R",977,302,new(){["R"]=.24});
        var c=Add("Reservoir","C",514,302,new(){["C"]=.02,["Vinit"]=.09});
        var pressure=Add("External","BC_pressure",514,478,
            new BoundarySignal("mmHg","linear",1,"0,0\n0.1,0.35\n0.2,0\n0.3,-0.35\n0.4,0",null).Encode());
        Port In(Block n)=>n.Terminals.Single(p=>p.Inlet);
        Port Out(Block n)=>n.Terminals.Single(p=>!p.Inlet);
        g.Edges.Add(new(c.Left,feed.Left));
        g.Edges.Add(new(feed.Right!,In(feedTree)));
        g.Edges.Add(new(Out(feedTree),In(a)));
        g.Edges.Add(new(Out(v),ret.Left));
        g.Edges.Add(new(ret.Right!,c.Output));
        g.Edges.Add(new(pressure.Output,c.Reference!));
        return g;
    }
    static Graph ForkBedLoop()
    {
        var g=BedLoop(false);
        Block Get(string id)=>g.Nodes.Single(b=>b.Id==id);
        var artery=Get("Arterial");var bed=Get("Bed1");var vein=Get("Venous");
        g.Delete(Get("FeedTree"));g.Delete(artery);
        var config=artery.Parameters;
        var network=TreeModel.Vessels(config);
        var main=network[0]!.AsObject();main.Remove("outletType");
        var states=TreeModel.States(config);
        var trials=new JsonArray(new JsonArray("artery.in",states["artery.in"].DeepClone()));
        for(int i=3;i<=4;i++){
            var child=main.DeepClone().AsObject();
            child.Remove("inlet");child["label"]="branch"+i;child["sn"]=2;child["tn"]=i;
            child["outletType"]="external";child["R0"]=.0015;
            network.Add(child);
            trials.Add(new JsonArray("branch"+i+".out",states["artery.out"].DeepClone()));
        }
        TreeModel.Trial(config)["states"]=trials;
        artery=new Block("Arterial",TreeModel.Kind,new Point(0,106),config);
        g.Nodes.Add(artery);
        var second=new Block("Bed2","BC_pairedTree",new Point(360,227));
        var lower=new Block("VenousB",TreeModel.Kind,new Point(614,195),vein.Parameters);
        TreeModel.Trial(lower.Parameters)["id"]=lower.Id;
        var ret=new Block("ReturnB","R",new Point(990,227),Get("Return").Parameters);
        // Distinct downstream resistance makes branch routing observable in the preview.
        ret.Parameters["R"]=.85;
        g.Nodes.Add(second);g.Nodes.Add(lower);g.Nodes.Add(ret);
        vein.Location=new Point(614,0);bed.Location=new Point(360,32);
        Get("Feed").Location=new Point(12,440);Get("Return").Location=new Point(990,32);
        var c=Get("Reservoir");c.Location=new Point(511,440);
        Get("External").Location=new Point(249,587);
        Port End(string name)=>artery.Terminals.Single(p=>p.Name==name);
        g.Edges.Add(new(Get("Feed").Right!,End("n1")));
        g.Edges.Add(new(End("n3"),bed.Left));
        g.Edges.Add(new(End("n4"),second.Left));
        g.Edges.Add(new(second.Right!,lower.Terminals.Single(p=>p.Inlet)));
        g.Edges.Add(new(lower.Terminals.Single(p=>!p.Inlet),ret.Left));
        g.Edges.Add(new(ret.Right!,c.Output));
        return g;
    }

    static Graph JointExample(string name)
    {
        if(name is "heartRegulated" or "heartControl" or "heartSlow" or "heartEvery"){
            using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("regulated-heart.eon")
                ??throw new InvalidDataException("缺少四腔心脏闭环算例");
            using var data=new MemoryStream();
            stream.CopyTo(data);
            var heart=Graph.Restore(data.ToArray());
            if(name=="heartControl")foreach(var n in heart.Nodes.Where(n=>JointNetwork.Pair(n.Kind)))
                n.Parameters["regulation"]!["enabled"]=false;
            if(name is "heartSlow" or "heartEvery"){
                heart.Settings["duration_s"]=384d;
                heart.Settings["macro_dt_s"]=.004;
                // Sample spatial fields every 48 ms. Retain all accepted
                // interface exchanges and the full 0D substep integrals.
                heart.Settings["field_stride"]=12;
                foreach(var n in heart.Nodes.Where(n=>JointNetwork.Pair(n.Kind))){
                    n.Parameters["regulation"]!["tau"]=300d;
                    n.Parameters["regulation"]!["updateCycles"]=name=="heartSlow"?0:1;
                }
            }
            return heart;
        }
        if(name=="avFork")return ForkBedLoop();
        if(name is "avWK" or "avTree")return BedLoop(name=="avTree");
        if(name.StartsWith("paired",StringComparison.Ordinal))return JointNetwork.PairExample(name);
        var g=new Graph();
        if(name=="jointLoop"){
            var model=JointExample("loop");
            model.Delete(model.Nodes.Single(n=>n.Id=="Aorta"));
            var arm=AddTree(model,"Arm5",new Point(241,36));
            var wrist=AddTree(model,"Wrist7",new Point(619,36));
            var c0=model.Nodes.Single(n=>n.Id=="Reservoir");
            c0.Parameters["Vinit"]=133d;c0.Location=new Point(476,316);
            var inlet=model.Nodes.Single(n=>n.Id=="Feed");inlet.Location=new Point(0,66);
            var outlet=model.Nodes.Single(n=>n.Id=="Return");outlet.Location=new Point(961,66);
            model.Nodes.Single(n=>n.Id=="External").Location=new Point(160,453);
            model.Nodes.Single(n=>n.Id=="Supply").Location=new Point(823,351);
            Port End(Block t,string id)=>t.Terminals.Single(p=>p.Name==id);
            model.Edges.Add(new(inlet.Right!,End(arm,"n1")));
            model.Edges.Add(new(End(arm,"n5"),End(wrist,"n1")));
            model.Edges.Add(new(End(wrist,"n7"),outlet.Left));
            var driver=new Block("Uout","BC_velocity",new Point(0,202),
                new BoundarySignal("cm/s","linear",1,"0,1\n0.02,1.5\n0.04,1",null).Encode());
            model.Nodes.Add(driver);model.Edges.Add(new(End(arm,"n6"),driver.Left));
            return model;
        }
        if(name=="series"){
            var a=AddTree(g,"Arm5",new Point(65,80));var b=AddTree(g,"Wrist7",new Point(480,80));
            g.Edges.Add(new(a.Terminals.Single(x=>x.Name=="n5"),b.Terminals.Single(x=>x.Inlet)));return g;
        }
        g.Settings=new(){["duration_s"]=.04,["macro_dt_s"]=.0004,["max_0d_dt_s"]=.0002,
            ["field_stride"]=5,["hr"]=75d,["integrator"]="backward_euler"};
        Block Add(string id,string kind,int x,int y,JsonObject p){
            var b=new Block(id,kind,new Point(x,y),p);g.Nodes.Add(b);return b;
        }
        var c=Add("Reservoir","C",320,262,new(){["C"]=1.4,["Vinit"]=105d});
        var r=Add("Feed","R",66,96,new(){["R"]=.12});
        var v=Add("Aorta","Vessel1D",320,96,new(){["L"]=.1,["M"]=20,["Pd"]=10000d,["R0"]=.003});
        var load=Add("Return","R",574,96,new(){["R"]=.24});
        var refp=Add("External","BC_pressure",66,410,
            new BoundarySignal("mmHg","spline",1,"0,0\n0.01,2\n0.02,1\n0.03,0.3\n0.04,0",null).Encode());
        var q=Add("Supply","BC_flow",574,295,
            new BoundarySignal("mL/s","linear",1,"0,0\n0.01,4\n0.02,0\n0.03,-4\n0.04,0",null).Encode());
        g.Edges.Add(new(c.Output,r.Left));g.Edges.Add(new(r.Right!,v.Left));g.Edges.Add(new(v.Right!,load.Left));
        g.Edges.Add(new(load.Right!,c.Left));g.Edges.Add(new(refp.Output,c.Reference!));g.Edges.Add(new(q.Output,c.Left));
        return g;
    }
    internal void LoadJoint(string name)=>LoadGraph(JointExample(name),null);
    void OpenJoint(object sender,RoutedEventArgs e){
        if(sender is MenuItem {Tag:string name}&&active==null&&Discard())LoadJoint(name);
    }
    void PairInspector(Block item){
        var kind=item.Kind[3..];var spec=TreeModel.Loads[kind]!.AsObject();
        NodeHint.Text=TreeRun.Standalone(graph)?"左端接动脉出口，右端接静脉入口。两个端口由同一微循环模型联立求解。":
            "动静脉两端与 0D 回路同步求解。请在计算参数中设置宏步长和周期收敛条件。";
        var button=new Button{Content="结构示意、参数与末梢调节",Style=(Style)FindResource("Primary"),Margin=new Thickness(0,10,0,6)};
        button.Click+=(_,_)=>EditPair(item);
        Fields.Children.Add(button);
        var control=OutletRegulation.Read(item.Parameters);
        Fields.Children.Add(new TextBlock{Text=control.Enabled?
            $"末梢调节已启用   ·   τ = {control.Tau:G5} s   ·   每 {control.Interval(BoundaryPorts.Period(graph))} 拍检查":
            "末梢调节未启用",Style=(Style)FindResource("Caption"),TextWrapping=TextWrapping.Wrap});
        foreach(var (key,field) in spec["fields"]!.AsObject()){
            Fields.Children.Add(new TextBlock{Text=field!["label"]+" · "+key+"  "+field["unit"],Style=(Style)FindResource("Caption")});
            Fields.Children.Add(new TextBlock{Text=item.Parameters[key]!.ToString(),Margin=new Thickness(6,0,0,0)});
        }
        if(item.Parameters["sections"] is JsonArray rows)
            Fields.Children.Add(new TextBlock{Text=$"{rows.Count} 条微循环支路",Style=(Style)FindResource("Caption")});
    }
    void EditPair(Block node){
        if(active!=null||invalidField)return;
        try{
            var dialog=LoadDialog.ForPair(this,graph,node);
            if(dialog.ShowDialog()==true)ApplyBoundary(node,dialog.Values);
        }catch(Exception ex){Message(ex.Message,true);}
    }
}
