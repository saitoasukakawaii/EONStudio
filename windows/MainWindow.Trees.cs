using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    static Block AddTree(Graph graph,string type,Point location)=>CanvasExamples.AddTree(graph,type,location);
    static Graph TreeSample(string type)
    {
        if(type.StartsWith("Willis33/",StringComparison.Ordinal))
            return WillisModels.WillisTrial(type["Willis33/".Length..]);
        return CanvasExamples.TreeSample(type);
    }
    static Graph JointExample(string name)=>CanvasExamples.JointExample(name);
    static Graph ForkBedLoop()=>CanvasExamples.ForkBedLoop();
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
        var replacement=graph.ReplaceTree(tree,values,heartRate);
        if(history.Current.AsSpan().SequenceEqual(replacement.Export()))return;
        BindGraph(replacement,tree.Id);RecordEdit();Message("血管树、端口映射和试算边界已更新，可按 Ctrl+Z 撤销");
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
