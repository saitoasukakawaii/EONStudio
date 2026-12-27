using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EONStudio;

// The result file contains display metadata only. All numerical sidecars have
// fixed names relative to it. Reopening never reads the original job request.
internal sealed class SuiteResult
{
    public int Version{get;set;}
    public string Module{get;set;}="";
    public int Count{get;set;}
    public string[] Fields{get;set;}=[];
    public string[][] Metrics{get;set;}=[];
    public bool Handoff{get;set;}
    public bool Dual{get;set;}
    public bool Cut{get;set;}
    public int[] Shape{get;set;}=[];
    public double[] Spacing{get;set;}=[];
    public ImageSpatial? Spatial{get;set;}
    public string? Output{get;set;}
    public double[] Times{get;set;}=[];
    internal SuiteResult Frame(int i,bool solid)
    {
        Check(Module=="sim"&&i>=0&&i<Times.Length);
        var domain=solid?"solid":"fluid";
        var frame=Read(Path.Combine(Folder,"frames",$"{i}-{domain}","result.eonview"));
        Check(frame.Module=="sim"&&frame.Times.Length==0);
        return frame;
    }
    internal string Folder{get;private set;}="";
    internal double[] Points{get;private set;}=[];
    internal int[] Faces{get;private set;}=[];
    internal int[] Section{get;private set;}=[];
    internal double[] X{get;private set;}=[];
    internal double[] Data{get;private set;}=[];
    internal double Min{get;private set;}
    internal double Max{get;private set;}
    internal int Selected{get;private set;}
    internal byte[] Gray{get;private set;}=[];
    internal byte[] Mask{get;private set;}=[];
    internal double[] Center{get;}=new double[3];
    readonly double[] half=new double[3];
    internal double Size{get;private set;}=1;
    double[][] profile=[];
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    internal string PathOf(string file)=>Path.Combine(Folder,file);

