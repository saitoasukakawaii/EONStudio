using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScottPlot.Plottables;
using ScottPlot.TickGenerators;
using ScottPlot.WPF;
using Ink=ScottPlot.Color;
using Line=ScottPlot.LinePattern;
using Note=ScottPlot.Plottables.Text;

namespace EONStudio;

internal sealed partial class NativeFigure:Window
{
    internal FigureData Data {get;}
    readonly List<Scatter> curves=[];
    readonly List<ScottPlot.IPlottable> marks=[];
    static readonly ScottPlot.Alignment[] corners=[ScottPlot.Alignment.UpperRight,ScottPlot.Alignment.UpperLeft,
        ScottPlot.Alignment.LowerRight,ScottPlot.Alignment.LowerLeft];
    static readonly Line[] patterns=[Line.Solid,Line.Dashed,Line.Dotted];
    static readonly CultureInfo invariant=CultureInfo.InvariantCulture;
    bool loading;
    ScottPlot.Plot Plot=>View.Plot;

    internal static void Open(Window owner,WpfPlot chart)
    {
        if(FigureData.Snapshot(chart.Plot) is {} data)
            Open(owner,owner is MainWindow main?main.FullResolution(chart,data):data);
    }
    internal static void Open(Window owner,FigureData data)=>new NativeFigure(owner,data).Show();

    NativeFigure(Window owner,FigureData data)
    {
        InitializeComponent();
        Data=data;Owner=owner;
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Summary.Text=$"{data.Curves.Length} 条曲线   ·   {data.Curves.Sum(c=>c.X.Length):N0} 个采样点";
        Legend.ItemsSource=new[]{"右上","左上","右下","左下","隐藏"};
        Typeface.ItemsSource=new[]{"Microsoft YaHei UI","SimSun","Arial","Times New Roman","Segoe UI"};
        Pattern.ItemsSource=new[]{"实线","虚线","点线"};
        for(int i=0;i<Sections.Children.Count;i++){
            int index=i;
            ((RadioButton)Sections.Children[i]).Checked+=(_,_)=>{
                for(int j=0;j<Pages.Children.Count;j++)
                    Pages.Children[j].Visibility=j==index?Visibility.Visible:Visibility.Collapsed;
                Inspector.ScrollToTop();
                if(index==2)ReadLimits();
            };
        }
        foreach(var hex in new[]{"#2563EB","#00978B","#E34364","#8054DC","#D97706","#22324A","#74859A"}){
            var swatch=new Button{ToolTip=hex,MinHeight=26,Padding=new Thickness(0),
                Background=(Brush)new BrushConverter().ConvertFromString(hex)!};
            swatch.Click+=(_,_)=>CurveColor.Text=hex;
            Swatches.Children.Add(swatch);
        }
        foreach(var box in new[]{Heading,XTitle,YTitle,Paper,InkColor})box.TextChanged+=(_,_)=>StylePlot();
        Legend.SelectionChanged+=(_,_)=>StylePlot();
        Typeface.SelectionChanged+=(_,_)=>StylePlot();
        FontScale.ValueChanged+=(_,_)=>StylePlot();
        GridLines.Click+=(_,_)=>StylePlot();
        CurveChoice.SelectionChanged+=(_,_)=>ShowCurve();
        CurveName.TextChanged+=(_,_)=>UpdateCurve();
        CurveColor.TextChanged+=(_,_)=>UpdateCurve();
        CurveVisible.Click+=(_,_)=>UpdateCurve();
        StrokeWidth.ValueChanged+=(_,_)=>UpdateCurve();
        PointSize.ValueChanged+=(_,_)=>UpdateCurve();
        Pattern.SelectionChanged+=(_,_)=>UpdateCurve();
        MarkChoice.SelectionChanged+=(_,_)=>ShowMark();
        Restore();
    }

    void Status(string message="",bool error=false)
    {
        Hint.Foreground=error?Brushes.Firebrick:(Brush)FindResource("Muted");
        Hint.Text=message.Length>0?message:"正在编辑图形副本，原始求解数据保持不变。";
    }

    void Reset(object sender,RoutedEventArgs e)=>Restore();
    void Restore()
    {
        loading=true;
        Plot.Clear();curves.Clear();marks.Clear();
        Heading.Text=Data.Title;XTitle.Text=Data.XLabel;YTitle.Text=Data.YLabel;
        Legend.SelectedIndex=Data.Curves.Length>1?0:4;
        GridLines.IsChecked=true;FontScale.Value=14;Typeface.SelectedIndex=0;
        Paper.Text="#FFFFFF";InkColor.Text="#23384D";
        foreach(var c in Data.Curves){
            var line=Plot.Add.Scatter(c.X,c.Y);
            line.LegendText=c.Name;line.Color=c.Color;line.LineWidth=c.Width;
            line.MarkerSize=c.Size;line.LinePattern=c.Pattern;curves.Add(line);
        }
        foreach(var m in Data.Marks){
            var v=Plot.Add.VerticalLine(m.X);v.Color=m.Color;v.LineWidth=m.Width;v.LinePattern=m.Pattern;
            v.ExcludeFromLegend=true;marks.Add(v);
        }
        CurveChoice.Items.Clear();
        for(int i=0;i<curves.Count;i++)
            CurveChoice.Items.Add(new ComboBoxItem{Content=$"{i+1}   {curves[i].LegendText}"});
        CurveChoice.SelectedIndex=0;
        loading=false;ShowCurve();RefreshMarks(0);StylePlot();AutoScale();
    }

