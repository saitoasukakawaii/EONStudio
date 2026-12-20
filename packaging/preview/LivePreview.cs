using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EONStudio;

// Compiled only into build/preview/app by start.py.
internal sealed partial class WorkbenchWindow
{
    static bool IsUnitsPreview => Environment.GetEnvironmentVariable("EON_PREVIEW_UNITS")=="1" ||
        new DirectoryInfo(AppContext.BaseDirectory).Name=="app-units";
    readonly string previewRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    readonly CheckBox refreshEnabled = new() { Content="自动刷新", IsChecked=true, Foreground=Brushes.White,
        Margin=new Thickness(14,0,10,0), VerticalAlignment=VerticalAlignment.Center };
    readonly TextBlock previewState = new() { Foreground=Brushes.White, VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(8,0,0,0) };
    readonly DispatcherTimer watcher = new() { Interval=TimeSpan.FromMilliseconds(450) };
    readonly Dictionary<WebView2, HashSet<string>> pages = new();
    readonly HashSet<WebView2> pending = new();
    Dictionary<string, (string path, long version)> assets = new();
    string sourceDir => Path.GetFullPath(Path.Combine(previewRoot, "../../workbench"));

    void PreviewLog(string line)
    {
        try { File.AppendAllText(Path.Combine(previewRoot,"preview.log"), $"{DateTime.Now:HH:mm:ss.fff} {line}\n"); }
        catch(IOException) { }
    }

