using System.IO;
using System.Windows;
using ScottPlot.Plottables;

namespace EONStudio;

internal sealed partial class NativeFigure
{
    internal void CheckEditing(string folder)
    {
        static void Check(bool ok,string name){
            if(!ok)throw new InvalidDataException("WPF figure check failed: "+name);
        }
        var e=new RoutedEventArgs();
        CurveName.Text="编辑后";CurveColor.Text="#D97706";
        StrokeWidth.Value=3;Pattern.SelectedIndex=1;
        Check(curves[0].LegendText==CurveName.Text&&Hex(curves[0].Color)=="#D97706"&&curves[0].LineWidth==3,"curve");
        Legend.SelectedIndex=0;
        var before=Plot.Axes.GetLimits();
        XMin.Text="1";XMax.Text="0";ApplyAxes(this,e);
        Check(Plot.Axes.GetLimits().Left==before.Left,"invalid bounds");
        XMin.Text="0";XMax.Text="1";XTicks.Text="0 0.25 0.5 0.75 1";
        ApplyAxes(this,e);
        Check(Plot.Axes.GetLimits().Right==1&&Plot.Axes.Bottom.TickGenerator is ScottPlot.TickGenerators.NumericManual,"ticks");
        AddLine(this,e);MarkX.Text="0.25";ApplyMark(this,e);
        var copy=FigureData.Snapshot(Plot)!;
        Check(copy.Marks.Last().X==.25&&copy.Curves[0].X.SequenceEqual(Data.Curves[0].X),"measurement");
        AddNote(this,e);NoteText.Text="波形测试";ApplyMark(this,e);
        Check(Plot.GetPlottables<Text>().Single().LabelText=="波形测试","note");
        foreach(string format in formats){
            var file=Path.Combine(folder,"export."+format);
            Export(file,960,600);
            Check(new FileInfo(file).Length>100,format);
        }
        DeleteMark(this,e);Restore();
        Check(curves[0].LegendText==Data.Curves[0].Name&&marks.Count==Data.Marks.Length&&
              Plot.Axes.Bottom.TickGenerator is ScottPlot.TickGenerators.NumericAutomatic,"restore");
        const string payload="""{"type":"eon-figure","title":"PV","xlabel":"V","ylabel":"P","series":[{"name":"A","discrete":true,"p":[[0,1],[1,2],[0,3]]}]}""";
        Check(FigureData.ReadMessage(payload).Curves.Single().X.SequenceEqual(new double[]{0,1,0}),"PV order");
        foreach(string invalid in new[]{payload.Replace("eon-figure","other"),payload.Replace("[0,1]","[0,1e999]")}){
            bool rejected=false;
            try{FigureData.ReadMessage(invalid);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"invalid payload");
        }
    }
}
