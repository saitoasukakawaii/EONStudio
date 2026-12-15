using System.Globalization;
using System.IO;
using System.Text;

namespace EONStudio;

internal sealed record Transit(double Near,double Far,double Distance)
{
    public double Delay => Far-Near;
    public double Speed => Distance/Delay;
}

internal sealed record WaveSignal(double[] Time,double[] Pressure,double[] Flow,double[] Area,double Density)
{
    // Guard against dividing by roundoff in nearly stationary simulation output.
    const double MinPulsePa=1;
    public void Validate()
    {
        if (Time.Length<2 || Time.Length!=Pressure.Length || Time.Length!=Flow.Length ||
            Time.Length!=Area.Length || !double.IsFinite(Density) || Density<=0)
            throw new InvalidDataException("需要同步的压力、流量、面积与正密度");
        for (int i=0;i<Time.Length;i++)
            if (!double.IsFinite(Time[i]) || (i>0 && Time[i]<=Time[i-1]) ||
                !double.IsFinite(Pressure[i]) || !double.IsFinite(Flow[i]) ||
                !double.IsFinite(Area[i]) || Area[i]<=0 || !double.IsFinite(Flow[i]/Area[i]))
                throw new InvalidDataException("时间轴或单元数据无效");
    }

    // Linearized Bramwell–Hill estimate. A single fitted constant is used for
    // the whole window. It is not a local constitutive derivative at each frame.
    public (double Speed,double R2) Local()
    {
        Validate();
        if (Time.Length<4 || Pressure.Max()-Pressure.Min()<MinPulsePa)
            throw new InvalidDataException("压力变化不足 1 Pa 或少于 4 帧，无法拟合局部波速");
        double p=Pressure.Average(),a=Area.Average(),aa=0,pp=0,ap=0;
        for (int i=0;i<Time.Length;i++)
        {
            double da=Area[i]-a,dp=Pressure[i]-p;
            aa+=da*da;
            ap+=da*dp;
            pp+=dp*dp;
        }
        double r2=ap*ap/(aa*pp);
        double c=Math.Sqrt(a/Density*(ap/aa));
        if (!double.IsFinite(c) || c<=0 || !double.IsFinite(r2) || r2<.95)
            throw new InvalidDataException("压力与面积的正线性关系不足，请核对数据或指定波速");
        return (c,Math.Min(1,r2));
    }

    // Steepest rising secant intersected with the preceding minimum baseline.
    static double Foot(double[] time,double[] p)
    {
        if (time.Length<5 || p.Length!=time.Length)
            throw new InvalidDataException("足点检测至少需要 5 个同步采样点");
        double slope=0;
        int peak=0;
        for (int i=1;i<p.Length;i++)
        {
            if (!double.IsFinite(p[i-1]) || !double.IsFinite(p[i]) || !double.IsFinite(time[i]-time[i-1]) ||
                time[i]<=time[i-1]) throw new InvalidDataException("足点输入无效");
            double s=(p[i]-p[i-1])/(time[i]-time[i-1]);
            if (s>slope) { peak=i; slope=s; }
        }
        if (peak<2 || peak==p.Length-1 || !double.IsFinite(slope))
            throw new InvalidDataException("未捕捉到完整上升沿，请调整测点或增加采样时长");
        int low=0;
        for (int i=1;i<peak;i++) if (p[i]<p[low]) low=i;
        if (p[peak]-p[low]<MinPulsePa) throw new InvalidDataException("足点前压力升幅不足 1 Pa");
        double t=time[peak]-(p[peak]-p[low])/slope;
        if (!double.IsFinite(t) || t<time[low]-1e-14 || t>time[peak])
            throw new InvalidDataException("足点超出有效时间窗");
        return Math.Max(time[low],t);
    }

    public static Transit Travel(double[] t,double[] near,double[] far,double distance)
    {
        if (!double.IsFinite(distance) || distance<=0) throw new InvalidDataException("远端单元须在近端下游");
        var result=new Transit(Foot(t,near),Foot(t,far),distance);
        double step=0;
        for (int i=1;i<t.Length;i++) step=Math.Max(step,t[i]-t[i-1]);
        if (result.Delay<=0 || result.Delay<step*(1-1e-12) || !double.IsFinite(result.Speed))
            throw new InvalidDataException("足点时延非正或小于一个采样间隔，请增大测点间距或提高采样率");
        return result;
    }

