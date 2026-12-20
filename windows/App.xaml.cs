using System.IO;
using System.Windows;

namespace EONStudio;

public partial class App : Application
{
    internal static readonly Dictionary<Provider,string?> EnvironmentKeys=new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        // Keep the optional API key out of WebView2, the editor service and solver children.
        foreach(var provider in new[]{Provider.OpenAI,Provider.Gemini,Provider.DeepSeek})
        {
            var name=Providers.KeyName(provider);
            EnvironmentKeys[provider]=Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name,null);
        }
        base.OnStartup(e);
        DesktopPlot.Register();
        try
        {
            if(e.Args is ["--smoke-mesh", var meshPath])
            {
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                await new MeshWindow().Smoke(meshPath);
                Shutdown(0);
                return;
            }
            if(e.Args is ["--liang"] or ["--smoke-liang",_])
            {
                bool testing=e.Args.Length==2;
                var dialog=new ModuleDialog(liangOnly:true) {
                    ShowInTaskbar=!testing, ShowActivated=!testing,
                    WindowStartupLocation=testing?WindowStartupLocation.Manual:WindowStartupLocation.CenterScreen
                };
                if(testing) { dialog.Left=-30000; dialog.Top=-30000; }
                dialog.Show();
                if(testing)
                {
                    var evidence=Directory.CreateDirectory(Path.GetFullPath(e.Args[1]));
                    await dialog.Smoke(Path.Combine(evidence.FullName,"jobs"),evidence.FullName);
                    Shutdown(0);
                }
                return;
            }
            if(e.Args is ["--smoke-editors"])
            {
                try
                {
                    Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
                }
                catch(Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
                {
                    Shutdown(77);
                    return;
                }
                await new WorkbenchWindow().SmokeEditors();
                Shutdown(0);
                return;
            }
            if (e.Args is ["--legacy"])
            {
                new WorkbenchWindow().Show();
                return;
            }
            var window = new MainWindow();
            if(e.Args is ["--native-check" or "--figure-check",var snapshots]){
                window.Show();
                await window.CheckNative(Path.GetFullPath(snapshots),e.Args[0]=="--figure-check");
                Shutdown(0);
                return;
            }
            if(e.Args is ["--native-joint",var sample]&&sample is "series" or "pairedMultiWK" or "pairedTree" or "loop" or "jointLoop" or "avWK" or "avTree" or "avFork")window.LoadJoint(sample);
            else if(e.Args is ["--native-tree",var preset]&&TreeModel.Trees[preset]!=null)window.LoadTreeSample(preset);
            else if(e.Args is ["--native-boundaries"])window.LoadBoundaryExample();
            else if(e.Args.Length==0||e.Args is ["--native"])window.LoadNativeExample();
            window.Show();
            if (e.Args.Length == 2 && e.Args[0]=="--smoke")
            {
                await window.Smoke(new Tools("python.exe",e.Args[1],""));
                Shutdown(0);
            }
            else if (e.Args.Length==2 && e.Args[0]=="--smoke-bundle")
            {
                var tools=Tools.Load();
                if (tools!=RuntimeFiles.Bundled) throw new InvalidDataException("Unexpected external tool settings");
                await window.Smoke(tools);
                await window.SmokeBundle(tools,Path.GetFullPath(e.Args[1]));
                Shutdown(0);
            }
            else window.OfferRecovery();
        }
        catch (Exception ex)
        {
            if (e.Args.Any(arg=>arg is "--native-check" or "--figure-check" or "--smoke-liang" or "--smoke" or "--smoke-bundle" or "--smoke-editors" or "--smoke-mesh")) File.WriteAllText("smoke-error.txt",ex.ToString());
            else MessageBox.Show(ex.Message,"EON Studio");
            Shutdown(1);
        }
    }
}
