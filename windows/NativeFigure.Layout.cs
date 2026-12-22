using SkiaSharp;
using ScottPlot.Plottables;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SP=ScottPlot;
using Note=ScottPlot.Plottables.Text;

namespace EONStudio;

internal sealed partial class NativeFigure
{
    // All on-screen and file renderers traverse the same plot actions.
    sealed class Decorations(NativeFigure window):SP.IRenderAction
    {
        public void Render(SP.RenderPack rp)=>window.DrawDecorations(rp);
    }

    const int Hidden=4,Custom=5;
    readonly record struct LegendFrame(SKRect Figure,SKRect Area,SKRect Bounds)
    {
        public SKPoint FromView(Point p,double width,double height)=>new(
            Figure.Left+(float)(p.X/width)*Figure.Width,Figure.Top+(float)(p.Y/height)*Figure.Height);
        public SKPoint FreePosition(float left,float top)=>new(
            Math.Clamp((left-Area.Left)/Math.Max(1,Area.Width-Bounds.Width),0,1),
            Math.Clamp((top-Area.Top)/Math.Max(1,Area.Height-Bounds.Height),0,1));
    }
    LegendFrame screen;
    SKPoint customPosition=new(1,0),grab;
    bool movingLegend,exporting;
    int originalMode;
    SKPoint originalPosition;
    FigureMath? math;
    string? fontName,mathWarning;
    float labelSize;
    SKColor textColor,paperColor;
    FigureMath.Box? titleMath,xMath,yMath;
    readonly Dictionary<Note,FigureMath.Box> noteMath=[];
    readonly List<(Scatter Line,FigureMath.Box Caption)> entries=[];
    SP.PixelPadding xSpace,ySpace;
    TextBox? lastLabel;

