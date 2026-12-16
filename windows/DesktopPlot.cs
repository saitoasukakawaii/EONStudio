using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace EONStudio;

internal static class DesktopPlot
{
    // The legacy workspace, spatial profiles and wave analysis all use ScottPlot.
    // Copy the plotted coordinates. Changing a figure must not edit solver data.
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(WpfPlot),Control.PreviewMouseDoubleClickEvent,
            new MouseButtonEventHandler(Open),true);
    }

    static async void Open(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left||sender is not WpfPlot chart)return;
        var owner=Window.GetWindow(chart);
        if(owner==null)return;
        var plot=chart.Plot;
        var curves=plot.GetPlottables<Scatter>().Where(s=>s.IsVisible).ToArray();
        if(curves.Length==0)return;
        e.Handled=true;
        var view=new WebView2();
        var window=new Window { Owner=owner,Title="后处理绘图",Content=view,
            Width=Math.Min(1240,SystemParameters.WorkArea.Width),
            Height=Math.Min(840,SystemParameters.WorkArea.Height),
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        window.Closed+=(_,_)=>view.Dispose();
        try
        {
            var series=curves.Select((line,i)=>new {
                name=string.IsNullOrWhiteSpace(line.LegendText)?"曲线 "+(i+1):line.LegendText,
                p=line.Data.GetScatterPoints().Select(point=>new[]{point.X,point.Y}).ToArray(),
                discrete=line.LineWidth==0
            }).ToList();
            var data=series.SelectMany(s=>s.p).ToArray();
            if(data.Length==0){view.Dispose();return;}
            foreach(var marker in plot.GetPlottables<VerticalLine>().Where(s=>s.IsVisible))
                series.Add(new {name="标记 "+marker.X.ToString("G6"),p=new[]{
                    new[]{marker.X,data.Min(p=>p[1])},new[]{marker.X,data.Max(p=>p[1])}},discrete=false});
            var spec=JsonSerializer.Serialize(new {
                title=owner.Title,xlabel=plot.Axes.Bottom.Label.Text,ylabel=plot.Axes.Left.Label.Text,
                series,localOnly=true
            });
            var root=RuntimeFiles.Root;
            await Task.Run(()=>RuntimeFiles.Verify(root,CancellationToken.None));
            if(!owner.IsVisible){view.Dispose();return;}
            window.Show();
            var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Tools.Home,"WebView2"));
            await view.EnsureCoreWebView2Async(environment);
            var core=view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            const string host="studio-plot.invalid";
            const string url="https://"+host+"/studio_window.html?view=figure";
            core.SetVirtualHostNameToFolderMapping(host,Path.Combine(root,"gui","static"),CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting+=(_,args)=>args.Cancel=args.Uri!=url;
            core.NewWindowRequested+=(_,args)=>args.Handled=true;
            core.WindowCloseRequested+=(_,_)=>window.Close();
            await core.AddScriptToExecuteOnDocumentCreatedAsync("if(location.href==='"+url+"')window.studioDesktopPlot="+spec+";");
            core.Navigate(url);
        }
        catch(Exception error)
        {
            window.Close();
            if(owner.IsVisible)MessageBox.Show(owner,error.Message,"无法打开后处理绘图");
        }
    }
}
