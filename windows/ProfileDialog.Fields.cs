using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace EONStudio;

public partial class ProfileDialog
{
    readonly List<Branch> layout;
    ScottPlot.Plottables.VerticalLine? probeMark;
    (Vessel Vessel,string Unit)? painted;
    static readonly Color[] palette=[
        Color.FromRgb(45,29,94),Color.FromRgb(46,88,151),Color.FromRgb(20,144,149),
        Color.FromRgb(107,196,117),Color.FromRgb(252,224,79)];
    static readonly int[] colors=Enumerable.Range(0,257).Select(index=>
    {
        int i=Math.Min(3,index/64);
        var a=palette[i];
        var b=palette[i+1];
        int Blend(int x,int y) => x+(y-x)*(index-i*64)/64;
        return (Blend(a.R,b.R)<<16)|(Blend(a.G,b.G)<<8)|Blend(a.B,b.B);
    }).ToArray();

    void InitRamp()
    {
        var brush=new LinearGradientBrush { StartPoint=new Point(0,0),EndPoint=new Point(1,0) };
        for (int i=0;i<palette.Length;i++) brush.GradientStops.Add(new GradientStop(palette[i],i/4.0));
        Ramp.Background=brush;
    }

    static BitmapSource Raster(Profiles fields,Vessel v,string unit,int? frame)
    {
        int h=frame.HasValue ? 1 : Math.Min(2048,Math.Max(256,fields.Times.Length));
        int w=v.Count;
        int[] pixels=new int[w*h];
        var scale=fields.Scale(unit);
        var t=fields.Times;
        for (int y=0;y<h;y++)
        {
            int index=frame ?? Profiles.Nearest(t,t[0]+(t[^1]-t[0])*(y+.5)/h);
            var values=fields.Row(v,unit,index);
            for (int x=0;x<w;x++)
                pixels[y*w+x]=colors[(int)Math.Round(scale.Fraction(values[x])*256)];
        }
        return BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4);
    }

    void DrawField(Vessel v,string unit,int frame,bool practical)
    {
        if (slice==null) return;
        var scale=profiles.Scale(unit);
        var ends=Analysis.Display(new Trace("",[0,1],[scale.Low,scale.High],unit),practical);
        ScaleMin.Text=$"{ends.Y[0]:G6} {ends.Unit}";
        ScaleMax.Text=$"{ends.Y[1]:G6} {ends.Unit}";
        Ramp.Opacity=scale.Low==scale.High ? .35 : 1;
        Legend.Visibility=View.SelectedIndex==0 ? Visibility.Collapsed : Visibility.Visible;
        if (View.SelectedIndex==1)
        {
            if (painted!=(v,unit))
            {
                Pixels.Source=Raster(profiles,v,unit,null);
                painted=(v,unit);
            }
            var t=profiles.Times;
            HeatTitle.Text=(profiles.Periodic ? "末拍相位" : "采样时间")+" [s] ↓    ·    点击选取时刻与单元    ·    全域固定色标";
            StartTime.Text=$"{t[0]:G6}";
            MidTime.Text=$"{(t[0]+t[^1])/2:G6}";
            EndTime.Text=$"{t[^1]:G6}";
            AxisTitle.Text=practical ? "沿程距离 [mm] →" : "沿程距离 [m] →";
            Endpoint.Text=$"{v.Length*(practical ? 1000 : 1):G7}";
        }
        else if (View.SelectedIndex==2) DrawNetwork(v,unit,frame,practical);
        UpdateCursor();
    }

    void ChangeView(object sender,SelectionChangedEventArgs e)
    {
        if (e.OriginalSource==View && slice!=null) Redraw(sender,e);
    }

    void MoveCell(object sender,RoutedEventArgs e)
    {
        if (slice==null) return;
        if (probeMark!=null)
        {
            probeMark.X=slice.X[(int)Cell.Value];
            Plot.Refresh();
        }
        UpdateCursor();
    }

    void ResizeMap(object sender,SizeChangedEventArgs e) => UpdateCursor();

    void UpdateCursor()
    {
        if (slice==null) return;
        int index=(int)Cell.Value;
        var t=profiles.Times;
        CellReadout.Text=$"单元 {index}    ·    x = {slice.X[index]:G7} {(Practical.IsChecked==true ? "mm":"m")}    ·    {slice.Y[index]:G8} {slice.Unit}";
        if (View.SelectedIndex!=1) return;
        double x=Heat.ActualWidth*(index+.5)/slice.X.Length;
        double y=Heat.ActualHeight*(t[(int)Frame.Value]-t[0])/(t[^1]-t[0]);
        RowMarker.Y1=RowMarker.Y2=y;
        RowMarker.X2=Heat.ActualWidth;
        ColMarker.X1=ColMarker.X2=x;
        ColMarker.Y2=Heat.ActualHeight;
        Canvas.SetLeft(FocusPoint,x-5);
        Canvas.SetTop(FocusPoint,y-5);
    }

    (int Cell,int Frame) Locate(Point p)
    {
        var t=profiles.Times;
        return (Math.Clamp((int)(p.X*slice!.X.Length/Heat.ActualWidth),0,slice.X.Length-1),
            Profiles.Nearest(t,t[0]+(t[^1]-t[0])*p.Y/Heat.ActualHeight));
    }

    void Pick(object sender,MouseButtonEventArgs e)
    {
        if (slice==null) return;
        Pause();
        var hit=Locate(e.GetPosition(Heat));
        Frame.Value=hit.Frame;
        Cell.Value=hit.Cell;
    }

    void Hover(object sender,MouseEventArgs e)
    {
        if (slice==null || Vessels.SelectedItem is not Vessel v) return;
        var hit=Locate(e.GetPosition(Heat));
        string u=units[Quantity.SelectedIndex];
        var raw=profiles.Row(v,u,hit.Frame)[hit.Cell];
        var value=Analysis.Display(new Trace("",[0],[raw],u),Practical.IsChecked==true);
        Heat.ToolTip=$"{profiles.Times[hit.Frame]:G8} s · 单元 {hit.Cell} · {value.Y[0]:G8} {value.Unit}";
    }

    void MeasureCell(object sender,RoutedEventArgs e)
    {
        Pause();
        if (slice==null || Vessels.SelectedItem is not Vessel v) return;
        try
        {
            var series=profiles.Probe(v,units[Quantity.SelectedIndex],(int)Cell.Value,Practical.IsChecked==true);
            new MeasureDialog([series],profiles.Periodic,SourceLabel.Text) { Owner=this }.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"无法测量"); }
    }

    void DrawNetwork(Vessel selected,string unit,int frame,bool practical)
    {
        Network.Children.Clear();
        const double width=236,height=102;
        Network.Width=(layout.Max(b=>b.Column)+1)*width+32;
        Network.Height=(layout.Max(b=>b.Lane)+1)*height+32;
        foreach (var a in layout)
        foreach (var b in layout.Where(b=>a.Vessel.Domain==b.Vessel.Domain && a.Vessel.End==b.Vessel.Start))
        {
            Network.Children.Add(new Line { X1=16+a.Column*width+198,Y1=16+a.Lane*height+40,
                X2=16+b.Column*width,Y2=16+b.Lane*height+40,Stroke=Brushes.SlateGray,StrokeThickness=2 });
        }
        foreach (var branch in layout)
        {
            var v=branch.Vessel;
            bool available=profiles.Units(v).Contains(unit);
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock { Text=v.Label,TextTrimming=TextTrimming.CharacterEllipsis,
                FontWeight=FontWeights.SemiBold,Foreground=Brushes.DarkSlateGray });
            if (available)
            {
                var image=new Image { Height=18,Stretch=Stretch.Fill,Source=Raster(profiles,v,unit,frame),
                    Margin=new Thickness(0,5,0,4),Cursor=Cursors.Cross };
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
                image.MouseLeftButtonDown+=(_,e)=>
                {
                    int i=Math.Clamp((int)(e.GetPosition(image).X/image.ActualWidth*v.Count),0,v.Count-1);
                    Vessels.SelectedItem=v;
                    Cell.Value=i;
                };
                panel.Children.Add(image);
            }
            else panel.Children.Add(new Border { Height=18,Margin=new Thickness(0,5,0,4),Background=Brushes.LightGray });
            var values=available ? profiles.Slice(v,unit,frame,practical) : null;
            panel.Children.Add(new TextBlock { FontSize=11,Foreground=Brushes.SlateGray,
                Text=$"{v.Start} → {v.End}    "+(values==null ? "无数据" : $"{values.Y.Min():G4} 至 {values.Y.Max():G4}"),
                TextTrimming=TextTrimming.CharacterEllipsis });
            var card=new Border { Width=198,Height=82,Child=panel,Background=Brushes.White,
                BorderBrush=v==selected ? Brushes.Teal : Brushes.LightSteelBlue,BorderThickness=new Thickness(v==selected ? 2 : 1),
                CornerRadius=new CornerRadius(6),Padding=new Thickness(10,7,10,5),ToolTip=v.Label };
            Canvas.SetLeft(card,16+branch.Column*width);
            Canvas.SetTop(card,16+branch.Lane*height);
            Network.Children.Add(card);
        }
    }

    void SaveImage(object sender,RoutedEventArgs e)
    {
        Pause();
        SaveView(this,View.SelectedIndex switch { 1=>"map",2=>"network",_=>"profile" });
    }

    internal static void SaveView(Window window,string name)
    {
        var picker=new Microsoft.Win32.SaveFileDialog { DefaultExt=".png",Filter="PNG 图像|*.png",FileName=name+".png" };
        if (picker.ShowDialog(window)!=true) return;
        try { Capture((FrameworkElement)window.Content,MainWindow.ExportPath(picker.FileName,".png")); }
        catch (Exception ex) { MessageBox.Show(window,ex.Message,"无法保存图像"); }
    }

    // Both dialogs have a full-size opaque root with padding. Rendering a
    // margin-bearing child clips the right and bottom edges of the controls.
    internal static void Capture(FrameworkElement view,string file)
    {
        view.UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),
            96,96,PixelFormats.Pbgra32);
        image.Render(view);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        var corners=new byte[4];
        foreach (int x in new[]{1,image.PixelWidth-2})
        foreach (int y in new[]{1,image.PixelHeight-2})
        {
            image.CopyPixels(new Int32Rect(x,y,1,1),corners,4,0);
            if (corners[3]!=255) throw new InvalidDataException("图像背景未完整绘制");
        }
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var stream=File.Create(temp)) png.Save(stream);
            File.Move(temp,file,true);
        }
        finally { File.Delete(temp); }
    }

    internal void SmokeFork(string folder)
    {
        View.SelectedIndex=2;
        foreach (string name in new[]{"left","right","root"})
        {
            var vessel=profiles.Vessels.Single(v=>v.Name==name);
            Vessels.SelectedItem=vessel;
            UpdateLayout();
            if (slice==null || slice.Unit!="mmHg" || !slice.Name.Contains(" · "+name+" ") ||
                Network.Children.OfType<Border>().Count()!=3 || Network.Children.OfType<Line>().Count()!=2)
                throw new InvalidDataException("Bifurcation view or vessel selection failed");
            Waveforms.ExportTable(System.IO.Path.Combine(folder,name+".csv"),"x_mm",[slice],default);
        }
        Capture((FrameworkElement)Content,System.IO.Path.Combine(folder,"fork.png"));
    }

    void InspectSmoke(string folder,string key)
    {
        View.SelectedIndex=1;
        UpdateLayout();
        var hit=Locate(new Point(Heat.ActualWidth*.375,Heat.ActualHeight*.5));
        if (hit.Cell!=7 || Pixels.Source is not BitmapSource pixels || pixels.PixelWidth!=20)
            throw new InvalidDataException("Heatmap cell mapping failed");
        Cell.Value=hit.Cell;
        var v=(Vessel)Vessels.SelectedItem;
        var series=profiles.Probe(v,units[Quantity.SelectedIndex],hit.Cell,true);
        if (series.Y[^1]!=slice!.Y[hit.Cell]) throw new InvalidDataException("Probe and slice disagree");
        Waveforms.Export(System.IO.Path.Combine(folder,"probe-"+key+".csv"),profiles.Periodic,[series],default);
        if (key=="p")
        {
            Frame.Value=hit.Frame;
            Capture((FrameworkElement)Content,System.IO.Path.Combine(folder,"map.png"));
            Frame.Value=Frame.Maximum;
            var measure=new MeasureDialog([series],profiles.Periodic,SourceLabel.Text) { Owner=this };
            measure.Show();
            measure.Smoke(folder);
            Capture((FrameworkElement)measure.Content,System.IO.Path.Combine(folder,"measure.png"));
            measure.Close();
        }
        View.SelectedIndex=2;
        UpdateLayout();
        if (Network.Children.OfType<Border>().Count()!=profiles.Vessels.Length)
            throw new InvalidDataException("Network layout failed");
        if (key=="p") Capture((FrameworkElement)Content,System.IO.Path.Combine(folder,"network.png"));
        View.SelectedIndex=0;
    }
}
