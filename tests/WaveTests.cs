using EONStudio;

internal static class WaveTests
{
    static void Reject(Action test)
    {
        try { test(); throw new Exception("Invalid wave input accepted"); }
        catch (InvalidDataException) { }
    }

    static void Close(double actual,double expected)
    {
        if (!double.IsFinite(actual) || Math.Abs(actual-expected)>1e-10)
            throw new Exception($"Wave test mismatch {actual} vs {expected}");
    }

    public static void Known()
    {
        double[] t=[0,.001,.002,.003,.004,.005,.006,.007,.008];
        double[] p=[0,0,1,5,7,7,6,5,4];
        double[] delayed=[0,0,0,0,1,5,7,7,6];
        var transit=WaveSignal.Travel(t,p,delayed,.01);
        Close(transit.Near,.00175);
        Close(transit.Far,.00375);
        Close(transit.Speed,5);
        Reject(()=>WaveSignal.Travel(t,p,p,.01));
        Reject(()=>WaveSignal.Travel(t,delayed,p,.01));
        Reject(()=>WaveSignal.Travel(t,p,new double[t.Length],.01));
        Reject(()=>WaveSignal.Travel(t,p,delayed,0));
        Reject(()=>WaveSignal.Travel(t,p,[0,0,.5,4.5,7,7,6,5,4],.01));

        // Superpose traveling waves with known speed and nonzero baseline.
        foreach (var (f,b) in new[]{(1,0),(0,1),(1,1)})
        {
            double[] pressure=p.Select((v,i)=>10000+f*v+b*delayed[i]).ToArray();
            double[] area=p.Select((_,i)=>1e-4*(1+.01*i)).ToArray();
            double[] flow=p.Select((v,i)=>area[i]*(.2+(f*v-b*delayed[i])/5000)).ToArray();
            var sig=new WaveSignal(t,pressure,flow,area,1000);
            var split=sig.Split(5);
            for (int i=0;i<t.Length;i++)
            {
                Close(split.Pf[i],f*p[i]);
                Close(split.Pb[i],b*delayed[i]);
                Close(split.Uf[i],f*p[i]/5000);
                Close(split.Ub[i],-b*delayed[i]/5000);
                if (i==0) continue;
                Close(split.Forward[i-1],f*Math.Pow(p[i]-p[i-1],2)/5000);
                Close(split.Backward[i-1],-b*Math.Pow(delayed[i]-delayed[i-1],2)/5000);
                Close(split.Net[i-1],split.Forward[i-1]+split.Backward[i-1]);
            }
            Reject(()=>sig.Split(0));
            Reject(()=>sig.Split(double.NaN));
            Reject(()=>(sig with { Area=new double[t.Length] }).Split(5));
            Reject(()=>(sig with { Time=new double[t.Length] }).Split(5));
            Reject(()=>(sig with { Density=-1 }).Split(5));
        }
        var elastic=new WaveSignal([0,.1,.2,.3],[9750,10000,10000,10250],[0,0,0,0],[.99,1,1,1.01],1000);
        Close(elastic.Local().Speed,5);
        Close(elastic.Local().R2,1);
        Reject(()=>(elastic with { Area=[1,1,1,1] }).Local());
        Reject(()=>(elastic with { Area=[1.01,1,1,.99] }).Local());
        Reject(()=>(elastic with { Pressure=[1,1,1,1] }).Local());
        Console.WriteLine("Known 5 m/s transit, elastic fit, individual and mixed waves and refusal paths passed");
    }

    public static void Native(string dir,Profiles profiles,Vessel v)
    {
        var signal=profiles.Signal(v,7);
        if (profiles.Periodic)
        {
            Reject(()=>signal.Local());
            Reject(()=>profiles.TransitAt(v,3,7));
            signal.Split(6).Export(Path.Combine(dir,"waves.csv"),v,7,true,"manual",3,7,null);
        }
        else
        {
            var trip=profiles.TransitAt(v,3,7);
            var local=signal.Local();
            signal.Split(local.Speed).Export(Path.Combine(dir,"waves.csv"),v,7,false,"PA_fit",3,7,trip);
        }
    }
}
