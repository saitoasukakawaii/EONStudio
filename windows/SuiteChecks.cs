using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

internal partial class SuiteWindow
{
    internal async Task CheckWorkspace(string folder)
    {
        if(Directory.Exists(folder)&&Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException("请指定空的验证目录");
        Directory.CreateDirectory(folder);
        Root.Text=folder;
        static void Check(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
        Check(Application.Current.Windows.OfType<MainWindow>().Count()==0,"Unexpected cardio window");
        await RunJob();
        if(result==null)throw new InvalidDataException(Logs.Text+" "+Status.Text);
        Check(result.Module==Module.Key&&result.Fields.Length>0,"module result");
        if(IsVolume){
            Check(result.Count==81&&result.Handoff&&File.Exists(result.PathOf("mask.mha")),"segmentation");
            Check(result.Data[40]<result.Data[0]*.55&&result.Min>0,"stenosis profile");
            Plane.SelectedIndex=1;Fields.SelectedIndex=1;
        }else if(IsMesh){
            Check(result.Min>0&&result.Max<=1.001&&result.Cut&&result.Handoff,"mesh quality");
            var audit=MeshAudit.Read(HandoffFile());
            Check(audit.Nodes==result.Count&&audit.MinMeanRatio>0,"EONMesh SDK");
        }else{
            Check(result.Fields.Any(x=>x.Contains("压力"))&&result.Fields.Any(x=>x.Contains("速度")),"nodal fields");
            Check(Logs.Text.Contains("status=success"),"solver status");
            if(source.EndsWith(".msh",StringComparison.OrdinalIgnoreCase)){
                Check(result.Max>.6&&result.Min<.4,"pressure range");
                Fields.SelectedIndex=1;
            }
            Cut.IsChecked=true;Toggle(Cut,new RoutedEventArgs());
        }
        async Task WaitForFrame()
        {
            for(int i=0;i<200&&(Picture.Source==null||rendering!=null||scheduled||Fields.SelectedIndex!=result!.Selected);i++)
                await Task.Delay(40);
            Check(Picture.Source!=null&&rendering==null&&!scheduled&&Fields.SelectedIndex==result!.Selected,"missing or stale image");
        }
        await WaitForFrame();
        if(Environment.GetEnvironmentVariable("EON_TEST_REQUIRE_VULKAN")=="1"){
            var renderer=GpuView.Adapters.FirstOrDefault(x=>x.Vulkan)
                ??throw new InvalidDataException("Vulkan adapter unavailable");
            Adapter.SelectedItem=renderer;
            await WaitForFrame();
            Check(gpu!=null&&Picture.Source==surface&&SelectedAdapter==renderer,fallback??"Vulkan fallback");
        }
        var adapter=SelectedAdapter;
        if(Environment.GetEnvironmentVariable("EON_TEST_REQUIRE_GPU")=="1")
            Check(gpu!=null&&Picture.Source==surface,fallback??"expected a hardware renderer");
        var snapshot=SnapshotFrame();
        Check(snapshot.PixelWidth>0&&snapshot.PixelHeight>0,"empty export");
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,folder,Module.Key);
        var report=result;
        var stored=SuiteResult.Read(report.PathOf("result.eonview"));
        stored.Field(report.Selected);
        Check(stored.Data.SequenceEqual(report.Data),"saved values changed");
        stored.Csv(Path.Combine(folder,"export.csv"),stored.Selected);
        Check(File.ReadLines(Path.Combine(folder,"export.csv")).Count()==stored.Count+1,"csv row count");
        Plot(this,new RoutedEventArgs());
        var view=OwnedWindows.OfType<NativeFigure>().Single();
        await MainWindow.CaptureWorkflow((FrameworkElement)view.Content,folder,"post");
        view.Close();
        Width=980;Height=650;
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,folder,"small");
        if(adapter.Id>=0){
            Adapter.SelectedItem=ViewAdapter.Cpu;
            await WaitForFrame();
            Check(gpu==null&&Picture.Source is System.Windows.Media.Imaging.BitmapSource,"CPU switch");
            Adapter.SelectedItem=adapter;
            await WaitForFrame();
            Check(gpu!=null&&Picture.Source==surface&&SelectedAdapter==adapter,"GPU switch");
            if(!IsVolume){
                var sw=System.Diagnostics.Stopwatch.StartNew();
                const int frames=45;
                for(int i=0;i<frames;i++){
                    yaw+=.025;zoom=1+.2*Math.Sin(i*.1);
                    for(int j=0;j<15;j++)Draw();
                    var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Presented(object? sender,EventArgs e){
                        System.Windows.Media.CompositionTarget.Rendering-=Presented;
                        done.TrySetResult();
                    }
                    System.Windows.Media.CompositionTarget.Rendering+=Presented;
                    await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Check(!scheduled&&gpu!=null&&SelectedAdapter==adapter,"dropped update or unexpected fallback");
                }
                gpu!.Finish();
                File.WriteAllText(Path.Combine(folder,"interaction.txt"),
                    $"{adapter.Backend} · {adapter.Name} · {frames} WPF ticks · {sw.Elapsed.TotalMilliseconds/frames:F2} ms/tick");
            }
        }
        File.WriteAllText(Path.Combine(folder,"adapter.txt"),adapter.Backend+" · "+adapter.Name);
        File.WriteAllText(Path.Combine(folder,"passed.txt"),Module.Name+" · "+report.Count+" samples · "+report.Fields.Length+" fields\n"+lastFolder);
    }
}
