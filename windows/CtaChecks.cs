using System.IO;
using System.Windows;

namespace EONStudio;

internal partial class SuiteWindow
{
    internal async Task CheckCta(string root)
    {
        if(Directory.Exists(root))throw new IOException("指定一个新测试目录");
        Directory.CreateDirectory(root);
        Root.Text=root;Select("",true);
        await RunJob();
        if(result==null||!Vascular.IsEnabled||result.Handoff)throw new InvalidDataException(Status.Text);
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,root,"image");
        // Pick asymmetric trunk voxels on each central plane, in LPS mm.
        (double X,double Y,string Lps)[] samples=[
            (50.5/97,34.5/65,"2,2,18.8"),(49.5/97,45.5/97,"1.5,1,17"),(34.5/65,45.5/97,"1,2,17")];
        for(int i=0;i<3;i++){
            Plane.SelectedIndex=i;
            PickSeed(new Point(Picture.ActualWidth*samples[i].X,Picture.ActualHeight*samples[i].Y));
            if(Vascular.IsEnabled||Seed.Text!=samples[i].Lps)
                throw new InvalidDataException($"种子坐标或重建状态错误，平面 {i}，坐标 {Seed.Text}");
        }
        await RunJob();
        if(result==null||!Vascular.IsEnabled)throw new InvalidDataException(Status.Text);
        var review=await AnalyzeCta(result,default);
        if(review.ExcludedVoxels!=0)throw new InvalidDataException("种子分割保留了孤立区域");
        review.Owner=this;review.Show();
        var dest=await review.CheckEditing(root);
        var file=Path.Combine(dest,"cardio.eon");
        var graph=Graph.Load(file);
        var data=TreeRun.Compile(graph);
        if(graph.Nodes.Single().Terminals.Count!=3)throw new InvalidDataException("端口数量错误");
        await TreeRun.Run(data,graph.Export(),Path.Combine(root,"solve1d"),default);
        var rows=File.ReadAllLines(Path.Combine(root,"solve1d","ports.csv"));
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
        File.WriteAllText(Path.Combine(root,"passed.txt"),dest+"\n"+mesh.lastFolder+"\n"+mesh.result.Count);
        mesh.Close();review.Close();
    }
}

internal partial class CtaWindow
{
    internal int ExcludedVoxels=>study.Stats.Excluded;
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