    void InitializeLayout()
    {
        Plot.RenderManager.RenderActions.Add(new Decorations(this));
        xSpace=((SP.AxisPanels.AxisBase)Plot.Axes.Bottom).EmptyLabelPadding;
        ySpace=((SP.AxisPanels.AxisBase)Plot.Axes.Left).EmptyLabelPadding;
        Closed+=(_,_)=>{math?.Dispose();};
        foreach(var field in new[]{Heading,XTitle,YTitle,CurveName,NoteText}){
            field.GotKeyboardFocus+=(_,_)=>lastLabel=field;
            field.ToolTip=@"用 $…$ 输入公式，如 $P_{LV}$、$\frac{\Delta P}{Q}$、$\sqrt{A}$";
        }
        PlotSurface.Cursor=Cursors.SizeAll;
        PlotSurface.PreviewMouseDown+=(_,e)=>{
            if(e.ChangedButton!=MouseButton.Left||!OverLegend(e.GetPosition(View)))return;
            if(!PlotSurface.CaptureMouse())return;
            StartDrag(CursorPoint(e.GetPosition(View)));
            e.Handled=true;
        };
        PlotSurface.PreviewMouseMove+=(_,e)=>{
            var p=e.GetPosition(View);
            if(movingLegend&&e.LeftButton!=MouseButtonState.Pressed)EndDrag();
            PlotSurface.ForceCursor=movingLegend||OverLegend(p);
            if(!movingLegend)return;
            MoveLegend(CursorPoint(p));
            e.Handled=true;
        };
        PlotSurface.PreviewMouseUp+=(_,e)=>{
            if(!movingLegend||e.ChangedButton!=MouseButton.Left)return;
            MoveLegend(CursorPoint(e.GetPosition(View)));
            EndDrag();e.Handled=true;
        };
        PlotSurface.LostMouseCapture+=(_,_)=>{movingLegend=false;PlotSurface.ForceCursor=false;};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape||!movingLegend)return;
            CancelDrag();e.Handled=true;
        };
    }

    SKPoint CursorPoint(Point p)=>screen.FromView(p,Math.Max(1,View.ActualWidth),Math.Max(1,View.ActualHeight));
    bool OverLegend(Point p)=>Legend.SelectedIndex!=Hidden&&entries.Count>0&&screen.Bounds.Contains(CursorPoint(p));
    void StartDrag(SKPoint cursor)
    {
        originalMode=Legend.SelectedIndex;originalPosition=customPosition;
        grab=new(cursor.X-screen.Bounds.Left,cursor.Y-screen.Bounds.Top);
        movingLegend=true;PlotSurface.ForceCursor=true;
    }
    void MoveLegend(SKPoint cursor)
    {
        customPosition=screen.FreePosition(cursor.X-grab.X,cursor.Y-grab.Y);
        if(Legend.SelectedIndex!=Custom)Legend.SelectedIndex=Custom;
        else View.Refresh();
    }
    void EndDrag()
    {
        movingLegend=false;
        if(PlotSurface.IsMouseCaptured)PlotSurface.ReleaseMouseCapture();
        PlotSurface.ForceCursor=false;
    }
    void CancelDrag()
    {
        EndDrag();
        customPosition=originalPosition;
        Legend.SelectedIndex=originalMode;View.Refresh();
    }

    void FormulaMenu(object sender,RoutedEventArgs e)
    {
        var button=(Button)sender;
        button.ContextMenu.PlacementTarget=button;
        button.ContextMenu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen=true;
    }
    void InsertFormula(object sender,RoutedEventArgs e)
    {
        string sample=(string)((MenuItem)sender).Tag;
        var field=lastLabel is {IsVisible:true}?lastLabel:Heading;
        if(!field.IsVisible){
            if(CurveName.IsVisible)field=CurveName;
            else{
                ((RadioButton)Sections.Children[3]).IsChecked=true;
                AddNote(sender,e);field=NoteText;field.SelectAll();
            }
        }
        bool append=lastLabel!=field&&field.SelectionLength==0&&field.Text.Length>0;
        int start=append?field.Text.Length:field.SelectionStart;
        bool inside=!append&&!field.SelectedText.Contains('$')&&field.Text[..start].Count(c=>c=='$')%2==1
            &&field.Text[(start+field.SelectionLength)..].Contains('$');
        string insert=inside?sample[1..^1]:append?" "+sample:sample;
        if(field.Text.Length-field.SelectionLength+insert.Length>field.MaxLength){
            Status("此处可输入的文字已达上限。",true);return;
        }
        if(append)field.Select(start,0);
        field.SelectedText=insert;
        if(field==NoteText)ApplyMark(sender,e);
        field.Focus();
        field.Select(start+(inside?0:append?2:1),sample.Length-2);
    }

    void PrepareDecorations(string font,float size,SP.Color ink,SP.Color paper)
    {
        if(font!=fontName||size!=labelSize){
            math?.Dispose();math=new FigureMath(font);fontName=font;labelSize=size;
        }
        textColor=ink.ToSKColor();paperColor=paper.ToSKColor();mathWarning=null;
        FigureMath.Box Layout(string value,float pixels){
            var box=math!.Layout(value,pixels,out var issue);
            mathWarning??=issue;
            return box;
        }
        FigureMath.Box? Formula(string value,float pixels)=>FigureMath.HasFormula(value)?Layout(value,pixels):null;
        titleMath=Formula(Heading.Text,size+5);
        xMath=Formula(XTitle.Text,size);
        yMath=Formula(YTitle.Text,size);
        Plot.Title(titleMath==null?Heading.Text:"");
        Plot.XLabel(xMath==null?XTitle.Text:"");
        Plot.YLabel(yMath==null?YTitle.Text:"");
        Plot.Axes.Title.MinimumSize=titleMath==null?0:titleMath.Height+8;
        ((SP.AxisPanels.AxisBase)Plot.Axes.Bottom).EmptyLabelPadding=xMath==null?xSpace:new SP.PixelPadding(xMath.Height/2+6);
        ((SP.AxisPanels.AxisBase)Plot.Axes.Left).EmptyLabelPadding=yMath==null?ySpace:new SP.PixelPadding(yMath.Height/2+6);
        Plot.HideLegend();
        entries.Clear();
        if(Legend.SelectedIndex!=Hidden)
            foreach(var line in curves.Where(c=>c.IsVisible&&!string.IsNullOrWhiteSpace(c.LegendText)))
                entries.Add((line,Layout(line.LegendText,size)));
        noteMath.Clear();
        foreach(var n in marks.OfType<Note>()){
            n.IsVisible=!FigureMath.HasFormula(n.LabelText);
            if(!n.IsVisible)noteMath[n]=Layout(n.LabelText,size);
        }
    }

    static SKRect RectOf(SP.PixelRect rect)=>new(rect.Left,rect.Top,rect.Right,rect.Bottom);
    void DrawDecorations(SP.RenderPack rp)
    {
        var area=RectOf(rp.DataRect);
        var figure=RectOf(rp.ScaledFigureRect);
        var canvas=rp.Canvas;
        using var paint=new SKPaint{IsAntialias=true,Color=textColor};
        titleMath?.Center(canvas,paint,area.MidX,figure.Top+titleMath.Height/2+4,area.Width);
        xMath?.Center(canvas,paint,area.MidX,figure.Bottom-xMath.Height/2-5,area.Width);
        if(yMath!=null){
            canvas.Save();
            canvas.Translate(figure.Left+yMath.Height/2+5,area.MidY);
            canvas.RotateDegrees(-90);
            yMath.Center(canvas,paint,0,0,area.Height);
            canvas.Restore();
        }
        if(noteMath.Count!=0){
            canvas.Save();
            canvas.ClipRect(area);
            foreach(var (n,box) in noteMath){
                paint.Color=n.LabelFontColor.ToSKColor();
                float x=Plot.Axes.Bottom.GetPixel(n.Location.X,rp.DataRect);
                float y=Plot.Axes.Left.GetPixel(n.Location.Y,rp.DataRect);
                box.Draw(canvas,paint,x,y+(box.Up-box.Down)/2);
            }
            canvas.Restore();
        }
        var bounds=DrawLegend(rp,area,paint);
        if(!exporting)screen=new(figure,area,bounds);
    }

    SKRect DrawLegend(SP.RenderPack rp,SKRect area,SKPaint paint)
    {
        if(entries.Count==0||area.Width<16||area.Height<16)return SKRect.Empty;
        float pad=labelSize*.6f,symbol=labelSize*2,gap=labelSize*.32f;
        float width=pad*3+symbol+entries.Max(v=>v.Caption.Width);
        float height=pad*2+entries.Sum(v=>v.Caption.Height)+gap*(entries.Count-1);
        float scale=Math.Min(1,Math.Min((area.Width-2)/width,(area.Height-2)/height));
        float dx=area.Width-width*scale,dy=area.Height-height*scale;
        float marginX=Math.Min(dx/2,9),marginY=Math.Min(dy/2,9);
        var mode=Legend.SelectedIndex;
        float left=area.Left+(mode==Custom?customPosition.X*dx:mode is 0 or 2?dx-marginX:marginX);
        float top=area.Top+(mode==Custom?customPosition.Y*dy:mode is 2 or 3?dy-marginY:marginY);
        var canvas=rp.Canvas;
        canvas.Save();
        try{
            canvas.Translate(left,top);canvas.Scale(scale);
            paint.Color=paperColor;
            canvas.DrawRoundRect(0,0,width,height,4,4,paint);
            paint.Style=SKPaintStyle.Stroke;paint.StrokeWidth=1;
            paint.Color=textColor.WithAlpha(130);
            canvas.DrawRoundRect(0,0,width,height,4,4,paint);
            paint.Style=SKPaintStyle.Fill;paint.Color=textColor;
            float row=pad;
            foreach(var (line,caption) in entries){
                float center=row+caption.Height/2;
                if(line.LineWidth>0)SP.Drawing.DrawLine(canvas,rp.Paint,new SP.Pixel(pad,center),new SP.Pixel(pad+symbol,center),line.LineStyle);
                if(line.MarkerSize>0)SP.Drawing.DrawMarker(canvas,rp.Paint,new SP.Pixel(pad+symbol/2,center),line.MarkerStyle);
                caption.Draw(canvas,paint,pad*2+symbol,row+caption.Up);
                row+=caption.Height+gap;
            }
        }finally{canvas.Restore();}
        return SKRect.Create(left,top,width*scale,height*scale);
    }
}