    static void Check(bool valid)
    {
        if(!valid)throw new InvalidDataException("结果文件或配套数据损坏，请使用同一次运行的完整目录");
    }
    T[] ArrayFile<T>(string name,int length) where T:unmanaged
    {
        using var file=File.OpenRead(PathOf(name));
        var size=System.Runtime.InteropServices.Marshal.SizeOf<T>();
        Check(length>=0&&file.Length==(long)length*size);
        var data=new T[length];
        file.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()));
        return data;
    }
    int[] Triangles(string name)
    {
        long size=new FileInfo(PathOf(name)).Length;
        Check(size is >0 and <=240000000&&size%12==0);
        var data=ArrayFile<int>(name,(int)(size/4));
        Check(data.All(i=>i>=0&&i<Count));
        return data;
    }
    internal static SuiteResult Read(string file)
    {
        Check(new FileInfo(file).Length is >0 and <1048576);
        var result=JsonSerializer.Deserialize<SuiteResult>(File.ReadAllBytes(file),
            new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("结果为空");
        Check(result.Version==1&&result.Module is "image" or "mesh" or "sim"&&result.Count is >0 and <=2000000&&
            result.Fields is {Length:>0 and <=256}&&result.Fields.All(x=>!string.IsNullOrWhiteSpace(x)&&x.Length<=256)&&
            result.Metrics is {Length:<=16}&&result.Metrics.All(m=>m is {Length:2}));
        Check(result.Times is {Length:<=10000}&&result.Times.All(t=>double.IsFinite(t)&&t>=0)
              &&result.Times.Zip(result.Times.Skip(1)).All(pair=>pair.First<pair.Second)
              &&(result.Times.Length==0||result.Module=="sim"));
        result.Folder=Path.GetDirectoryName(Path.GetFullPath(file))!;
        if(result.Module=="image"){
            Check(result.Fields.Length==2&&result.Shape is {Length:3}&&result.Shape[2]==result.Count&&
                result.Shape.All(x=>x is >0 and <=65536)&&result.Spacing is {Length:3}&&
                result.Spacing.All(s=>double.IsFinite(s)&&s>0));
            long n=(long)result.Shape[0]*result.Shape[1]*result.Shape[2];
            Check(n<=128000000);
            result.Gray=result.ArrayFile<byte>("gray.bin",(int)n);
            result.Mask=result.ArrayFile<byte>("mask.bin",(int)n);
            var rows=File.ReadLines(result.PathOf("profile.csv")).Skip(1).Take(result.Count+1)
                .Select(row=>row.Split(',').Select(x=>double.Parse(x,Inv)).ToArray()).ToArray();
            Check(rows.Length==result.Count&&rows.All(r=>r.Length==3&&r.All(double.IsFinite)));
            result.X=rows.Select(r=>r[0]).ToArray();
            result.profile=[rows.Select(r=>r[1]).ToArray(),rows.Select(r=>r[2]).ToArray()];
        }else{
            result.Points=result.ArrayFile<double>("xyz.bin",result.Count*3);
            Check(result.Points.All(double.IsFinite));
            result.Measure();
            result.Faces=result.Triangles("outer.bin");
            if(result.Cut)result.Section=result.Triangles("cut.bin");
        }
        result.Field(0);
        return result;
    }

    // Field changes only replace array references. A shallow snapshot keeps a pending
    // render consistent without copying the mesh or rereading the active field.
    internal SuiteResult Snapshot()=>(SuiteResult)MemberwiseClone();
    internal void Field(int index)
    {
        var next=Module=="image"?profile[index]:ArrayFile<double>($"field{index}.bin",Count);
        Check(next.All(double.IsFinite));
        Data=next;Selected=index;Min=Data.Min();Max=Data.Max();
    }

    internal FigureData Curve()
    {
        var palette=new ScottPlot.Palettes.Category10();
        var title=Fields[Selected];
        if(Module=="image")return new(title,"沿体素 Z 轴的距离 (mm)",title,
            [new(title,X,Data,palette.GetColor(0),2,0,ScottPlot.LinePattern.Solid)],[]);
        // A histogram preserves the full population even when a slice is displayed.
        var bins=new double[64];
        double span=Max>Min?Max-Min:1;
        var pos=Enumerable.Range(0,64).Select(i=>Min+span*(i+.5)/64).ToArray();
        if(Max==Min)pos[0]=Min;
        foreach(double v in Data)bins[Math.Clamp((int)((v-Min)/span*64),0,63)]++;
        return new("节点分布 · "+title,title,"节点数",
            [new(title,pos,bins,palette.GetColor(0),2,3,ScottPlot.LinePattern.Solid)],[]);
    }

    internal void Csv(string file,int field)
    {
        if(Module=="image"){File.Copy(PathOf("profile.csv"),file,true);return;}
        var data=ArrayFile<double>($"field{field}.bin",Count);
        using var writer=new StreamWriter(file);
        writer.WriteLine("x_m,y_m,z_m,value");
        for(int i=0;i<Count;i++)writer.WriteLine(string.Create(Inv,$"{Points[3*i]:R},{Points[3*i+1]:R},{Points[3*i+2]:R},{data[i]:R}"));
    }

    internal BitmapSource Slice(int axis,int index,bool overlay,bool labelsOnly=false)
    {
        int col=axis==0?1:0,row=axis==2?1:2;
        int w=Shape[col],h=Shape[row];
        int[] step=[1,Shape[0],Shape[0]*Shape[1]];
        int[] pixels=new int[w*h];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int p=step[axis]*index+x*step[col]+y*step[row],v=Gray[p];
            int color=Mask[p] switch {
                1=>((v/3)<<16)|((110+v/2)<<8)|(100+v/2),
                2=>((125+v/2)<<16)|((55+v/2)<<8)|(v/3),
                _=>v*65793
            };
            pixels[y*w+x]=labelsOnly?(Mask[p]==0?0:color|unchecked((int)0xff000000)):overlay?color:v*65793;
        }
        var bitmap=BitmapSource.Create(w,h,96,96,labelsOnly?PixelFormats.Bgra32:PixelFormats.Bgr32,null,pixels,w*4);
        bitmap.Freeze();
        return bitmap;
    }

    static readonly int[] colors=[0x234783,0x177BE4,0x25C5BE,0xF3D769,0xE05244];
    internal static int ColorMap(double value)
    {
        var pos=Math.Clamp(value,0,1)*4;
        int n=Math.Min((int)pos,3);
        int Channel(int shift)=>(int)(((colors[n]>>shift)&255)*(1-pos+n)+((colors[n+1]>>shift)&255)*(pos-n));
        return (Channel(16)<<16)|(Channel(8)<<8)|Channel(0);
    }

    void Measure()
    {
        for(int k=0;k<3;k++){
            double lo=Points[k],hi=lo;
            for(int i=k+3;i<Points.Length;i+=3){
                lo=Math.Min(lo,Points[i]);hi=Math.Max(hi,Points[i]);
            }
            Center[k]=lo*.5+hi*.5;
            half[k]=hi*.5-lo*.5;
        }
        Size=Math.Max(1e-30,half.Max());
    }

    // Fit the rotated bounding box in constant time. Both backends rotate around
    // the same fixed centre, including when only the half-domain is visible.
    internal double Fit(int w,int h,double c,double s,double u,double v,double zoom)
    {
        double x=Math.Abs(c)*half[0]+Math.Abs(s)*half[1];
        double y=Math.Abs(v)*(Math.Abs(s)*half[0]+Math.Abs(c)*half[1])+Math.Abs(u)*half[2];
        return .425*zoom/Math.Max(1e-30,Math.Max(x/w,y/h));
    }

    // Orthographic projection with per-pixel visibility. Interpolate the scalar
    // before applying the colour scale so the same value always has the same hue.
    internal BitmapSource Render(int w,int h,double yaw,double pitch,double zoom,bool cut,bool wire,
        CancellationToken token)
    {
        var x=new double[Count];var y=new double[Count];var z=new double[Count];
        var values=Data;var min=Min;double span=Max>min?Max-min:1;
        double c=Math.Cos(yaw),s=Math.Sin(yaw),u=Math.Cos(pitch),v=Math.Sin(pitch);
        double factor=Fit(w,h,c,s,u,v,zoom);
        for(int i=0;i<Count;i++){
            if((i&16383)==0)token.ThrowIfCancellationRequested();
            var a=Points[i*3]-Center[0];var b=Points[i*3+1]-Center[1];var d=Points[i*3+2]-Center[2];
            x[i]=(a*c-b*s)*factor+w*.5;
            y[i]=((a*s+b*c)*v-d*u)*factor+h*.5;
            z[i]=(a*s+b*c)*u+d*v;
        }
        var depth=new double[w*h];Array.Fill(depth,double.NegativeInfinity);
        var pixels=new int[w*h];Array.Fill(pixels,0xF7F9FD);
        var faces=cut&&Cut?Section:Faces;
        for(int i=0;i<faces.Length;i+=3){
            if(i%768==0)token.ThrowIfCancellationRequested();
            int a=faces[i],b=faces[i+1],d=faces[i+2];
            double ax=x[a],ay=y[a],bx=x[b],by=y[b],dx1=x[d],dy1=y[d];
            double det=(by-dy1)*(ax-dx1)+(dx1-bx)*(ay-dy1);
            if(Math.Abs(det)<1e-9)continue;
            double inv=1/det;
            int left=Math.Max(0,(int)Math.Min(ax,Math.Min(bx,dx1))),right=Math.Min(w-1,(int)Math.Max(ax,Math.Max(bx,dx1)));
            int top=Math.Max(0,(int)Math.Min(ay,Math.Min(by,dy1))),bottom=Math.Min(h-1,(int)Math.Max(ay,Math.Max(by,dy1)));
            for(int j=top;j<=bottom;j++)for(int k=left;k<=right;k++){
                double a1=((by-dy1)*(k+.5-dx1)+(dx1-bx)*(j+.5-dy1))*inv;
                double b1=((dy1-ay)*(k+.5-dx1)+(ax-dx1)*(j+.5-dy1))*inv;
                double d1=1-a1-b1;
                if(a1<0||b1<0||d1<0)continue;
                double z1=a1*z[a]+b1*z[b]+d1*z[d];int p=j*w+k;
                if(z1<=depth[p])continue;
                depth[p]=z1;
                var scalar=(a1*values[a]+b1*values[b]+d1*values[d]-min)/span;
                pixels[p]=wire&&Math.Min(a1,Math.Min(b1,d1))<.04?0x234361:ColorMap(scalar);
            }
        }
        var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,4*w);
        bitmap.Freeze();return bitmap;
    }
}
