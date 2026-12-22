using System.IO;
using System.Windows;

namespace EONStudio;

internal partial class SuiteWindow
{
    internal async Task CheckCta(string root,bool dual=false,bool blindCase=false)
    {
        if(Directory.Exists(root))throw new IOException("指定一个新测试目录");
        Directory.CreateDirectory(root);
        Root.Text=root;
        if(blindCase)BlindExample(this,new RoutedEventArgs());
        else if(dual)LoopExample(this,new RoutedEventArgs());
        else Select("",true);
        await RunJob();
        if(result==null||!Vascular.IsEnabled||result.Handoff)throw new InvalidDataException(Status.Text);
        if(dual){
            if(!result.Dual||!result.Mask.Contains((byte)2))throw new InvalidDataException("缺少假腔");
            Plane.SelectedIndex=1;
        }
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,root,"image");
        // Pick asymmetric trunk voxels on each central plane, in LPS mm.
        (double X,double Y,string Lps)[] samples=[
            (50.5/97,34.5/65,"2,2,18.8"),(49.5/97,45.5/97,"1.5,1,17"),(34.5/65,45.5/97,"1,2,17")];
        for(int i=0;i<(dual?0:3);i++){
            Plane.SelectedIndex=i;
            PickSeed(new Point(Picture.ActualWidth*samples[i].X,Picture.ActualHeight*samples[i].Y));
            if(Vascular.IsEnabled||Seed.Text!=samples[i].Lps)
                throw new InvalidDataException($"种子坐标或重建状态错误，平面 {i}，坐标 {Seed.Text}");
        }
        if(!dual)await RunJob();
        if(result==null||!Vascular.IsEnabled)throw new InvalidDataException(Status.Text);
        var review=await AnalyzeCta(result,default);
        if(review.ExcludedVoxels!=0)throw new InvalidDataException("种子分割保留了孤立区域");
        review.Owner=this;review.Show();
        var dest=dual?await review.CheckDual(root,blindCase):await review.CheckEditing(root);
        var file=Path.Combine(dest,"cardio.eon");
        var graph=Graph.Load(file);
        var data=TreeRun.Compile(graph);
        if(graph.Nodes.Single().Terminals.Count!=(dual&&!blindCase?2:3))throw new InvalidDataException("端口数量错误");
        await TreeRun.Run(data,graph.Export(),Path.Combine(root,"solve1d"),default);
        var rows=File.ReadAllLines(Path.Combine(root,"solve1d","ports.csv"));
        if(blindCase){
            var tree=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(Path.Combine(dest,"tree1d.json")))!;
            var closed=tree["ports"]!.AsArray().Single(p=>p!["closed"]?.GetValue<bool>()==true)!;
            int field=Array.IndexOf(rows[0].Split(','),"n"+closed["node"]+"_m3_s");
            if(field<0||rows.Skip(1).Any(row=>Math.Abs(BoundarySignal.Number(row.Split(',')[field]))>1e-14))
                throw new InvalidDataException("盲端未满足零流量");
        }
        if(rows.Length!=201||rows.Skip(1).Any(row=>row.Split(',').Any(cell=>
            !double.IsFinite(BoundarySignal.Number(cell)))))throw new InvalidDataException("1D 结果行数或数值错误");
        MainWindow.OpenCtaGraph(file);
        var cardio=Application.Current.Windows.OfType<MainWindow>().Single();
        await MainWindow.CaptureWorkflow((FrameworkElement)cardio.Content,root,"cardio");
        cardio.Close();
        var mesh=await OpenCtaMesh(Path.Combine(dest,"eonmesh.json"));
        if(mesh.result==null||mesh.result.Min!=0||mesh.result.Max!=2||mesh.result.Handoff||
           !mesh.result.Fields.Contains("节点平均质量"))throw new InvalidDataException(mesh.Status.Text);
        mesh.yaw=.13;mesh.pitch=.74;mesh.Draw();
        await MainWindow.CaptureWorkflow((FrameworkElement)mesh.Content,root,"mesh");
        if(dual){
            if(!mesh.result.Fields[1].StartsWith("管腔分区"))throw new InvalidDataException("缺少分区");
            mesh.Fields.SelectedIndex=1;
            await MainWindow.CaptureWorkflow((FrameworkElement)mesh.Content,root,"labels");
        }
        File.WriteAllText(Path.Combine(root,"passed.txt"),dest+"\n"+mesh.lastFolder+"\n"+mesh.result.Count);
        mesh.Close();review.Close();
    }
}

internal partial class CtaWindow
{
    internal int ExcludedVoxels=>study.Stats.Excluded;
    internal async Task<string> CheckDual(string root,bool blindCase)
    {
        int count=blindCase?1:2;
        if(study.Cycles!=count||study.Contacts.Length!=count||study.Branches.Length!=count+5)
            throw new InvalidDataException("双腔侧支回路不一致");
        Inlet.SelectedIndex=0;Branches.SelectedIndex=0;Station.Value=1;
        if(Build.IsEnabled)throw new InvalidDataException("未复核时不应允许生成");
        var start=Current.Point.ToArray();
        var q=start.ToArray();q[0]+=.25;
        await Recenter(q);
        if(!Current.Point.SequenceEqual(q))throw new InvalidDataException("中心线位置未更新");
        UndoMove(this,new RoutedEventArgs());
        if(!Current.Point.SequenceEqual(start))throw new InvalidDataException("撤销移点失败");
        await Recenter(q);
        if(blindCase)blind.Add(5);
        for(int i=0;i<count;i++){
            Contacts.SelectedIndex=i;
            Approve.IsChecked=true;Confirm(this,new RoutedEventArgs());
        }
        if(!Build.IsEnabled)throw new InvalidDataException("复核后不能导出");
        var detail=ContactView(study.Contacts[0],volume!);
        detail.Show();
        await MainWindow.CaptureWorkflow((FrameworkElement)detail.Content,root,"contact");
        detail.Close();
        Step.Text="1.0";
        await Export();
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,root,"sections");
        var path=output??throw new InvalidDataException("缺少输出路径");
        Approve.IsChecked=false;Confirm(this,new RoutedEventArgs());
        if(Outputs.IsEnabled||Build.IsEnabled)throw new InvalidDataException("取消确认后结果未失效");
        return path;
    }
    internal async Task<string> CheckEditing(string root)
    {
        if(study.Branches.Length!=3||study.Nodes.Count(n=>n.Degree==3)!=1||Build.IsEnabled)
            throw new InvalidDataException("分叉拓扑或入口确认错误");
        Inlet.SelectedIndex=0;
        Station.Value=4;
        var original=Area(Values);
        Diameter.Text="6.6";ScaleSection(this,new RoutedEventArgs());
        if(Math.Abs(Area(Values)-original)<.01)throw new InvalidDataException("未应用直径");
        Undo(this,new RoutedEventArgs());
        if(Area(Values)!=original)throw new InvalidDataException("撤销失败");
        Diameter.Text="6.6";ScaleSection(this,new RoutedEventArgs());
        Step.Text="0.8";
        await Export();
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,root,"sections");
        var path=output??throw new InvalidDataException("缺少输出路径");
        Inlet.SelectedIndex=1;
        if(Outputs.IsEnabled)throw new InvalidDataException("入口修改后结果未失效");
        return path;
    }
}
