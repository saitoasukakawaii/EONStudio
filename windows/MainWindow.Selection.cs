using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EONStudio;

public partial class MainWindow
{
    Graph? clipboard;
    int pasteNumber;

    Block[] SelectedBlocks(Block? hit=null){
        var selection=Editor.SelectedItems?.OfType<Block>().Where(graph.Nodes.Contains).ToArray()??[];
        if(hit!=null&&!selection.Contains(hit))return graph.Nodes.Contains(hit)?[hit]:[];
        if(selection.Length==0&&Tree.SelectedItem is Block single)return [single];
        return selection;
    }
    void ClipboardMenu(object sender,RoutedEventArgs e){
        if(sender is not MenuItem {Tag:string action,Parent:ContextMenu context})return;
        var hit=(context.PlacementTarget as FrameworkElement)?.DataContext as Block;
        SelectionAction(action,hit);
    }
    void SelectionAction(string action,Block? target=null){
        if(active!=null||invalidField||Editor.IsDragging)return;
        try{
            if(action=="paste"){
                if(clipboard==null){Message("请先复制或剪切模块");return;}
                var next=Graph.Restore(graph.Export());
                var incoming=Graph.Restore(clipboard.Export());
                if(next.Nodes.Count+incoming.Nodes.Count>256)throw new InvalidDataException("已达到 256 个模块上限");
                var names=next.Nodes.Select(n=>n.Id).ToHashSet();
                var map=new Dictionary<string,string>();
                foreach(var n in incoming.Nodes){
                    int i=1;
                    string stem=n.Id[..Math.Min(n.Id.Length,22)];
                    while(!names.Add(stem+"_"+i))i++;
                    map.Add(n.Id,stem+"_"+i);
                }
                var doc=next.EditorDocument();
                var copy=incoming.EditorDocument();
                foreach(var item in copy["nodes"]!.AsArray()){
                    var node=item!.DeepClone();string id=map[node["id"]!.ToString()];
                    node["id"]=id;
                    if(node["params"]?["trial"]!=null)node["params"]!["trial"]!["id"]=id;
                    foreach(var key in new[]{"x","y"})node[key]=TreeModel.Value(node[key])+42*(pasteNumber+1);
                    doc["nodes"]!.AsArray().Add(node);
                }
                foreach(var item in copy["edges"]!.AsArray()){
                    var edge=item!.DeepClone();
                    foreach(var port in new[]{"a","b"})edge[port]!["node"]=map[edge[port]!["node"]!.ToString()];
                    doc["edges"]!.AsArray().Add(edge);
                }
                var pasted=Graph.Restore(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc));
                pasted.Zero=graph.Zero;pasted.Solver=graph.Solver;pasted.Export();
                BindGraph(pasted,map.Values.First());RecordEdit();
                Editor.SelectedItems?.Clear();
                foreach(var n in graph.Nodes.Where(n=>map.ContainsValue(n.Id)))Editor.SelectedItems?.Add(n);
                pasteNumber++;Message($"粘贴了 {map.Count} 个模块和 {incoming.Edges.Count} 条内部连线");return;
            }
            var selected=SelectedBlocks(target);
            if(selected.Length==0)return;
            if(action is "copy" or "cut"){
                var ids=selected.Select(n=>n.Id).ToHashSet();
                var part=Graph.Restore(graph.Export());
                foreach(var b in part.Nodes.Where(n=>!ids.Contains(n.Id)).ToArray())part.Delete(b);
                part.Export();clipboard=part;pasteNumber=0;
                Message($"已复制 {ids.Count} 个模块及内部连线");
            }
            if(action is "cut" or "delete"){
                if(selected.Length==1){DeleteBlock(selected[0]);return;}
                foreach(var item in selected)graph.Delete(item);
                RecordEdit();Message($"已移除 {selected.Length} 个模块及关联连线，可撤销");
            }
        }catch(Exception ex){Message(ex.Message,true);}
    }
}
