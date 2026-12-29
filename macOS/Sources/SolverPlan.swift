import Foundation

/// The native engine infers a route from the connected components. Never offer
/// controls for a run mode that the current topology cannot execute.
struct SolverPlan {
    let route:String
    let portCount:Int
    let pureWave:Bool
    let options,trial,zero:SJ

    static func make(_ route:String,_ nodes:[SJ],_ options:SJ,_ trial:SJ,_ zero:SJ)->Self{
        let trees=nodes.filter{$0["type"].text=="Network1D"}
        let ports=trees.map{$0["params"]["trial"]["states"].items.count}.max() ?? 0
        let plainKinds=["Network1D","BC_pressure","BC_flow","BC_velocity","Ground","Pressure"]
        let pure=route=="tree" && trees.count==1 && nodes.allSatisfy{plainKinds.contains($0["type"].text)}
            && trial["states"].items.allSatisfy{$0[1]["load"].isNull}
        return Self(route:route,portCount:ports,pureWave:pure,options:options,trial:trial,zero:zero)
    }
    static func tabs(_ route:String)->[Int] {
        switch route{
        case "zero":return [1]
        case "tree":return [2]
        default:return [0,2,3,4,5]
        }
    }
    var clock:CirculationClock {CirculationClock(settings:options,route:route,trial:trial)}
    var stepsLimit:Int {min(10_000,100_000/max(1,portCount))}
    var dt:Double {
        if route=="zero" {return clock.period/zero["steps_per_cycle"].value}
        if route=="tree" {return clock.duration/(trial.isNull ? 200:trial["steps"].value)}
        return options["macro_dt_s"].double ?? 0.0004
    }
    var timeline:String{
        let rate=studioFormat(clock.period,5)
        if route=="zero" {
            return "每拍 \(rate) s   ·   步长 \(studioFormat(dt*1000,5)) ms   ·   \(zero["min_cycles"].int) – \(zero["max_cycles"].int) 拍"
        }
        if route=="tree" {
            let steps=trial.isNull ? 200:trial["steps"].int
            return "\(studioFormat(clock.beats,5)) 拍   ·   \(steps) 个区间   ·   每区间 \(studioFormat(dt*1000,5)) ms"
        }
        let length=studioFormat(clock.duration,6)
        return "每拍 \(rate) s   ·   \(clock.periodic ? "最多 ":"")\(studioFormat(clock.beats,5)) 拍   ·   \(length) s"
    }
    struct Issue:Equatable {
        let tab:Int
        let message:String
        init(_ tab:Int,_ text:String){self.tab=tab;message=text}
    }
    /// Keep errors near the user's draft, including incomplete exponent input.
    /// The shared compiler is still authoritative for the full network.
    func issue()->Issue?{
        let general=route=="tree" ? 2:0
        func numeric(_ x:SJ)->Bool {if case .number(let v)=x{return v.isFinite};return false}
        func positive(_ x:SJ)->Bool {numeric(x) && x.value>0}
        func check(_ x:SJ,_ fallback:Double)->Bool{x.isNull ? fallback>0:positive(x)}
        func count(_ value:SJ,_ range:ClosedRange<Int>)->Bool{numeric(value) && range.contains(value.int)}
        guard check(options["hr"],75),clock.period.isFinite else{return Issue(general,"心率须为正数。")}
        if route=="zero"{
            guard options["periodic"].isNull,options["coupling"].isNull else{
                return Issue(0,"当前 0D 工程仍有耦合专用设置，请先移除。")
            }
            if !count(zero["steps_per_cycle"],2...100_000){return Issue(1,"每拍步数应在 2 – 100000 之间，须为整数。")}
            if !count(zero["min_cycles"],2...100_000) || !count(zero["max_cycles"],2...100_000) ||
                zero["min_cycles"].value>zero["max_cycles"].value{
                return Issue(1,"拍数须满足 2 ≤ 最少拍数 ≤ 最多拍数 ≤ 100000，均为整数。")
            }
            if !positive(zero["tol"]) || zero["tol"].value>=1{return Issue(1,"收敛容差应大于 0 且小于 1。")}
            return nil
        }
        for (field,name) in [("rho","密度"),("mu","动力黏度"),("cfl","CFL 数")] {
            if !options[field].isNull && !positive(options[field]) {return Issue(2,name+"须为正数。")}
        }
        if options["cfl"].value>1{return Issue(2,"CFL 数须大于 0 且不超过 1。")}
        if route=="tree" {
            let time=trial.isNull ? options["duration_s"]:trial["duration"]
            if (!time.isNull || !trial.isNull) && (!positive(time) || time.value>1800) {
                return Issue(2,"1D 计算时长应大于 0 且不超过 1800 秒。")
            }
            if pureWave && time.value>60{return Issue(2,"纯波形的时长上限为 60 秒。长时计算需要接入出口负载。")}
            if !trial.isNull && !count(trial["steps"],1...stepsLimit) {
                return Issue(2,"区间数须为 1 – \(stepsLimit) 的整数。端口总采样数不超过 10 万。")
            }
            let maximum=trial["maxDt"].text
            if pureWave && !maximum.isEmpty{return Issue(2,"纯波形使用自适应步长，请清空最大步长。")}
            if !maximum.isEmpty && !(Double(maximum).map{$0.isFinite && $0>0} ?? false){
                return Issue(2,"最大步长须为正数，留空则由求解器选择。")
            }
            return nil
        }
        if !check(options["duration_s"],0.02){return Issue(0,"瞬态时长须为正数。")}
        for (key,label) in [("macro_dt_s","耦合时间步"),("max_0d_dt_s","0D 最大时间步")]{
            if !check(options[key],1){return Issue(0,label+"须为正数。")}
        }
        if !options["initial_pressure_pa"].isNull && !numeric(options["initial_pressure_pa"]){
            return Issue(0,"请输入有效的初始压力。")
        }
        if !options["field_stride"].isNull && !count(options["field_stride"],1...100000){
            return Issue(0,"沿程场输出间隔应为 1 – 100000 的整数。")
        }
        if (options["duration_s"].double ?? 0.02)/dt>100_000{
            return Issue(0,"瞬态时长与耦合时间步之比不能超过 10 万，请调整其中一项。")
        }
        let p=options["periodic"]
        let limits=[("phases","每拍相位数",2...512),("max_cycles","最多拍数",1...200),("consecutive","连续稳定拍数",1...20)]
        for (key,name,range) in limits{
            if !p[key].isNull && !count(p[key],range){return Issue(3,name+"须为 \(range.lowerBound) – \(range.upperBound) 的整数。")}
        }
        if !p.isNull{
            for key in ["pressure_abs_pa","flow_abs_m3_s","volume_abs_m3","area_abs_m2"] where !check(p[key],1){
                return Issue(3,"各项绝对容差须为正数。")
            }
            let samples=p["phases"].double ?? 40
            let windows=ceil(clock.period/samples/dt)
            if windows>10000 || windows*samples*(p["max_cycles"].double ?? 60)>200000{
                return Issue(3,"每相位最多 1 万步，总计最多 20 万步。可减少拍数或增大耦合时间步。")
            }
        }
        let coupling=options["coupling"]
        let counts=[("max_iterations","最大迭代数",100),("max_backtracks","最大回溯次数",32),
                    ("gmres_restart","GMRES 重启长度",128),("gmres_max_iterations","GMRES 迭代上限",2000)]
        for (key,title,limit) in counts where !coupling[key].isNull && !count(coupling[key],1...limit){
            return Issue(4,title+"须为 1 – \(limit) 的整数。")
        }
        let tolerances=[("abs_flow_tol_m3_s","流量绝对容差",1e-16...1e-6),("rel_flow_tol","流量相对容差",0.0...0.01),
                        ("gmres_relative_tol","GMRES 相对容差",1e-14...0.01)]
        for (key,title,bounds) in tolerances where !coupling[key].isNull{
            if !numeric(coupling[key]) || !bounds.contains(coupling[key].value){
                return Issue(4,title+"应在 \(studioFormat(bounds.lowerBound)) – \(studioFormat(bounds.upperBound)) 之间。")
            }
        }
        let a=options["adaptive"]
        if !check(a["pressure_abs_pa"],1) || !check(a["volume_abs_m3"],1) {return Issue(5,"压力和交换体积绝对容差须为正数。")}
        for (values,tab) in [(p,3),(a,5)] where !values["relative"].isNull{
            if !numeric(values["relative"]) || !(0...0.1).contains(values["relative"].value){
                return Issue(tab,"相对容差范围为 0 – 0.1。")
            }
        }
        return nil
    }
}
