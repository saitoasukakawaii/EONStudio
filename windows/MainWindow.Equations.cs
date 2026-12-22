using SkiaSharp;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EONStudio;

// Rasterize only on first display. Frozen images can be shared by all three
// WPF surfaces without retaining native fonts or canvases between selections.
internal static class EquationImage
{
    static readonly Dictionary<(string,int),BitmapSource> images=[];
    internal static BitmapSource Render(string line,int size)
    {
        if(images.TryGetValue((line,size),out var source))return source;
        const int scale=3;
        using var math=new FigureMath("Microsoft YaHei UI");
        var box=math.Layout("$"+line+"$",size*scale,out var issue);
        if(issue!=null)throw new FormatException(line+"  "+issue);
        int w=(int)Math.Ceiling(box.Width)+4*scale,h=(int)Math.Ceiling(box.Height)+4*scale;
        using var pixels=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
        using var canvas=new SKCanvas(pixels);
        using var paint=new SKPaint{IsAntialias=true,Color=new SKColor(24,54,96)};
        canvas.Clear(SKColors.Transparent);
        box.Center(canvas,paint,w/2f,h/2f,w);
        canvas.Flush();
        source=BitmapSource.Create(w,h,96*scale,96*scale,PixelFormats.Pbgra32,null,
            pixels.GetPixels(),pixels.ByteCount,pixels.RowBytes);
        source.Freeze();
        if(images.Count>=128)images.Clear();
        images[(line,size)]=source;
        return source;
    }

    internal static Image View(string line,int size)
    {
        var image=new Image{Source=Render(line,size),Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(image,line);
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
        return image;
    }
}

public partial class MainWindow
{
    Window? equationWindow;
    ModuleEquations? selectedEquations;
    string? equationTitle;
    static readonly Brush equationTint=new SolidColorBrush(Color.FromRgb(242,247,255));

    void PaletteEquations(Button button,string kind,ModuleIcon icon)
    {
        var law=ModuleEquations.For(kind);
        if(law==null)return;
        var entry=new MenuItem{Header="查看公式说明"};
        entry.Click+=(_,_)=>ShowEquations(icon.Title+"  ·  "+kind,law);
        button.ContextMenu=new ContextMenu{Items={entry}};
        ToolTipService.SetShowDuration(button,20000);
        button.ToolTipOpening+=(_,_)=>{
            if(button.ToolTip is not System.Windows.Controls.ToolTip)
                button.ToolTip=EquationTip(icon.Title+"  ·  "+kind,law,true);
        };
    }

    void BlockTip(object sender,ToolTipEventArgs e)
    {
        if(sender is not FrameworkElement {DataContext:Block item} tile)return;
        if(Editor.IsDragging||ModuleEquations.For(item.Kind,item.Parameters) is not { } law){
            e.Handled=true;return;
        }
        tile.ToolTip=EquationTip(item.Icon.Title+"  ·  "+item.Id,law,false);
    }

    ToolTip EquationTip(string title,ModuleEquations law,bool palette)
    {
        var panel=new StackPanel{Width=276,Margin=new Thickness(6,4,6,4)};
        panel.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new Border{Background=equationTint,CornerRadius=new CornerRadius(6),Padding=new Thickness(6,8,6,8),
            Margin=new Thickness(0,8,0,8),Child=EquationImage.View(law.Lines[0],18)});
        panel.Children.Add(new TextBlock{Text=law.Summary,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text=(palette?"点击或拖至画布    ·    ":"")+"右键查看公式说明",Foreground=Brushes.SlateGray,
            FontSize=12,Margin=new Thickness(0,6,0,0)});
        return new ToolTip{Content=panel,Background=Brushes.White,BorderBrush=(Brush)FindResource("Line")};
    }

