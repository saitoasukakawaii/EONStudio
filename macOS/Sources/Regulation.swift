import SwiftUI

/// Preview the same time base the solver will use. A mixed run ignores the standalone tree trial.
struct CirculationClock:Equatable {
    let rate:Double
    let duration:Double
    let periodic:Bool
    let mixed:Bool
    var period:Double {60/rate}
    var valid:Bool {period.isFinite && period>0 && duration.isFinite && duration>0}
    var beats:Double {duration/period}
    init(settings:SJ,route:String,trial:SJ) {
        rate=settings["hr"].double ?? 75
        mixed=route=="mixed"
        periodic=mixed && !settings["periodic"].isNull
        if periodic {
            duration=(settings["periodic"]["max_cycles"].double ?? 60)*60/rate
        } else if !mixed,let time=trial["duration"].double {duration=time}
        else {duration=settings["duration_s"].double ?? 0.02}
    }
    @MainActor init(_ model:CardioStore,trial:SJ = .null) {
        let tree=model.nodes.first{$0["type"].text=="Network1D"}
        self.init(settings:model.state["canvas"]["settings"],route:model.route,
                  trial:trial.isNull ? tree?["params"]["trial"] ?? .null:trial)
    }
    static func short(_ x:Double)->String {String(format:"%.6g",locale:Locale(identifier:"en_US_POSIX"),x)}
    var summary:String {
        guard valid else{return "请检查心率与时长"}
        return "\(Self.short(rate)) bpm · \(periodic ? "最多 ":"")\(Self.short(beats)) 拍 · \(Self.short(duration)) s"
    }
    func interval(_ values:SJ)->Int? {
        guard valid else{return nil}
        let manual=values["updateCycles"].value
        if manual>0{return Int(exactly:manual)}
        let n=values["tau"].value/period/10
        let rounded=max(1,floor(n+8*Double.ulpOfOne*n))
        return rounded<=Double(UInt32.max) ? Int(exactly:rounded):nil
    }
}

/// Keep unmodified legacy loads field-for-field intact. Only a deliberate edit adds regulation.
enum OutletOptions {
    static func merged(_ saved:SJ,defaults:SJ)->SJ {
        var next=defaults
        for key in saved.keys {next[key]=saved[key]}
        return next
    }
    static func issue(_ control:SJ)->String? {
        if control.isNull {return nil}
        for key in ["tau","gain","referenceFlow","radiusTolerance","updateCycles"] where !control[key].isNull {
            guard case .number(let x)=control[key],x.isFinite else{return "请输入有效数值，再保存调节参数。"}
            switch key {
            case "tau" where x<=0:return "时间常数 τ 必须大于 0 秒。"
            case "gain" where !(0...0.5).contains(x):return "增益范围为 0 至 0.5。"
            case "referenceFlow" where x<0 || !(x*1e6).isFinite:return "参考流量必须是非负有限值。"
            case "radiusTolerance" where x<0 || x>=1:return "半径阈值应大于等于 0 且小于 1。"
            case "updateCycles" where UInt32(exactly:x)==nil:return "更新间隔须为非负整数，0 表示自动。"
            default:break
            }
        }
        return nil
    }
    static func loadIssue(_ kind:String,values:SJ)->String? {
        if let issue=issue(values["regulation"]){return issue}
        if kind=="singleTree",!values["tailTolerance"].isNull {
            guard case .number(let value)=values["tailTolerance"],(0...0.01).contains(value) else{return "卷积尾项容差须为 0 至 0.01。"}
        }
        return nil
    }
    static func ml(_ value:SJ)->SJ {
        guard case .number(let x)=value else{return value}
        return .number(x*1e6)
    }
    static func si(_ value:SJ)->SJ {
        guard case .number(let x)=value else{return value}
        return .number(x/1e6)
    }
    static func loadDefaults(_ kind:String,library:SJ,keeping saved:SJ)->SJ {
        var result=library["loads"][kind]["defaults"]
        if library["adjustable"].items.contains(.string(kind)) {result["regulation"]=saved["regulation"]}
        return result
    }
}

struct RegulationForm:View {
    @Binding var control:SJ
    let defaults:SJ
    let clock:CirculationClock
    private var options:Binding<SJ> {
        Binding(get:{OutletOptions.merged(control,defaults:defaults)},set:{control=$0})
    }
    private var flow:Binding<SJ>{
        Binding(get:{OutletOptions.ml(options.wrappedValue["referenceFlow"])},
                set:{options.wrappedValue["referenceFlow"]=OutletOptions.si($0)})
    }
    var body:some View {
        let saved=options.wrappedValue
        VStack(alignment:.leading,spacing:11) {
            Toggle("启用末梢调节",isOn:options.field("enabled").flag)
                .fontWeight(.semibold).toggleStyle(.switch)
            if saved["enabled"].flag {
                Text(clock.summary).font(.callout.monospacedDigit()).foregroundStyle(.secondary)
                ScalarField("时间常数 τ",options.field("tau"),units:"s")
                ScalarField("参考流量",flow,units:"mL/s")
                ScalarField("调节增益",options.field("gain"),units:"0 – 0.5")
                Toggle("搏动修正",isOn:options.field("pulsatility").flag)
                ScalarField("更新间隔",options.field("updateCycles"),units:"拍")
                Text("参考流量和间隔填 0 时自动确定。").font(.caption).foregroundStyle(.secondary)
                ScalarField("半径阈值",options.field("radiusTolerance"))
                if let message=OutletOptions.issue(saved) {
                    StudioNotice(text:message,warning:true)
                }else if let count=clock.interval(saved) {
                    let first=Double(count)*clock.period
                    let short=clock.duration<=first*(1+8*Double.ulpOfOne)
                    StudioNotice(text:"每 \(count) 拍检查一次，首次在 \(CirculationClock.short(first)) s。"+(short ? "当前时长看不到首次检查后的变化，请增加计算时长。":""),warning:short)
                }else{StudioNotice(text:"请检查心率、时长和更新间隔。",warning:true)}
            } else {
                Text("使用固定负载。关闭调节后仍保留已填参数。").font(.callout).foregroundStyle(.secondary)
                if let issue=OutletOptions.issue(saved){StudioNotice(text:issue+" 重新启用后可以修改。",warning:true)}
            }
        }.padding(13).background(Color.accentColor.opacity(0.055),in:RoundedRectangle(cornerRadius:10))
    }
}
