using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace EONStudio;

internal sealed record ViewAdapter(int Id,string Name,uint Memory,bool Vulkan=false)
{
    internal string Backend=>Id<0?"CPU":Vulkan?"Vulkan":"D3D11";
    public override string ToString()=>Id<0?"CPU · 兼容模式":Backend+" · "+Name
        .Replace("NVIDIA GeForce ","").Replace("Intel(R) ","").Replace(" Graphics "," ");
    public static readonly ViewAdapter Cpu=new(-1,"CPU",0);
}

internal readonly record struct SceneFrame(int Width,int Height,double Yaw,double Pitch,double Zoom,
    bool Cut,bool Overlay,int Axis,int Slice)
{
    internal BitmapSource Software(SuiteResult data,CancellationToken token)=>
        data.Module=="image"?data.Slice(Axis,Slice,Overlay):
        data.Render(Width,Height,Yaw,Pitch,Zoom,Cut,Overlay,token);
}

// All native arrays are blittable and copied by the driver only at load / field change.
// Keep the D3DImage and Lock/Unlock on the dispatcher. Device creation and the first
// upload happen on a worker before the exclusive handoff to the dispatcher.
internal sealed class GpuView:SafeHandleZeroOrMinusOneIsInvalid
{
    const string Dll="eon_view.dll";
    [StructLayout(LayoutKind.Sequential)]
    struct Camera
    {
        public Vector4 X,Y,Z;
        public int Offset,Column,Row,Mask;
    }
    [DllImport(Dll,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int view_adapter(int index,StringBuilder name,out uint memory);
    [DllImport(Dll)] static extern int view_create(out IntPtr handle,int adapter);
    [DllImport(Dll)] static extern int view_vulkan(int adapter);
    [DllImport(Dll)] static extern int view_create_vulkan(out IntPtr handle,int adapter);
    [DllImport(Dll)] static extern void view_destroy(IntPtr handle);
    [DllImport(Dll)] static extern int view_mesh(GpuView view,int count,double[] xyz,double[] center,
        double size,int outer,int[] triangles,int section,int[] cut);
    [DllImport(Dll)] static extern int view_field(GpuView view,int count,double[] values,double low,double span);
    [DllImport(Dll)] static extern int view_volume(GpuView view,int count,byte[] gray,byte[] mask);
    [DllImport(Dll)] static extern int view_frame(GpuView view,int w,int h,in Camera camera,int cut,int wire,out IntPtr back);
    [DllImport(Dll)] static extern int view_copy(GpuView view,int w,int h,[Out] byte[] pixels);
    [DllImport(Dll)] static extern int view_finish(GpuView view);
    static readonly Lazy<ViewAdapter[]> Devices=new(Detect);
    static ViewAdapter[] Detect()
    {
        if(!System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory,Dll)))return [ViewAdapter.Cpu];
        var devices=new List<ViewAdapter>();
        try{
            var name=new StringBuilder(128);
            for(int i=0;i<16;i++){
                int hr=view_adapter(i,name,out var memory);
                if(hr==unchecked((int)0x887A0002))break;
                if(hr<0)continue;
                devices.Add(new(i,name.ToString(),memory));
                try{
                    if(view_vulkan(i)==0)devices.Add(new(i,name.ToString(),memory,true));
                }catch(EntryPointNotFoundException){} // Previous D3D11-only release.
            }
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){}
        return devices.OrderByDescending(x=>x.Memory).Append(ViewAdapter.Cpu).ToArray();
    }
    internal static ViewAdapter[] Adapters=>Devices.Value;
    static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
    GpuView():base(true){}
    protected override bool ReleaseHandle(){view_destroy(handle);return true;}
    double[]? field;
    int width,height;
    internal static GpuView Upload(ViewAdapter adapter,SuiteResult data)
    {
        var gpu=new GpuView();
        try{
            IntPtr ptr;
            Check(adapter.Vulkan?view_create_vulkan(out ptr,adapter.Id):view_create(out ptr,adapter.Id));
            gpu.SetHandle(ptr);
            if(data.Module=="image")
                Check(view_volume(gpu,data.Gray.Length,data.Gray,data.Mask));
            else{
                Check(view_mesh(gpu,data.Count,data.Points,data.Center,data.Size,
                    data.Faces.Length,data.Faces,data.Section.Length,data.Section));
                gpu.Field(data);
            }
            return gpu;
        }catch{gpu.Dispose();throw;}
    }
    void Field(SuiteResult data)
    {
        if(field==data.Data)return;
        Check(view_field(this,data.Count,data.Data,data.Min,data.Max>data.Min?data.Max-data.Min:1));
        field=data.Data;
    }

    // This entry point is also used by the offscreen correctness and timing checks.
    internal IntPtr Render(SuiteResult data,SceneFrame frame)
    {
        Camera camera=default;
        if(data.Module=="image"){
            int axis=frame.Axis;
            int xy=data.Shape[0]*data.Shape[1];
            camera.Offset=frame.Slice*(axis==0?1:axis==1?data.Shape[0]:xy);
            camera.Column=axis==0?data.Shape[0]:1;
            camera.Row=axis==2?data.Shape[0]:xy;
            camera.Mask=frame.Overlay?1:0;
        }else{
            Field(data);
            var (s,c)=Math.SinCos(frame.Yaw);
            var (v,u)=Math.SinCos(frame.Pitch);
            double scale=2*data.Size*data.Fit(frame.Width,frame.Height,c,s,u,v,frame.Zoom);
            double x=scale/frame.Width,y=-scale/frame.Height;
            // D3D uses upward NDC and a smaller depth for a nearer fragment.
            camera.X=new((float)(c*x),(float)(-s*x),0,0);
            camera.Y=new((float)(s*v*y),(float)(c*v*y),(float)(-u*y),0);
            camera.Z=new((float)(-.25*s*u),(float)(-.25*c*u),(float)(-.25*v),0);
        }
        Check(view_frame(this,frame.Width,frame.Height,in camera,frame.Cut?1:0,frame.Overlay?1:0,out var back));
        width=frame.Width;height=frame.Height;
        return back;
    }

    internal void Present(D3DImage image,SuiteResult result,SceneFrame frame)
    {
        image.Lock();
        try{
            bool resize=width!=frame.Width||height!=frame.Height;
            if(resize)image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,IntPtr.Zero);
            var back=Render(result,frame);
            image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,back,true);
            image.AddDirtyRect(new Int32Rect(0,0,width,height));
        }finally{image.Unlock();}
    }

    internal void Finish()=>Check(view_finish(this));
    internal BitmapSource Snapshot()
    {
        var pixels=new byte[checked(width*height*4)];
        Check(view_copy(this,width,height,pixels));
        var bmp=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,width*4);
        bmp.Freeze();return bmp;
    }
}
