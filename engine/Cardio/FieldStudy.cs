using System.Text.Json.Nodes;

namespace EONStudio;

static partial class Program {
    static object FieldStudy(JsonObject request,CancellationToken token) {
        var profiles=RunArchive.LoadProfiles(request.Str("folder"),token);
        int index=request["vessel"]?.GetValue<int>()??0;
        if((uint)index>=(uint)profiles.Vessels.Length)throw new InvalidDataException("请先选择一段血管");
        var vessel=profiles.Vessels[index];
        var units=profiles.Units(vessel).ToArray();
        var unit=request["unit"]?.ToString()??units[0];
        if(!units.Contains(unit))unit=units[0];
        var times=profiles.Times;
        if(request.Str("action")=="profiles"){
            var layout=Topology.Layout(profiles.Vessels).ToDictionary(b=>b.Vessel);
            var segments=profiles.Vessels.Select((v,i)=>new {index=i,v.Name,v.Label,v.Count,v.Domain,v.Start,v.End,v.Length,
                layout[v].Column,layout[v].Lane,units=profiles.Units(v)});
            // Full cell data for the visible vessel. Page network frames to bound IPC memory.
            var count=profiles.Vessels.Sum(v=>v.Count);
            int capacity=Math.Max(1,4000000/count);
            int first=Math.Clamp(request["frame"]?.GetValue<int>()??0,0,times.Length-1)/capacity*capacity;
            var end=Math.Min(first+capacity,times.Length);
            var network=new byte[checked((end-first)*count*4)];
            int pos=0;
            foreach(var v in profiles.Vessels){
                token.ThrowIfCancellationRequested();
                bool present=profiles.Units(v).Contains(unit);
                for(int i=first;i<end;i++){
                    if(present){
                        foreach(var value in profiles.Row(v,unit,i)){
                            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(network.AsSpan(pos,4),(float)value);
                            pos+=4;
                        }
                    }else pos+=v.Count*4;
                }
            }
            double[][]? Values(){
                if(request["overview"]?.GetValue<bool>()==true)return null;
                return Enumerable.Range(0,times.Length).Select(t=>profiles.Row(vessel,unit,t).ToArray()).ToArray();
            }
             return new {segments,index,vessel.X,profiles.Periodic,profiles.Density,times,units,unit,
                values=Values(),range=profiles.Scale(unit),first,end,network};
        }
        if(!units.Contains("Pa")||!units.Contains("m³/s")||!units.Contains("m²"))
            throw new InvalidDataException("当前血管没有同步的 P、Q、A 沿程数据");
        int cell=request["cell"]!.GetValue<int>();
        double[] Probe(string u,int n)=>profiles.Probe(vessel,u,n,false).Y;
        var signal=new WaveSignal(times,Probe("Pa",cell),Probe("m³/s",cell),Probe("m²",cell),profiles.Density);
        int near=request["near"]?.GetValue<int>()??0,far=request["far"]?.GetValue<int>()??(vessel.Count-1);
        if((uint)near>=vessel.Count || (uint)far>=vessel.Count)
            throw new InvalidDataException("请在血管长度内选择测点");
        var nearPressure=Probe("Pa",near);
        var farPressure=Probe("Pa",far);
        Transit? travel=null;
        string? travelIssue=null;
        try { travel=profiles.TransitAt(vessel,near,far); }
        catch(InvalidDataException e) {travelIssue=e.Message;}
        var method=request.Str("method");
        try {
            double speed;
            double? r2=null;
            string source;
            switch(method){
                case "local":(speed,r2)=signal.Local();source="PA_fit";break;
                case "manual":speed=request.Num("speed");source="manual";break;
                case "pwv":
                    if(travel==null) throw new InvalidDataException(travelIssue);
                    speed=travel.Speed;source="foot_to_foot";break;
                default:throw new InvalidDataException("未知的波速估计方式");
            }
            var split=signal.Split(speed);
            if(request["export"] is JsonValue file)
                split.Export(file.GetValue<string>(),vessel,cell,profiles.Periodic,source,near,far,travel);
            return new {times,speed,r2,source,travel,travelIssue,nearPressure,farPressure,signal.Pressure,signal.Area,signal.Flow,split.U,split.Pf,split.Pb,
                        split.Uf,split.Ub,split.Net,split.Forward,split.Backward};
        }catch(InvalidDataException error) when(request["allowPartial"]?.GetValue<bool>()==true && request["export"]==null){
            // Foot detection and local separation have independent prerequisites.
            return new {times,travel,travelIssue,nearPressure,farPressure,signal.Pressure,signal.Area,signal.Flow,issue=error.Message};
        }
    }
}
