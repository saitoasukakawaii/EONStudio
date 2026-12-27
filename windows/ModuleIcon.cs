namespace EONStudio;

public sealed record ModuleIcon(string Title,string Ink,string Tint,string Shape)
{
    static ModuleIcon Blue(string title,string path)=>new(title,"#1979D9","#E8F3FF",path);
    static ModuleIcon Rose(string title,string path)=>new(title,"#E34364","#FEEBEF",path);
    static ModuleIcon Violet(string title,string path)=>new(title,"#8054DC","#F2EDFF",path);
    static ModuleIcon Teal(string title,string path)=>new(title,"#00978B","#DEF7F4",path);

    public static ModuleIcon For(string kind)=>kind switch {
        "Z_Cuff"=>Violet("袖带时程","M3 18H6L10 5H15L21 18"),
        "Z_CuffSegment"=>Teal("袖带受压段","M2 9H22 M2 15H22 M7 4H17V20H7Z"),
        "Z_MynardHeart"=>Rose("四腔心相互作用","M3 6H21V18H3Z M12 6V18 M3 12H21"),
        "Z_Net"=>For("Junction"),
        "Z_Bed"=>For("R") with{Title="末梢血管床"},
        "Z_Diaphragm"=>For("Z_MynardHeart") with{Title="房室间隔"},
        "Z_MynardValve"=>For("Valve") with{Title="Mynard 动态瓣膜"},
        "Z_Leaflet"=>For("Valve") with{Title="动态瓣叶"},
        "Z_Orifice"=>For("Valve") with{Title="单向孔口"},
        "Z_RC"=>For("RCR") with{Title="RC 负载"},
        "Z_RCL"=>For("RCR") with{Title="RCL 负载"},
        _ when kind.StartsWith("Z_Chamber_")=>For("Chamber") with{Title="心腔 · "+kind[10..]},
        _ when ZeroModels.Extended(kind)=>For(kind[2..]),
        "Chamber"=>Rose("心腔","M12 21 L3 12 C-3 4 7 -1 12 6 C17 -1 27 4 21 12 Z M12 6 Q8 11 12 20"),
        "Valve"=>Rose("单向瓣膜","M2 12 H6 M6 5 L18 12 L6 19 Z M18 5 V19 M18 12 H22"),
        "C"=>Blue("顺应性","M2 12 H9 M9 5 V19 M15 5 V19 M15 12 H22"),
        "R"=>Blue("阻力","M1 12H4 L6 7 10 17 14 7 18 17 20 12H23"),
        "RL"=>Blue("阻力惯性","M1 12H3 L5 7 9 17 11 12 H12 C12 5 17 5 17 12 C17 5 22 5 22 12H23"),
        "RCR"=>Blue("三元负载","M1 8H3 L5 4 8 12 10 8H14 L16 4 19 12 21 8H23 M12 8 V15 M8 15H16 M8 19H16 M12 19V22"),
        "Junction"=>Violet("连接节点","M2 12H9 M15 12H22 M12 3V9 M12 15V21 M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12"),
        "Ground"=>Violet("接地","M12 2 V13 M3 13 H21 M6 17 H18 M9 21 H15"),
        "BC_flow"=>Violet("流量边界","M2 12H5 M19 12H22 M5 12 A7 7 0 1 0 19 12 A7 7 0 1 0 5 12 M8 12H16 L13 9 M16 12L13 15"),
        "Pressure" or "BC_pressure"=>Violet("压力边界","M2 12H5 M19 12H22 M5 12 A7 7 0 1 0 19 12 A7 7 0 1 0 5 12 M9 12H15"),
        "BC_pairedTree"=>Violet("配对结构树","M1 12 H5 L10 5 H14 L19 12 H23 M5 12 L10 19 H14 L19 12 M10 5 V19 M14 5 V19"),
        "BC_pairedMultiWK"=>Violet("动静脉 WK","M1 12 H5 V6 H19 V18 H5 V12 M19 12 H23 M10 6 V10 M7 10 H13 M7 14 H13 M10 14 V18"),
        "BC_velocity"=>Teal("速度边界","M2 7 H17 M2 12 H22 L16 6 M22 12 L16 18 M2 17 H11"),
        TerminalBoundary.Kind=>Teal("1D 出口负载","M1 12 H4 L6 8 L9 16 L12 8 L15 16 L17 12 H22 M17 12 V5 H22 M17 12 V19 H22"),
        "Network1D"=>Teal("血管树","M2 12 H9 L16 5 H22 M9 12 L16 19 H22 M9 12 H22"),
        _ when TreeModel.Trees[kind]!=null=>Teal(TreeModel.Trees[kind]!["title"]!.ToString(),"M2 12 H8 L14 5 H22 M8 12 L14 19 H22 M8 12 H22"),
        "Vessel1D"=>Teal("等径动脉","M2 6H22 M2 18H22 M4 12H19 L16 9 M19 12 L16 15"),
        "TaperedVessel1D"=>Teal("渐缩动脉","M2 4 L22 8 M2 20 L22 16 M4 12H18 L15 9 M18 12 L15 15"),
        "Vein1D"=>Teal("静脉","M2 5 H22 M2 19H22 M7 5L15 10 M7 19L15 14"),
        _=>Blue(kind,"M3 3H21V21H3Z")
    };
}
