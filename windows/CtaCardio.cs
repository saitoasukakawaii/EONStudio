using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

// Windows and macOS both translate edited millimetre sections into one SI project.
internal static class CtaCardio
{
    internal static Graph CtaGraph(string folder)
    {
        string file=Path.Combine(folder,"tree1d.json");
        if(new FileInfo(file).Length>4_000_000)throw new InvalidDataException("CTA 模型过大");
        byte[] snapshot=File.ReadAllBytes(file);
        string receipt=Path.Combine(folder,"cta-manifest.json");
        if(File.Exists(receipt)){
            if(new FileInfo(receipt).Length>4_000_000)throw new InvalidDataException("重建记录过大");
            var meta=JsonNode.Parse(File.ReadAllBytes(receipt));
            if(meta?["format"]?.ToString()!="eonstudio-cta-model"||meta["version"]?.GetValue<int>()!=1||
               !string.Equals(meta["files"]?["tree1d.json"]?.ToString(),
                 Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(snapshot)),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("1D 管段文件与重建记录不一致，请从原截面重新生成或选择完整模型目录。");
        }
        var tree=JsonNode.Parse(snapshot)!;
        if(tree["solver_units"]?.ToString()!="m"||tree["geometry_units"]?.ToString()!="mm")
            throw new InvalidDataException("请核对 CTA 坐标及半径单位");
        var net=new JsonArray();
        foreach(var s in tree["segments"]!.AsArray()){
            double l=TreeModel.Value(s!["L"]),p=TreeModel.Value(s["Rp"]),d=TreeModel.Value(s["Rd"]);
            if(!(l>0&&p>0&&d>0))throw new InvalidDataException("段长和半径须为正数");
            // Explicit, editable research assumptions. CTA supplies geometry only.
            net.Add(new JsonObject{
                ["label"]=s["label"]!.ToString(),["sn"]=s["sn"]!.GetValue<int>(),["tn"]=s["tn"]!.GetValue<int>(),
                ["L"]=l,["Rp"]=p,["Rd"]=d,["M"]=Math.Clamp((int)Math.Ceiling(l/.0015),3,4000),
                ["E"]=500000,["h0"]=.05*(p+d),["Pd"]=10000,["Pext"]=0,["R_proximal"]=0,
                ["R_distal"]=0,["gamma_profile"]=2,["wellBalancedArtery"]=true});
        }
        TreeModel.ValidateTopology(net);
        var ports=TreeModel.Ports(net);
        bool paired=tree["axial"]?.GetValue<bool>()==true&&
            (tree["ends"] is JsonArray ends?ends[0]?.ToString()=="port":ports.Count==4);
        if(ports.Count(x=>x.Inlet)!=(paired?2:1)||ports.Count!=tree["ports"]!.AsArray().Count)
            throw new InvalidDataException("端口与分割结果不一致");
        var states=new JsonArray();
        var closed=tree["ports"]!.AsArray().Where(p=>p!["closed"]?.GetValue<bool>()==true)
            .Select(p=>p!["node"]!.GetValue<int>()).ToHashSet();
        if(closed.Any(id=>!ports.Any(p=>p.Number==id&&!p.Inlet)))
            throw new InvalidDataException("盲端与 1D 末端不对应");
        foreach(var port in ports){
            var vessel=net.Single(s=>s!["label"]!.ToString()==port.Label)!;
            vessel[port.Inlet?"inlet":"outletType"]="external";
            var bc=port.Inlet?new BoundarySignal("Pa","linear",1,
                "time_s,value\n0,10000\n0.04,10025\n0.08,10000\n0.2,10000",null):
                closed.Contains(port.Number)?new BoundarySignal("m³/s","linear",1,"",0):
                new BoundarySignal("Pa","linear",1,"",10000);
            states.Add(new JsonArray(port.Key,bc.Encode()));
        }
        var config=new JsonObject{["network"]=net,["solver"]=new JsonObject{["couplingConservativeJunctions"]=true}};
        var trial=new JsonObject{["id"]="CTA_1",["duration"]=.2,["steps"]=200,["maxDt"]="",
            ["focus"]=ports.First(p=>p.Inlet).Key,["states"]=states};
        var parameters=new JsonObject{["config"]=config,["trial"]=trial};
        TreeModel.Validate(parameters,false);
        var g=new Graph{Settings=new JsonObject{["rho"]=1060,["mu"]=.004,["cfl"]=.4,["hr"]=60}};
        g.Nodes.Add(new Block("CTA_1",TreeModel.Kind,new(48,52),parameters));
        return g;
    }
}
