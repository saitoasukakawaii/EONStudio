using System.Text.Json.Nodes;
namespace EONStudio;

internal static class ParameterUnits
{
    internal static string Unit(string key,bool vessel) => key switch
    {
        "peak_mmhg" or "Pinit" when !vessel=>"mmHg","air_ml"=>"mL","P" or "Pext" when !vessel => "mmHg","Pext" => "Pa","K"=>"mmHg·s²/mL²","Qinit"=>"mL/s",
        "S"=>"mmHg·s/mL","Slope"=>"s/mL","beta"=>"1/mmHg", "Pd" or "Pinit" or "P_pa" or "initial_pressure_pa" => "Pa",
        "E" => "Pa", "R0" or "h0" => "m", "V0" or "Vinit" => "mL",
        "L" when vessel => "m", "Rp" or "Rd" when vessel => "m",
        "L" => "mmHg·s²/mL", "R" or "Rp" or "Rd" => "mmHg·s/mL",
        "C" => "mL/mmHg", "Ep" or "Ea" => "mmHg/mL", "hr" => "bpm",
        "Ptm0" or "Pzf" or "Pactive" or "Kpc"=>"mmHg","Amin" or "Amax"=>"cm²","length"=>"cm",
        "Kvo" or "Kvc"=>"cm²/(dyn·s)","CQ"=>"mL/(s·√mmHg)","a" or "b"=>"1/mmHg",
        "min_deg" or "max_deg" or "ref_deg"=>"°","Vpc0" or "Phi" or "Vextra"=>"mL",
        "start" or "rise" or "fall" or "tau1" or "tau2" or "tau" or "Tmax" or "transition"=>"s",
        "rho" => "kg/m³", "mu" => "Pa·s", _ when key.EndsWith("_s") => "s", _ => ""
    };
    internal static bool ValidScalar(string key,double number,Block? item)
    {
        if(item!=null && Project.Entry(item.Kind)?["fields"] is JsonObject definitions)
        {
            if(definitions[key] is not JsonObject field || !double.IsFinite(number))return false;
            if(field["type"]?.ToString()=="integer")return number==Math.Truncate(number) && number is >=2 and <=4000;
            return field["domain"]?.ToString() switch
            {
                "signed"=>true, "nonnegative"=>number>=0, "positive"=>number>0, _=>false
            };
        }
        return
        double.IsFinite(number) && (number>0 || key is "P" or "P_pa" or "Pd" or "V0" or "initial_pressure_pa") &&
        (key is not ("M" or "field_stride") || number==Math.Truncate(number) &&
            (key=="M" ? number is >=2 and <=4000 : number is >=1 and <=100000));
    }
}