    void InspectEquations(Block? item)
    {
        var law=item==null?null:ModuleEquations.For(item.Kind,item.Parameters);
        EquationCard.Visibility=law==null?Visibility.Collapsed:Visibility.Visible;
        selectedEquations=law;
        if(item==null||law==null){
            EquationPreview.Content=null;
            equationWindow?.Close();
            return;
        }
        EquationPreview.Content=EquationImage.View(law.Lines[0],17);
        EquationCard.ToolTip=law.Summary;
        AutomationProperties.SetName(EquationCard,"查看公式说明 · "+item.Icon.Title+"   "+law.Summary);
        if(equationWindow!=null)ShowEquations(item.Icon.Title+"  ·  "+item.Id,law,false);
    }

    void InspectLaw(object sender,RoutedEventArgs e)
    {
        if(Tree.SelectedItem is Block item&&selectedEquations!=null)
            ShowEquations(item.Icon.Title+"  ·  "+item.Id,selectedEquations);
    }

    void BlockLaw(object sender,RoutedEventArgs e)
    {
        if(sender is MenuItem {Parent:ContextMenu {PlacementTarget:FrameworkElement {DataContext:Block item}}}){
            if(ModuleEquations.For(item.Kind,item.Parameters) is { } law)
                ShowEquations(item.Icon.Title+"  ·  "+item.Id,law);
            else Message("该模块还没有公式说明");
        }
    }

    void ShowEquations(string title,ModuleEquations law,bool activate=true)
    {
        if(equationWindow==null){
            equationWindow=new Window{Owner=this,Title="公式说明",Width=590,Height=555,MinWidth=400,MinHeight=320,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Brushes.White,FontFamily=FontFamily,
                FontSize=14,Foreground=Foreground,UseLayoutRounding=true,ShowInTaskbar=false};
            equationWindow.Closed+=(_,_)=>{equationWindow=null;equationTitle=null;};
            equationWindow.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;equationWindow?.Close();}};
        }
        if(equationTitle!=title||equationWindow.Tag is not ModuleEquations old||old.Summary!=law.Summary||
           old.Notes!=law.Notes||!old.Lines.SequenceEqual(law.Lines)){
            equationTitle=title;
            equationWindow.Tag=law;
            var root=new DockPanel();
            var heading=new TextBlock{Text=title,FontSize=19,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
            DockPanel.SetDock(heading,Dock.Top);
            root.Children.Add(heading);
            var footer=new DockPanel{Margin=new Thickness(0,12,0,0)};
            var copy=new Button{Content="复制公式",Style=(Style)FindResource("Outline"),ToolTip="复制带 $ 分隔符的公式文本"};
            copy.Click+=(_,_)=>{
                try{
                    Clipboard.SetText(law.CopyText);
                    copy.Content="已复制";
                }catch(ExternalException){copy.Content="复制失败，请重试";}
            };
            DockPanel.SetDock(copy,Dock.Right);footer.Children.Add(copy);
            footer.Children.Add(new TextBlock{Text="选中其他模块可切换说明",FontSize=12,Foreground=Brushes.SlateGray,
                TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var body=new StackPanel{Margin=new Thickness(0,0,5,0)};
            body.Children.Add(new TextBlock{Text=law.Summary,Margin=new Thickness(0,9,0,13),TextWrapping=TextWrapping.Wrap});
            var formulas=new StackPanel();
            foreach(var line in law.Lines){
                var view=EquationImage.View(line,21);
                view.Margin=new Thickness(0,7,0,7);
                formulas.Children.Add(view);
            }
            body.Children.Add(new Border{Background=equationTint,CornerRadius=new CornerRadius(9),Padding=new Thickness(12,8,12,8),Child=formulas});
            body.Children.Add(new TextBlock{Text="符号与适用条件",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,18,0,6)});
            body.Children.Add(new TextBlock{Text=law.Notes,LineHeight=24,TextWrapping=TextWrapping.Wrap,Foreground=(Brush)FindResource("Ink")});
            root.Children.Add(new ScrollViewer{Content=body,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            equationWindow.Content=new Border{Background=Brushes.White,Padding=new Thickness(22,18,22,16),Child=root};
        }
        if(!equationWindow.IsVisible)equationWindow.Show();
        if(activate){
            if(equationWindow.WindowState==WindowState.Minimized)equationWindow.WindowState=WindowState.Normal;
            equationWindow.Activate();
        }
    }
}
