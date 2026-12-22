using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EONStudio;

internal partial class SuiteWindow
{
    GpuView? gpu;
    D3DImage? surface;
    bool scheduled,dirty;
    int fieldTicket;
    string? fallback;
    ViewAdapter SelectedAdapter=>Adapter.SelectedItem as ViewAdapter??ViewAdapter.Cpu;

    async Task DetectAdapters()
    {
        var devices=await Task.Run(()=>GpuView.Adapters);
        if(closed)return;
        Adapter.ItemsSource=devices;
        Adapter.SelectedIndex=0;
    }

    void ChangeAdapter(object sender,SelectionChangedEventArgs e)
    {
        if(Adapter.SelectedItem==null||closed)return;
        var adapter=SelectedAdapter;
        Adapter.ToolTip=adapter.Id<0?fallback??"CPU 软件光栅化":
            $"{adapter.Backend} · {adapter.Name} · {adapter.Memory:N0} MiB 专用显存";
        if(result!=null)PrepareScene();
    }

    void StopScene()
    {
        rendering?.Cancel();rendering=null;
        if(scheduled)CompositionTarget.Rendering-=RenderPending;
        scheduled=dirty=false;
        if(surface!=null){
            surface.Lock();
            try{surface.SetBackBuffer(D3DResourceType.IDirect3DSurface9,IntPtr.Zero);}
            finally{surface.Unlock();}
            surface=null;
        }
        gpu?.Dispose();gpu=null;
        Picture.Source=null;
        LumenLayer.Source=null;
    }

    void FallBack(Exception ex)
    {
        var adapter=SelectedAdapter;
        var next=adapter.Vulkan?GpuView.Adapters.FirstOrDefault(x=>x.Id==adapter.Id&&!x.Vulkan):null;
        next??=ViewAdapter.Cpu;
        fallback=$"{adapter.Backend} 初始化或绘制失败，已切换至 {next.Backend}。{ex.Message}";
        Status.Text=fallback;
        Adapter.SelectedItem=next;
    }

    async void PrepareScene()
    {
        StopScene();
        if(closed||result is not { } data||Adapter.SelectedItem==null)return;
        var adapter=SelectedAdapter;
        if(adapter.Id<0){Draw();return;}
        using var cts=rendering=new();
        try{
            var ready=await Task.Run(()=>GpuView.Upload(adapter,data),cts.Token);
            if(cts.IsCancellationRequested){ready.Dispose();return;}
            gpu=ready;
            surface=new D3DImage();
        }catch(OperationCanceledException){}
        catch(Exception e){if(!cts.IsCancellationRequested)FallBack(e);}
        finally{
            if(rendering==cts){rendering=null;Draw();}
        }
    }

    // Consume at most the latest state per composition tick. In software mode
    // finish the current frame, then draw the most recent pending input.
    void Draw()
    {
        if(setting||closed||result==null||Adapter.SelectedItem==null)return;
        dirty=true;
        if(scheduled||rendering!=null)return;
        scheduled=true;
        CompositionTarget.Rendering+=RenderPending;
    }
    async void RenderPending(object? sender,EventArgs args)
    {
        CompositionTarget.Rendering-=RenderPending;
        scheduled=dirty=false;
        if(closed||result is not { } data||Scene.ActualWidth<10||Scene.ActualHeight<10)return;
        try{
            var frame=Frame(data);
            if(gpu!=null&&surface!=null){
                gpu.Present(surface,data,data.Dual?frame with {Overlay=false}:frame);
                LumenLayer.Source=data.Dual&&frame.Overlay?data.Slice(frame.Axis,frame.Slice,true,true):null;
                if(Picture.Source!=surface)Picture.Source=surface;
                return;
            }
            using var cts=rendering=new();
            try{
                var bmp=await Task.Run(()=>frame.Software(data,cts.Token),cts.Token);
                if(!cts.IsCancellationRequested&&result==data)Picture.Source=bmp;
            }finally{
                if(rendering==cts){rendering=null;if(dirty)Draw();}
            }
        }catch(OperationCanceledException){}
        catch(Exception e){if(gpu!=null)FallBack(e);else Failure(e);}
    }

    SceneFrame Frame(SuiteResult data)
    {
        bool overlay=Overlay.IsChecked==true;
        if(IsVolume){
            int axis=2-Plane.SelectedIndex,index=(int)Slice.Value;
            SliceIndex.Text=$"{index+1} / {Slice.Maximum+1}";
            int x=axis==0?1:0,y=axis==2?1:2;
            double ratio=data.Shape[x]*data.Spacing[x]/(data.Shape[y]*data.Spacing[y]);
            Picture.Width=Math.Min(Scene.ActualWidth,(Scene.ActualHeight-1)*ratio);
            Picture.Height=Picture.Width/ratio;Picture.Stretch=Stretch.Fill;
            return new(data.Shape[x],data.Shape[y],0,0,1,false,overlay,axis,index);
        }
        RangeLow.Text=data.Min.ToString("G5",CultureInfo.InvariantCulture);
        RangeHigh.Text=data.Max.ToString("G5",CultureInfo.InvariantCulture);
        double width=Scene.ActualWidth,height=Scene.ActualHeight;
        double scale=gpu==null?Math.Min(grabbed==null?1.25:.72,1700/Math.Max(width,height)):
            Math.Min(VisualTreeHelper.GetDpi(Scene).DpiScaleX,3840/Math.Max(width,height));
        return new(Math.Max(1,(int)Math.Round(width*scale)),Math.Max(1,(int)Math.Round(height*scale)),
            yaw,pitch,zoom,Cut.IsChecked==true,overlay,0,0);
    }
    BitmapSource SnapshotFrame()
    {
        if(result is {Dual:true} data&&IsVolume)
            return data.Slice(2-Plane.SelectedIndex,(int)Slice.Value,Overlay.IsChecked==true);
        if(gpu!=null&&surface!=null&&Picture.Source==surface)return gpu.Snapshot();
        return Picture.Source as BitmapSource??throw new InvalidOperationException("画面正在更新，请稍后重试");
    }
}