    static string Hex(Ink c)=>$"#{c.R:X2}{c.G:X2}{c.B:X2}";
    static bool TryColor(TextBox field,out Ink result)
    {
        result=default;
        var s=field.Text.Trim();
        if(s.Length!=7||s[0]!='#'||!s.Skip(1).All(Uri.IsHexDigit))return false;
        result=Ink.FromHex(s);return true;
    }

    void StylePlot()
    {
        if(loading)return;
        if(!TryColor(Paper,out var paper)||!TryColor(InkColor,out var ink)){
            Status("请使用六位颜色值，如 #2563EB。",true);return;
        }
        Plot.Title(Heading.Text);Plot.XLabel(XTitle.Text);Plot.YLabel(YTitle.Text);
        var font=(string)Typeface.SelectedItem;
        float size=(float)FontScale.Value;
        Plot.Axes.Color(ink);
        Plot.FigureBackground.Color=Plot.DataBackground.Color=paper;
        Plot.Grid.IsVisible=GridLines.IsChecked==true;
        Plot.Grid.MajorLineColor=ink.WithOpacity(.13);
        Plot.Grid.MinorLineColor=ink.WithOpacity(.05);
        foreach(var label in new[]{Plot.Axes.Title.Label,Plot.Axes.Left.Label,Plot.Axes.Bottom.Label,
                Plot.Axes.Left.TickLabelStyle,Plot.Axes.Bottom.TickLabelStyle}){
            label.FontName=font;label.FontSize=size;label.ForeColor=ink;
        }
        Plot.Axes.Title.Label.FontSize=size+5;
        if(Legend.SelectedIndex>=0&&Legend.SelectedIndex<corners.Length)Plot.ShowLegend(corners[Legend.SelectedIndex]);
        else Plot.HideLegend();
        Plot.Legend.FontName=font;Plot.Legend.FontSize=size;Plot.Legend.FontColor=ink;
        Plot.Legend.ShowItemsFromHiddenPlottables=false;Plot.Legend.BackgroundColor=paper;
        foreach(var note in marks.OfType<Note>()){note.LabelFontName=font;note.LabelFontSize=size;}
        Status();View.Refresh();
    }

    void ShowCurve()
    {
        if(loading||CurveChoice.SelectedIndex<0)return;
        loading=true;
        var line=curves[CurveChoice.SelectedIndex];
        CurveName.Text=line.LegendText;CurveColor.Text=Hex(line.Color);
        StrokeWidth.Value=line.LineWidth;PointSize.Value=line.MarkerSize;
        Pattern.SelectedIndex=Math.Max(0,Array.IndexOf(patterns,line.LinePattern));
        CurveVisible.IsChecked=line.IsVisible;
        loading=false;
    }

    void UpdateCurve()
    {
        if(loading||CurveChoice.SelectedIndex<0)return;
        if(!TryColor(CurveColor,out var color)){Status("请输入六位曲线颜色，如 #2563EB。",true);return;}
        if(StrokeWidth.Value==0&&PointSize.Value==0){
            Status("线宽和数据点大小不能同时为零。要隐藏曲线，请取消勾选显示曲线。",true);return;
        }
        var line=curves[CurveChoice.SelectedIndex];
        line.LegendText=CurveName.Text;line.IsVisible=CurveVisible.IsChecked==true;
        ((ComboBoxItem)CurveChoice.SelectedItem).Content=$"{CurveChoice.SelectedIndex+1}   {line.LegendText}";
        line.Color=color;line.LineWidth=(float)StrokeWidth.Value;line.MarkerSize=(float)PointSize.Value;
        line.LinePattern=patterns[Pattern.SelectedIndex];
        Status();View.Refresh();
    }

