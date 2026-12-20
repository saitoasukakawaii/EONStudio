using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

// Keep the original samples in the document. Only the execution snapshot uses
// the clinical units and piecewise linear series accepted by Cardio0D.
internal sealed record BoundarySignal(string Unit,string Method,int Order,string Text,double? Value)
{
    public static bool IsSource(string kind)=>kind is "BC_pressure" or "BC_flow" or "BC_velocity";
    public static readonly Dictionary<string,string> Methods=new(){
        ["linear"]="分段线性",["quadratic"]="局部二次",["spline"]="自然三次样条",["fourier"]="傅里叶级数拟合"};
    public static string[] Units(string kind)=>kind=="BC_velocity"?["m/s","cm/s"]:kind=="BC_flow"?["mL/s","cm³/s","m³/s","L/min"]:["mmHg","Pa","dyn/cm²","kPa"];
    const double H=133.322387415;
    public static double Scale(string unit)=>unit switch {
        "cm/s"=>.01,"m/s" or "mmHg" or "mL/s" or "cm³/s"=>1,"dyn/cm²"=>.1/H,"Pa"=>1/H,"kPa"=>1000/H,
        "m³/s"=>1e6,"L/min"=>1000d/60,_=>throw new InvalidDataException("未知的边界单位")};
    public static double ToSI(string unit)=>unit switch {
        "mmHg"=>H,"Pa" or "m³/s" or "m/s"=>1,"kPa"=>1000,"dyn/cm²"=>.1,
        "cm³/s" or "mL/s"=>1e-6,"L/min"=>1e-3/60,"cm/s"=>.01,
        _=>throw new InvalidDataException("未知的边界单位")};
    public static double Number(string? s)=>double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out double v)&&double.IsFinite(v)
        ?v:throw new InvalidDataException("请输入有限数值，小数点使用英文句点");
    public static string Format(double v)=>double.IsFinite(v)?v.ToString("R",CultureInfo.InvariantCulture):
        throw new InvalidDataException("换算结果超出数值范围");
    public static BoundarySignal Default(string kind)=>new(Units(kind)[0],"linear",1,"",kind=="BC_pressure"?75:0);
    public string Summary=>Value is double v?$"{Format(v)} {Unit}":$"{Methods[Method]} · {Unit}";
    public JsonObject Encode()
    {
        JsonObject json=new(){["unit"]=Unit,["method"]=Method,["harmonics"]=Order,["text"]=Text,["repeat"]=Value==null};
        if(Value!=null)json["constant"]=Value.Value;
        return json;
    }
    public static BoundarySignal Read(string kind,JsonObject p)
    {
        var unit=p["unit"]?.GetValue<string>();
        var method=p["method"]?.GetValue<string>();
        int order=p["harmonics"]?.GetValue<int>()??0;
        var text=p["text"]?.GetValue<string>();
        if(p.Any(k=>k.Key is not ("unit" or "method" or "harmonics" or "text" or "constant" or "repeat"))||
            !Units(kind).Contains(unit)||method==null||!Methods.ContainsKey(method)||order is <1 or >32||
            text==null||text.Length>500000||p.ContainsKey("repeat")&&p["repeat"]?.GetValue<bool>()==null)
            throw new InvalidDataException("边界字段、单位或拟合方式无效");
        double? v=p["constant"]?.GetValue<double>();
        if(p.ContainsKey("constant") && (v==null||!double.IsFinite(v.Value*Scale(unit!))))
            throw new InvalidDataException("边界常数无效");
        return new(unit!,method,order,text,v);
    }

    public static (double[] x,double[] y) Parse(string text)
    {
        if(text.Length>500000)throw new InvalidDataException("波形文本最多 50 万字符");
        var lines=text.Trim().Split('\n');
        int skip=string.Equals(lines[0].Trim().Replace(" ","").Replace("\t",""),"time_s,value",StringComparison.OrdinalIgnoreCase)?1:0;
        int n=lines.Length-skip;
        if(n is <2 or >20001)throw new InvalidDataException("一个周期需要 2 到 20001 个采样点");
        var x=new double[n];var y=new double[n];
        for(int i=0;i<n;i++)
        {
            var row=lines[i+skip].Split(',');
            if(row.Length!=2)throw new InvalidDataException($"第 {i+skip+1} 行需要时间和数值，以英文逗号分隔");
            x[i]=Number(row[0]);y[i]=Number(row[1]);
            if(i==0?x[i]!=0:x[i]<=x[i-1])throw new InvalidDataException($"第 {i+skip+1} 行时间有误，须从 0 s 开始且严格递增");
        }
        return (x,y);
    }
    public static string ConvertCsv(string text,double factor,double? duration=null)
    {
        var (x,y)=Parse(text);
        return "time_s,value\n"+string.Join("\n",x.Select((v,i)=>
            Format(duration.HasValue?v/x[^1]*duration.Value:v)+","+Format(y[i]*factor)));
    }

    // Match workbench/boundary.js including knots between grid points.
    public double[][] Samples(double? period,int resolution=512,bool si=false)
    {
        double scale=si?ToSI(Unit):Scale(Unit);
        if(Value is double v)return [[0,v*scale],[period??1,v*scale]];
        var (x,y)=Parse(Text);
        if(si){for(int k=0;k<y.Length;k++)y[k]*=scale;scale=1;}
        double end=x[^1];
        if(end>60)throw new InvalidDataException("波形周期须在 60 s 以内");
        if(period is double t0&&Math.Abs(end-t0)>1e-8*t0)
            throw new InvalidDataException($"末点应为 {t0:G10} s，请匹配当前心率");
        if(Method=="quadratic"&&x.Length<3)throw new InvalidDataException("局部二次插值至少需要 3 个点");
        var d=Method=="spline"?Second(x,y):null;
        var fit=Method=="fourier"?Fit(x,y,Order):null;
        var times=new SortedSet<double>();
        if(fit==null)times.UnionWith(x);
        if(Method!="linear")
        {
            int count=Math.Max(128,Math.Max(resolution,fit==null?0:32*Order));
            for(int k=0;k<=count;k++)times.Add(end*((double)k/count));
        }
        if(times.Count>20001)throw new InvalidDataException("拟合后超过 20001 点，请减少采样点");
        int i=0;
        double At(double t)
        {
            if(fit!=null)return fit(t);
            while(i+2<x.Length&&x[i+1]<t)i++;
            if(t==x[i])return y[i];
            if(t==x[i+1])return y[i+1];
            double h=x[i+1]-x[i],b=(t-x[i])/h,a=1-b;
            if(d!=null)return a*y[i]+b*y[i+1]+((a*a*a-a)*d[i]+(b*b*b-b)*d[i+1])*h*h/6;
            int j=Math.Min(i,x.Length-3);
            double l=(y[j+1]-y[j])/(x[j+1]-x[j]),r=(y[j+2]-y[j+1])/(x[j+2]-x[j+1]);
            return y[j]+(t-x[j])*(l+(t-x[j+1])*(r-l)/(x[j+2]-x[j]));
        }
        var data=times.Select(t=>new[]{t,At(t)*scale}).ToArray();
        if(data.Any(p=>!double.IsFinite(p[1])))throw new InvalidDataException("拟合结果超出数值范围");
        if(period!=null&&Math.Abs(data[0][1]-data[^1][1])>1e-8*Math.Max(1,Math.Abs(data[0][1])))
            throw new InvalidDataException("周期首末值须相同，也可选用傅里叶拟合");
        return data;
    }

    static double[] Second(double[] x,double[] y)
    {
        int n=x.Length;
        var c=new double[n];var d=new double[n];
        for(int i=1;i<n-1;i++){
            double l=x[i]-x[i-1],r=x[i+1]-x[i],pivot=2*(l+r)-l*c[i-1];
            c[i]=r/pivot;
            d[i]=(6*((y[i+1]-y[i])/r-(y[i]-y[i-1])/l)-l*d[i-1])/pivot;
        }
        for(int i=n-2;i>0;i--)d[i]-=c[i]*d[i+1];
        return d;
    }

    // Least squares for irregular times via streaming Givens rotations.
    // The final point denotes the period, not another observation at t=0.
    static Func<double,double> Fit(double[] x,double[] y,int order)
    {
        int n=2*order+1;
        if(n>=x.Length||order is <1 or >32)throw new InvalidDataException("请设 1–32 个谐波，含末点至少需要 2 × 谐波数 + 2 个点");
        if(n*n*x.Length>12000000)throw new InvalidDataException("拟合量过大，请减少谐波或采样点");
        var r=new double[n,n+1];var row=new double[n+1];var beta=new double[n];
        void Basis(double t){
            row[0]=1;
            for(int j=1;j<=order;j++){
                double a=2*Math.PI*j*(t%x[^1])/x[^1];
                row[2*j-1]=Math.Cos(a);row[2*j]=Math.Sin(a);
            }
        }
        for(int k=0;k<x.Length-1;k++){
            Basis(x[k]);row[n]=y[k];
            for(int i=0;i<n;i++){
                if(row[i]==0)continue;
                double m=double.Hypot(r[i,i],row[i]),c=r[i,i]/m,s=row[i]/m;
                for(int j=i;j<=n;j++){
                    double a=r[i,j],b=row[j];
                    r[i,j]=c*a+s*b;row[j]=c*b-s*a;
                }
            }
        }
        for(int i=n-1;i>=0;i--){
            if(Math.Abs(r[i,i])<1e-10*Math.Sqrt(x.Length))throw new InvalidDataException("采样时间过于集中，请减少谐波");
            double v=r[i,n];
            for(int j=i+1;j<n;j++)v-=r[i,j]*beta[j];
            beta[i]=v/r[i,i];
        }
        return t=>{
            Basis(t);double sum=0;
            for(int i=0;i<n;i++)sum+=row[i]*beta[i];
            return sum;
        };
    }
}
