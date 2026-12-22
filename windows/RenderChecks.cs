using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace EONStudio;

// Run against saved .eonview data. Wait for a GPU event after each draw so that
// these numbers measure finished frames, not just queued API calls.
internal static class RenderChecks
{
    static double Milliseconds(Action<int> draw)
    {
        for(int i=0;i<3;i++)draw(i);
        var times=new double[21];
        for(int i=0;i<times.Length;i++){
            long start=Stopwatch.GetTimestamp();
            draw(i);
            times[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(times);
        return times[times.Length/2];
    }
    static byte[] Pixels(BitmapSource source)
    {
        int stride=source.PixelWidth*4;
        var data=new byte[source.PixelHeight*stride];
        source.CopyPixels(data,stride,0);
        return data;
    }
    static double Compare(BitmapSource reference,BitmapSource actual,bool image)
    {
        if(reference.PixelWidth!=actual.PixelWidth||reference.PixelHeight!=actual.PixelHeight)
            throw new InvalidDataException("Mismatched viewport");
        var a=Pixels(reference);var b=Pixels(actual);
        int different=0;
        for(int i=0;i<a.Length;i+=4){
            for(int j=i;j<i+3;j++)if(Math.Abs(a[j]-b[j])>(image?0:2)){different++;break;}
        }
        double ratio=4d*different/a.Length;
        // Exterior edges are multisampled in hardware. Scalar interpolation away
        // from the silhouette must agree within 2/255; slices agree exactly.
        if(ratio>(image?0:.015))throw new InvalidDataException($"CPU/GPU mismatch at {ratio:P4} of pixels");
        return ratio;
    }
    internal static void Run(string file,string output)
    {
        var data=SuiteResult.Read(file);
        bool image=data.Module=="image";
        SceneFrame Frame(int i,bool wire=false){
            if(image)return new(data.Shape[0],data.Shape[1],0,0,1,false,true,2,i%data.Shape[2]);
            return new(1280,720,-.34+i*.02,.38+.1*Math.Sin(i*.25),1,false,wire,0,0);
        }
        double cpu=Milliseconds(i=>Frame(i).Software(data,default));
        var devices=new List<object>();
        if(Environment.GetEnvironmentVariable("EON_TEST_REQUIRE_VULKAN")=="1"&&!GpuView.Adapters.Any(x=>x.Vulkan))
            throw new InvalidOperationException("Vulkan adapter unavailable");
        foreach(var adapter in GpuView.Adapters.Where(x=>x.Id>=0)){
            using var gpu=GpuView.Upload(adapter,data);
            double worst=0;
            void Verify(SceneFrame frame){
                gpu.Render(data,frame);
                var reference=frame.Software(data,default);
                worst=Math.Max(worst,Compare(reference,gpu.Snapshot(),image));
            }
            Verify(Frame(0));
            Verify(Frame(13));
            if(image){
                for(int axis=0;axis<=2;axis++)
                    foreach(bool mask in new[]{true,false})
                        Verify(new(data.Shape[axis==0?1:0],data.Shape[axis==2?1:2],0,0,1,false,
                            mask,axis,data.Shape[axis]/2));
            }else{
                if(data.Fields.Length>1)data.Field(1);
                Verify(Frame(10) with {Cut=data.Cut,Zoom=1.45});
                data.Field(0);
                Verify(Frame(0) with {Width=913,Height=573});
            }
            double Time(bool wire)=>Milliseconds(i=>{gpu.Render(data,Frame(i,wire));gpu.Finish();});
            double elapsed=Time(false);
            double? edges=image?null:Time(true);
            devices.Add(new{adapter.Name,adapter.Backend,medianMs=elapsed,wireMedianMs=edges,maxMismatch=worst});
        }
        if(devices.Count==0)throw new InvalidOperationException("No hardware adapter detected");
        var frame=Frame(0);
        using var report=new FileStream(output,FileMode.CreateNew,FileAccess.Write);
        JsonSerializer.Serialize(report,new{data.Module,data.Count,triangles=data.Faces.Length/3,
            frame.Width,frame.Height,cpuMedianMs=cpu,devices},new JsonSerializerOptions{WriteIndented=true});
    }
}