    void Fit(object sender,RoutedEventArgs e)=>AutoScale();
    void AutoScale()
    {
        Plot.Axes.Bottom.TickGenerator=new NumericAutomatic();
        Plot.Axes.Left.TickGenerator=new NumericAutomatic();
        XTicks.Text=YTicks.Text="";
        if(curves.Any(c=>c.IsVisible))Plot.Axes.AutoScale();
        ReadLimits();View.Refresh();Status();
    }
    static string Format(double x)=>x.ToString("R",invariant);
    void ReadLimits(object? sender=null,RoutedEventArgs? e=null)
    {
        var r=Plot.Axes.GetLimits();
        XMin.Text=Format(r.Left);XMax.Text=Format(r.Right);
        YMin.Text=Format(r.Bottom);YMax.Text=Format(r.Top);
    }
    static double Number(string s)
    {
        if(double.TryParse(s,NumberStyles.Float,invariant,out double d)&&double.IsFinite(d))return d;
        throw new InvalidDataException("请输入有限数值，小数点请使用英文句点。");
    }
    static ScottPlot.ITickGenerator Ticks(string raw,double low,double high)
    {
        if(low>=high||!double.IsFinite(high-low))throw new InvalidDataException("坐标上限必须大于下限，且跨度必须有限。");
        if(string.IsNullOrWhiteSpace(raw))return new NumericAutomatic();
        var labels=raw.Split([' ', ',', '，','\t'],StringSplitOptions.RemoveEmptyEntries);
        if(labels.Length is <1 or >40)throw new InvalidDataException("每个轴最多允许 40 个刻度。");
        var values=labels.Select(Number).ToArray();
        if(values[0]<low||values[^1]>high||values.Zip(values.Skip(1)).Any(t=>t.First>=t.Second))
            throw new InvalidDataException("刻度须升序且在坐标范围内。");
        return new NumericManual(values,labels);
    }
    void ApplyAxes(object sender,RoutedEventArgs e)
    {
        try{
            double a=Number(XMin.Text),b=Number(XMax.Text),c=Number(YMin.Text),d=Number(YMax.Text);
            var xt=Ticks(XTicks.Text,a,b);var yt=Ticks(YTicks.Text,c,d);
            Plot.Axes.Bottom.TickGenerator=xt;Plot.Axes.Left.TickGenerator=yt;
            Plot.Axes.SetLimits(a,b,c,d);View.Refresh();Status();
        }catch(InvalidDataException ex){Status(ex.Message,true);}
    }

    void RefreshMarks(int selected)
    {
        MarkChoice.ItemsSource=marks.Select((m,i)=>m is Note n?$"{i+1}   {n.LabelText}":$"{i+1}   竖线   x = {((VerticalLine)m).X:G6}").ToArray();
        MarkChoice.SelectedIndex=Math.Min(selected,marks.Count-1);
        ShowMark();View.Refresh();
    }
    void ShowMark()
    {
        int index=MarkChoice.SelectedIndex;
        MarkFields.Visibility=index<0?Visibility.Collapsed:Visibility.Visible;
        if(index<0)return;
        var mark=marks[index];
        NoteFields.Visibility=mark is Note?Visibility.Visible:Visibility.Collapsed;
        if(mark is Note n){
            MarkX.Text=Format(n.Location.X);MarkY.Text=Format(n.Location.Y);
            NoteText.Text=n.LabelText;MarkColor.Text=Hex(n.LabelFontColor);
        }else if(mark is VerticalLine v){MarkX.Text=Format(v.X);MarkColor.Text=Hex(v.Color);}
    }
    void AddLine(object sender,RoutedEventArgs e)
    {
        var v=Plot.Add.VerticalLine(Plot.Axes.GetLimits().HorizontalCenter);
        v.LinePattern=Line.Dashed;v.Color=Ink.FromHex("#D97706");v.ExcludeFromLegend=true;
        marks.Add(v);RefreshMarks(marks.Count-1);
    }
    void AddNote(object sender,RoutedEventArgs e)
    {
        var note=Plot.Add.Text("标注",Plot.Axes.GetLimits().Center);
        note.LabelFontName=(string)Typeface.SelectedItem;note.LabelFontSize=(float)FontScale.Value;
        note.LabelFontColor=Ink.FromHex("#2563EB");marks.Add(note);RefreshMarks(marks.Count-1);
    }
    void DeleteMark(object sender,RoutedEventArgs e)
    {
        int i=MarkChoice.SelectedIndex;
        if(i<0)return;
        Plot.Remove(marks[i]);marks.RemoveAt(i);RefreshMarks(i);
    }
    void ApplyMark(object sender,RoutedEventArgs e)
    {
        int i=MarkChoice.SelectedIndex;
        if(i<0)return;
        try{
            double x=Number(MarkX.Text);
            if(!TryColor(MarkColor,out var color))throw new InvalidDataException("标注颜色应为六位，如 #2563EB。");
            if(marks[i] is VerticalLine line){line.X=x;line.Color=color;}
            else if(marks[i] is Note n){
                n.Location=new ScottPlot.Coordinates(x,Number(MarkY.Text));
                n.LabelText=NoteText.Text;n.LabelFontColor=color;
            }
            RefreshMarks(i);Status();
        }catch(InvalidDataException ex){Status(ex.Message,true);}
    }
}
