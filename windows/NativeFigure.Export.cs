using Microsoft.Win32;
using SkiaSharp;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace EONStudio;

internal sealed partial class NativeFigure
{
    static readonly string[] formats=["png","svg","pdf","jpg","webp","tif","gif","bmp"];
    void Save(object sender,RoutedEventArgs e)
    {
        if(!int.TryParse(PixelsX.Text,out int w)||!int.TryParse(PixelsY.Text,out int h)||
            w is <320 or >8192||h is <200 or >8192||w*h>24000000){
            Status("导出宽度 320–8192，高度 200–8192，总计不超过 2400 万像素。",true);return;
        }
        var picker=new SaveFileDialog{FileName="figure",AddExtension=true,
            Filter=string.Join("|",formats.Select(f=>$"{f.ToUpperInvariant()} 文件|*.{f}"))};
        if(picker.ShowDialog(this)!=true)return;
        try{
            var file=MainWindow.ExportPath(picker.FileName,"."+formats[picker.FilterIndex-1]);
            Export(file,w,h);
            Status("已导出至 "+file);
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"图形导出失败");}
    }

    internal void Export(string path,int w,int h)
    {
        // File renders have their own size and must not replace the on-screen drag bounds.
        exporting=true;
        try{
            switch(Path.GetExtension(path).ToLowerInvariant()){
                case ".png":Plot.SavePng(path,w,h);break;
                case ".svg":Plot.SaveSvg(path,w,h);break;
                case ".jpg":Plot.SaveJpeg(path,w,h,95);break;
                case ".webp":Plot.SaveWebp(path,w,h,95);break;
                case ".bmp":Plot.SaveBmp(path,w,h);break;
                case ".pdf":
                    using(var output=File.Create(path))
                    using(var pdf=SKDocument.CreatePdf(output)){
                        var canvas=pdf.BeginPage(w,h);
                        Plot.Render(canvas,w,h);
                        pdf.EndPage();pdf.Close();
                    }
                    break;
                case ".tif":case ".gif":
                    using(var bitmap=new MemoryStream(Plot.GetImageBytes(w,h,ScottPlot.ImageFormat.Png))){
                        BitmapEncoder encoder=path.EndsWith(".gif",StringComparison.OrdinalIgnoreCase)
                            ? new GifBitmapEncoder():new TiffBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap,BitmapCreateOptions.None,BitmapCacheOption.OnLoad));
                        using var output=File.Create(path);encoder.Save(output);
                    }
                    break;
                default:throw new InvalidDataException("不支持该导出格式。");
            }
        }finally{exporting=false;View.Refresh();}
    }
}