    // Incremental pressure/velocity separation and dI in W/m², after
    // Alastruey, Hunt & Weinberg (2014), equations 7, 9 and 10.
    public WaveSeries Split(double speed)
    {
        Validate();
        double z=Density*speed;
        if (!double.IsFinite(z) || z<=0) throw new InvalidDataException("请输入有限正波速");
        var result=new WaveSeries(this,speed);
        for (int i=0;i<Time.Length;i++)
        {
            result.U[i]=Flow[i]/Area[i];
            if (i==0) continue;
            double dp=Pressure[i]-Pressure[i-1],du=result.U[i]-result.U[i-1];
            double pf=.5*(dp+z*du),pb=.5*(dp-z*du);
            result.Pf[i]=result.Pf[i-1]+pf;
            result.Pb[i]=result.Pb[i-1]+pb;
            result.Uf[i]=result.Uf[i-1]+pf/z;
            result.Ub[i]=result.Ub[i-1]-pb/z;
            result.Net[i-1]=dp*du;
            result.Forward[i-1]=pf*pf/z;
            result.Backward[i-1]=-pb*pb/z;
        }
        foreach (var values in result.Components)
            if (values.Any(v=>!double.IsFinite(v))) throw new InvalidDataException("波分析超出数值范围");
        return result;
    }
}

internal sealed class WaveSeries(WaveSignal signal,double speed)
{
    public readonly WaveSignal Signal=signal;
    public readonly double Speed=speed;
    public readonly double[] U=new double[signal.Time.Length],Pf=new double[signal.Time.Length],Pb=new double[signal.Time.Length],
        Uf=new double[signal.Time.Length],Ub=new double[signal.Time.Length],Net=new double[signal.Time.Length-1],
        Forward=new double[signal.Time.Length-1],Backward=new double[signal.Time.Length-1];
    public double[][] Components => [U,Pf,Pb,Uf,Ub,Net,Forward,Backward];

    public void Export(string path,Vessel v,int cell,bool periodic,string method,int near,int far,Transit? transit)
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        static string F(double x) => x.ToString("R",CultureInfo.InvariantCulture);
        try
        {
            using (var writer=new StreamWriter(temp,false,new UTF8Encoding(true)))
            {
                string axis=periodic ? "phase_s" : "time_s";
                writer.WriteLine(axis+",domain,vessel,cell,x_m,rho_kg_m3,c_source,c_m_s,pressure_pa,flow_m3_s,area_m2,u_m_s,dp_f_pa,dp_b_pa,du_f_m_s,du_b_m_s,dt_s,dI_W_m2,dI_f_W_m2,dI_b_W_m2,near_cell,far_cell,dx_m,foot_near_s,foot_far_s,pwv_m_s");
                string identity=$",{v.Domain},{v.Name},{cell},{F(v.X[cell])},{F(Signal.Density)},{method},{F(Speed)},";
                string endpoints=transit==null ? ",,,,,," :
                    $",{near},{far},{F(transit.Distance)},{F(transit.Near)},{F(transit.Far)},{F(transit.Speed)}";
                for (int i=0;i<Signal.Time.Length;i++)
                {
                    string interval=i==0 ? ",,,," :
                        $",{F(Signal.Time[i]-Signal.Time[i-1])},{F(Net[i-1])},{F(Forward[i-1])},{F(Backward[i-1])}";
                    writer.WriteLine(F(Signal.Time[i])+identity+
                        $"{F(Signal.Pressure[i])},{F(Signal.Flow[i])},{F(Signal.Area[i])},{F(U[i])},"+
                        $"{F(Pf[i])},{F(Pb[i])},{F(Uf[i])},{F(Ub[i])}"+interval+endpoints);
                }
            }
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed partial class Profiles
{
    public WaveSignal Signal(Vessel v,int cell)
    {
        if (!Units(v).Contains("Pa")) throw new InvalidDataException("当前血管缺少同步压力数据");
        return new(Times,Probe(v,"Pa",cell,false).Y,Probe(v,"m³/s",cell,false).Y,Probe(v,"m²",cell,false).Y,Density);
    }

    public Transit TransitAt(Vessel v,int near,int far)
    {
        if (near<0 || far<=near || far>=v.Count) throw new InvalidDataException("请按上游至下游顺序选择两个单元");
        return WaveSignal.Travel(Times,Probe(v,"Pa",near,false).Y,Probe(v,"Pa",far,false).Y,v.X[far]-v.X[near]);
    }
}
