using System.IO;
using System.Text.Json;
using ScottPlot;
using ScottPlot.Plottables;

namespace EONStudio;

// Arrays are detached from the solver. Keep the original order, including PV loops.
internal sealed record FigureCurve(string Name,double[] X,double[] Y,Color Color,
    float Width,float Size,LinePattern Pattern,bool Hold=false);
internal sealed record FigureMark(double X,Color Color,float Width,LinePattern Pattern);
internal sealed record FigureData(string Title,string XLabel,string YLabel,FigureCurve[] Curves,FigureMark[] Marks)
{
    public static FigureData? Snapshot(Plot source)
    {
        var curves=source.GetPlottables<Scatter>().Where(s=>s.IsVisible).Select((s,i)=>{
            var points=s.Data.GetScatterPoints();
            var x=new double[points.Count];var y=new double[points.Count];
            for(int j=0;j<x.Length;j++){x[j]=points[j].X;y[j]=points[j].Y;}
            return new FigureCurve(string.IsNullOrWhiteSpace(s.LegendText)?$"曲线 {i+1}":s.LegendText,
                x,y,s.Color,s.LineWidth,s.MarkerSize,s.LinePattern,s.ConnectStyle==ConnectStyle.StepHorizontal);
        }).Where(c=>c.X.Length>0).ToArray();
        if(curves.Length==0)return null;
        var marks=source.GetPlottables<VerticalLine>().Where(v=>v.IsVisible)
            .Select(v=>new FigureMark(v.X,v.Color,v.LineWidth,v.LinePattern)).ToArray();
        var title=source.Axes.Title.Label.Text;
        return new(string.IsNullOrWhiteSpace(title)?curves[0].Name:title,
            source.Axes.Bottom.Label.Text,source.Axes.Left.Label.Text,curves,marks);
    }

    // Only numeric samples and display strings are accepted from compatibility tools.
    public const int MaxMessageLength=16*1024*1024;
    public static FigureData ReadMessage(string message)
    {
        if(message.Length>MaxMessageLength)throw new InvalidDataException("图形数据超过传输上限");
        using var doc=JsonDocument.Parse(message,new JsonDocumentOptions{MaxDepth=6});
        var root=doc.RootElement;
        if(root.GetProperty("type").GetString()!="eon-figure")
            throw new InvalidDataException("未知图形消息");
        static string Label(JsonElement obj,string key){
            var value=obj.GetProperty(key).GetString()??"";
            if(value.Length>512||value.Any(char.IsControl))throw new InvalidDataException("图形标签过长或含控制字符");
            return value;
        }
        var list=root.GetProperty("series");
        if(list.GetArrayLength() is <1 or >32)throw new InvalidDataException("请选择 1 至 32 条曲线");
        int total=0;
        var curves=new List<FigureCurve>();
        var palette=new ScottPlot.Palettes.Category10();
        foreach(var item in list.EnumerateArray()){
            var points=item.GetProperty("p");
            int n=points.GetArrayLength();
            if(n==0||(total+=n)>200000)throw new InvalidDataException("曲线不能为空，总采样点不得超过 200000");
            var x=new double[n];var y=new double[n];int j=0;
            foreach(var pair in points.EnumerateArray()){
                if(pair.GetArrayLength()!=2||!pair[0].TryGetDouble(out x[j])||!pair[1].TryGetDouble(out y[j])||
                   !double.IsFinite(x[j])||!double.IsFinite(y[j]))throw new InvalidDataException("坐标必须为有限数值");
                j++;
            }
            bool dots=item.GetProperty("discrete").GetBoolean()||n==1;
            curves.Add(new(Label(item,"name"),x,y,palette.GetColor(curves.Count),
                dots?0:2,dots?6:0,LinePattern.Solid));
        }
        return new(Label(root,"title"),Label(root,"xlabel"),Label(root,"ylabel"),curves.ToArray(),[]);
    }
}