    Dictionary<string,(string path,long version)> Snapshot()
    {
        var result=new Dictionary<string,(string,long)>();
        foreach (var dir in new[]{sourceDir, Path.Combine(previewRoot,"overrides")})
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
                if (file.Extension is ".css" or ".js" or ".html" && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    result["/"+file.Name]=(file.FullName,file.LastWriteTimeUtc.Ticks);
        return result;
    }

    void ShowPreviewStatus(string message)
    {
        previewState.Text = pending.Count>0 ? "有页面待更新，请先保存，再点「刷新当前页」" : message;
    }

    void StartPreview(StackPanel bar)
    {
        Title="EONStudio  ·  开发预览"+(IsUnitsPreview?"  ·  统一建模 · 工况与结果预览":Environment.GetEnvironmentVariable("EON_PREVIEW_PORTS")=="1"?"  ·  统一建模 · 0D 端口与动脉树":Environment.GetEnvironmentVariable("EON_PREVIEW_SELECTION")=="1"?"  ·  统一建模 · 框选编辑":Environment.GetEnvironmentVariable("EON_PREVIEW_UNIFIED")=="1"?"  ·  统一建模工作台":Environment.GetEnvironmentVariable("EON_PREVIEW_CANVAS")=="1"?"  ·  边界与波分析":Environment.GetEnvironmentVariable("EON_PREVIEW_TREE")=="1"?"  ·  1D 工况":"");
        assets=Snapshot();
        bar.Children.Add(refreshEnabled);
        var refresh=new Button { Content="刷新当前页" };
        refresh.Click+=(_,_)=>{
            if (tabs.SelectedContent is WebView2 view && view.CoreWebView2!=null &&
                MessageBox.Show(this,"将重新加载当前页并关闭关联子窗口，未保存的内容会丢失。继续？",
                    "开发预览",MessageBoxButton.OKCancel)==MessageBoxResult.OK)
                view.CoreWebView2.Reload();
        };
        bar.Children.Add(refresh);
        bar.Children.Add(previewState);
        ShowPreviewStatus("开发预览");
        refreshEnabled.Unchecked+=(_,_)=>previewState.Text="已暂停自动刷新";
        refreshEnabled.Checked+=(_,_)=>ShowPreviewStatus("开发预览");
        watcher.Tick+=async (_,_)=>{
            if(refreshEnabled.IsChecked!=true)return;
            watcher.Stop();
            try
            {
                var next=Snapshot();
                var changes=assets.Keys.Union(next.Keys).Where(k=>assets.GetValueOrDefault(k)!=next.GetValueOrDefault(k)).ToArray();
                if(changes.Length==0)return;
                assets=next;
                PreviewLog("changed "+string.Join(" ",changes));
                foreach(var (page,used) in pages.ToArray())
                    if(pages.ContainsKey(page))await RefreshPage(page,changes.Where(used.Contains).ToArray());
            }
            catch(Exception ex){ PreviewLog(ex.Message); ShowPreviewStatus("更新失败，请手动刷新"); }
            finally { if(!lifetime.IsCancellationRequested)watcher.Start(); }
        };
        watcher.Start();
        Closed+=(_,_)=>watcher.Stop();
    }

    async Task EnablePreview(WebView2 view)
    {
        var core=view.CoreWebView2;
        var used=pages[view]=new HashSet<string>();
        core.NavigationStarting+=(_,_)=>{used.Clear(); pending.Remove(view); ShowPreviewStatus("开发预览");};
        core.AddWebResourceRequestedFilter(origin!.AbsoluteUri+"*",CoreWebView2WebResourceContext.All);
        core.WebResourceRequested+=(_,args)=>{
            if(args.Request.Method!="GET" || !Uri.TryCreate(args.Request.Uri,UriKind.Absolute,out var uri) || !Local(uri))return;
            var key=uri.AbsolutePath=="/"?"/index.html":uri.AbsolutePath;
            string? mime=Path.GetExtension(key) switch { ".css"=>"text/css",".html"=>"text/html",".js"=>"text/javascript",_=>null };
            if(mime==null)return;
            used.Add(key);
            if(!assets.TryGetValue(key,out var file))return;
            try
            {
                const string headers="\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nCross-Origin-Resource-Policy: same-origin\r\n"+
                    "Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; object-src 'none'; frame-ancestors 'none'; base-uri 'none'";
                args.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(File.ReadAllBytes(file.path)),200,
                    "OK","Content-Type: "+mime+"; charset=utf-8"+headers);
            }
            catch(IOException ex){ PreviewLog(ex.Message); }
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            (() => {
              for (const type of ['input','change','pointerdown','keydown','drop'])
                window.addEventListener(type, e => { if(e.isTrusted) window.__previewTouched=true; }, true);
            })()
            """);
        core.NavigationCompleted+=async (_,e)=>{
            if(!e.IsSuccess){PreviewLog("navigation failed "+e.WebErrorStatus);return;}
            try
            {
                var ready=await core.ExecuteScriptAsync("[location.pathname,document.readyState,document.querySelectorAll('#modes a').length,!!document.getElementById('canvas-panel'),document.styleSheets.length,document.querySelectorAll('#tree-port option').length,document.querySelector('#tree-cycles')?.value]");
                PreviewLog("loaded "+ready);
            }
            catch(Exception ex){PreviewLog(ex.Message);}
        };
    }

    async Task RefreshPage(WebView2 page,string[] changes)
    {
        if(changes.Length==0 || page.CoreWebView2 is not {} core || page.Source is not {} url || !Local(url))return;
        if(changes.All(n=>n.EndsWith(".css")))
        {
            var result=await core.ExecuteScriptAsync($$"""
                (() => {
                  const paths={{JsonSerializer.Serialize(changes)}};
                  const links=[...document.querySelectorAll('link[rel="stylesheet"]')].filter(el=>paths.includes(new URL(el.href).pathname));
                  for(const el of links){
                    const href=new URL(el.href);
                    href.searchParams.set('_preview',Date.now());
                    el.href=href.href;
                  }
                  return links.length;
                })()
                """);
            if(result!="0")
            {
                await Task.Delay(160);
                var applied=await core.ExecuteScriptAsync("[location.pathname,[...document.styleSheets].filter(x=>x.href?.includes('_preview=')).length,getComputedStyle(document.documentElement).getPropertyValue('--preview-probe')]");
                PreviewLog("css "+applied);
                ShowPreviewStatus($"样式已更新  {DateTime.Now:HH:mm:ss}");
                return;
            }
        }
        // A model edit, open plot or active dialog must not disappear on a save.
        if(OwnedWindows.Count>0 || await core.ExecuteScriptAsync("!!window.__previewTouched || !!window.opener || !!document.querySelector('dialog[open]')")!="false")
        {
            pending.Add(page);
            ShowPreviewStatus("");
            PreviewLog("deferred "+url.AbsolutePath);
            return;
        }
        if(pages.ContainsKey(page))
        {
            PreviewLog("reload "+url.AbsolutePath);
            core.Reload();
        }
    }

    void ForgetPreview(WebView2 view)
    {
        pages.Remove(view);
        pending.Remove(view);
        ShowPreviewStatus("开发预览");
    }
}
