using System.Text.Json.Nodes;
#if !STUDIO_PORTABLE
using System.Windows;
#endif

namespace EONStudio;

// Synthetic bifurcation for exercising two different slow clocks in one run.
// The default settings for a new terminal remain off. This example explicitly
// opts in and uses shorter time constants to make several changes visible.
internal static class RegulationExample
{
    internal static Graph Create(){
        var graph=new Graph{Settings=new(){["hr"]=75d,["rho"]=1055d,["mu"]=.0049,["cfl"]=.6}};
        const string id="Regulation_1";
        JsonObject Vessel(string label,int start,int end,double radius){
            var v=TreeModel.Loads["singleTree"]!["example"]!["network"]![0]!.DeepClone().AsObject();
            v["sn"]=start;v["tn"]=end;v["label"]=label;v["M"]=6;v["R0"]=radius;v["h0"]=radius*.1;
            if(start!=1)v.Remove("inlet");
            if(end==2)v.Remove("outletType");
            return v;
        }
        var arteries=new JsonArray(Vessel("Inflow",1,2,.0028),Vessel("DistalWK",2,3,.002),Vessel("DistalTree",2,4,.002));
        var drive=new BoundarySignal("mL/s","linear",1,
            "0,1.7\n0.08,2.7\n0.16,4.0\n0.24,3.1\n0.32,2.2\n0.4,2.5\n0.56,2.0\n0.72,1.8\n0.8,1.7",null).Encode();
        JsonObject Outlet(string kind,OutletRegulation options){
            var data=TreeModel.Loads[kind]!["defaults"]!.DeepClone().AsObject();
            if(kind=="RCR"){data["Pout"]=8600d;data["Rd"]=1.2e9;data["C"]=2e-10;}
            data["regulation"]=options.Encode();
            var state=new BoundarySignal("Pa","linear",1,"",10000d).Encode();
            state["load"]=new JsonObject{["kind"]=kind,["params"]=data};
            return state;
        }
        var states=new JsonArray(new JsonArray("Inflow.in",drive),
            new JsonArray("DistalWK.out",Outlet("RCR",new(true,24,0,.2,.75e-6))),
            new JsonArray("DistalTree.out",Outlet("singleTree",new(true,40,4,.18,1.65e-6,false))));
        var data=new JsonObject{
            ["config"]=new JsonObject{["network"]=arteries,["solver"]=new JsonObject{["couplingConservativeJunctions"]=true}},
            ["trial"]=new JsonObject{["id"]=id,["duration"]=8d,["steps"]=800,["maxDt"]="0.0008",["states"]=states}};
        graph.Nodes.Add(new Block(id,TreeModel.Kind,new Point(42,35),data));
        return graph;
    }
}
