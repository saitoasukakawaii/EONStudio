using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace EONStudio;

public partial class MeshWindow : Window
{
    MeshAudit? report;
    public MeshWindow() => InitializeComponent();
    async void OpenFile(object sender,RoutedEventArgs args)
    {
        var picker = new OpenFileDialog { Filter="Gmsh 2.2 (*.msh)|*.msh" };
        if (picker.ShowDialog(this)==true) await Inspect(picker.FileName);
    }
    async Task Inspect(string file)
    {
        LoadMesh.IsEnabled = SaveReport.IsEnabled = false;
        report = null;
        SourceName.Text = Path.GetFileName(file);
        Metrics.Text = "";
        Message.Text = "正在解析网格并调用 EONMesh…";
        try
        {
            var q = await Task.Run(() => MeshAudit.Read(file));
            Metrics.Text = $"节点    {q.Nodes:N0}        四面体    {q.Cells:N0}        材料    {q.Materials}\n"+
                $"外表面三角形    {q.ExteriorFaces:N0}        材料界面    {q.Interfaces:N0}\n"+
                $"总体积    {q.Volume:G9} m³\n最小平均比    {q.MinMeanRatio:G7}\n"+
                $"质量最低的单元编号    {q.WorstElement}";
            report = q;
            SaveReport.IsEnabled = true;
            Message.Text = "检查完成。平均比越接近 1，单元越接近正四面体。";
        }
        catch (DllNotFoundException) { Message.Text = "缺少 eonmesh_sdk.dll 或其依赖，请使用含网格组件的 x64 安装包。"; }
        catch (Exception e) { Message.Text = "网格检查失败，" + e.Message; }
        finally { LoadMesh.IsEnabled = true; }
    }
    void Export(object sender,RoutedEventArgs args)
    {
        if (report == null) return;
        var save = new SaveFileDialog { FileName=report.FileName+".audit.json", Filter="JSON|*.json" };
        if (save.ShowDialog(this)!=true) return;
        try { File.WriteAllText(save.FileName, JsonSerializer.Serialize(new { volumeUnit="m³", report },
                new JsonSerializerOptions { WriteIndented=true })); Message.Text = "已导出检查结果。"; }
        catch (Exception e) { Message.Text = "导出失败，" + e.Message; }
    }
    internal async Task Smoke(string file)
    {
        Show();
        await Inspect(file);
        if (report is not { Nodes:5, Cells:2, ExteriorFaces:6, Interfaces:1, WorstElement:71 } ||
            Math.Abs(report.Volume-1.0/3)>1e-12 || !SaveReport.IsEnabled) throw new InvalidDataException(Message.Text);
        await Inspect(file+".invalid");
        if (report!=null || SaveReport.IsEnabled || Metrics.Text!="") throw new InvalidDataException("Stale mesh results");
        Close();
    }
}
