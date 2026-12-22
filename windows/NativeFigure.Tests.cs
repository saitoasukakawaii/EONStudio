using System.IO;
using System.Windows;
using ScottPlot.Plottables;

namespace EONStudio;

internal sealed partial class NativeFigure
{
    internal async Task CheckEditing(string folder,Func<FrameworkElement,string,Task> capture)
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
        var originalAxis=Plot.Axes.GetLimits();
        Check(screen.Bounds.Width>0&&screen.Figure.Width>0,"on-screen legend hit bounds");
        Check(!FigureMath.HasFormula("p_LV"),"raw column name");
        Heading.Text=@"脉搏波速   $c=\sqrt{\frac{Eh}{2\rho R}}$";
        XTitle.Text=@"时间  $t$ (s)";
        YTitle.Text=@"压力  $P_{LV}$ (mmHg)";
        CurveName.Text=@"左心室  $P_{LV}$";
        NoteText.Text=@"$R=\frac{\Delta P}{Q}$";
        MarkX.Text="0.48";ApplyMark(this,e);
        Check(mathWarning==null&&noteMath.Count==1&&titleMath!=null&&xMath!=null&&yMath!=null,"math labels");
        using(var image=Plot.GetImage(1000,640)){
            var bounds=screen.Bounds;
            Check(bounds.Right<screen.Area.Right&&bounds.Top>screen.Area.Top,"upper right");
            Check(screen.FromView(new Point(250,160),500,320).X==500,"DPI mapping");
            StartDrag(new(bounds.MidX,bounds.MidY));
            MoveLegend(new(-200,800));
            Check(customPosition.X==0&&customPosition.Y==1&&Legend.SelectedIndex==Custom,"drag clamp");
            CancelDrag();
            Check(Legend.SelectedIndex==0&&!movingLegend,"cancel drag");
            StartDrag(new(bounds.MidX,bounds.MidY));
            MoveLegend(new(screen.Area.Left+(screen.Area.Width-bounds.Width)*.64f+bounds.Width/2,
                screen.Area.Top+(screen.Area.Height-bounds.Height)*.14f+bounds.Height/2));
            EndDrag();
        }
        using(var image=Plot.GetImage(823,501)){
            var at=screen.FreePosition(screen.Bounds.Left,screen.Bounds.Top);
            Check(Math.Abs(at.X-.64)<.002&&Math.Abs(at.Y-.14)<.002&&screen.Bounds.Bottom<=screen.Area.Bottom,"relative legend");
        }
        Check(Plot.Axes.GetLimits().Left==originalAxis.Left&&Plot.Axes.GetLimits().Right==originalAxis.Right,"drag moved axes");
        await capture((FrameworkElement)Content,"math-legend");
        var last=screen;
        foreach(string format in formats){
            var file=Path.Combine(folder,"export."+format);
            Export(file,960,600);
            Check(new FileInfo(file).Length>100,format);
        }
        Check(screen==last,"export changed drag surface");
        var svg=File.ReadAllText(Path.Combine(folder,"export.svg"));
        Check(!svg.Contains(@"\frac")&&!svg.Contains(@"\sqrt")&&!svg.Contains("P_{LV}"),"unrendered formula");
        Heading.Text=@"$\frac{x}$";Check(mathWarning!=null,"partial formula");
        Heading.Text=@"$\unsupported{q}$";Check(mathWarning!=null,"invalid command");
        Heading.Text="$"+new string('{',20)+"a"+new string('}',20)+"$";
        Check(mathWarning!=null,"nesting bound");
        Heading.Text="普通图题";Check(mathWarning==null&&titleMath==null,"formula recovery");
        CurveVisible.IsChecked=false;UpdateCurve();
        Check(entries.Count==0,"invisible series in legend");
        CurveVisible.IsChecked=true;UpdateCurve();
        Check(entries.Count==1,"restored legend");
        foreach(var label in new[]{@"$\frac{\mathrm{d}P}{\mathrm{d}t}$",@"$\mathrm{cm}^3/\mathrm{s}$",
            @"$Q(t)=Q_0+A\sin(\omega t)$",@"$x_i^2$"}){
            Heading.Text=label;Check(mathWarning==null,"formula template "+label);
        }
        Heading.Text="压力";Heading.Select(2,0);lastLabel=Heading;
        InsertFormula(new System.Windows.Controls.MenuItem{Tag="$P_{LV}$"},e);
        InsertFormula(new System.Windows.Controls.MenuItem{Tag="$P_{RV}$"},e);
        Check(Heading.Text=="压力$P_{RV}$"&&mathWarning==null,"replace formula body");
        Legend.SelectedIndex=Hidden;
        using(var image=Plot.GetImage(640,480))Check(screen.Bounds.IsEmpty,"hide legend");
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
