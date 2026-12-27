import SwiftUI

struct SolverEditor:View {
    @ObservedObject var model:CardioStore
    @State private var options:SJ
    @State private var zero:SJ
    @State private var solver:String
    @State private var periodic:Bool
    @State private var adaptive:Bool
    @State private var trial:SJ
    @State private var tab=0
    init(model:CardioStore){
        self.model=model
        let data=model.state["canvas"]["settings"]
        if model.diagnostic && !model.stale {
            _tab=State(initialValue:model.route=="zero" ? 1:3)
        }
        _options=State(initialValue:data)
        _zero=State(initialValue:model.state["zero"])
        _solver=State(initialValue:model.state["solver"].text)
        _periodic=State(initialValue:!data["periodic"].isNull)
        _adaptive=State(initialValue:!data["adaptive"].isNull)
        let tree=model.nodes.first{$0["type"].text=="Network1D"}
        _trial=State(initialValue:tree?["params"]["trial"] ?? .null)
    }
    private func number(_ key:String,_ title:String,_ defaultValue:String,_ unit:String="")->some View {
        let parts=key.split(separator:".").map(String.init)
        let field=parts.reduce($options){$0.field($1)}
        return ScalarField(title,field,units:unit,key:key,numeric:true,placeholder:defaultValue,allowEmpty:true)
    }
    private func apply() {
        var next=model.state,settings=options
        if periodic {
            if settings["periodic"].isNull {settings["periodic"]=[:]}
        } else {settings["periodic"] = .null}
        if adaptive {
            settings["study_substeps"] = .null
            let base=model.library["adaptive"]
            for key in base.keys where settings["adaptive"][key].isNull {settings["adaptive"][key]=base[key]}
        } else { settings["adaptive"] = .null }
        if settings["coupling"].fields.isEmpty {settings["coupling"] = .null}
        next["canvas"]["settings"]=settings
        next["zero"]=zero;next["solver"] = .string(solver)
        for index in model.nodes.indices where model.nodes[index]["type"].text=="Network1D" {
            var parameters=model.nodes[index]["params"]
            for key in ["duration","steps"] {parameters["trial"][key]=trial[key]}
            parameters["trial"]["maxDt"] = .string(trial["maxDt"].text)
            if !parameters["config"]["blood"].isNull {
                for key in ["rho","mu"] where !settings[key].isNull {parameters["config"]["blood"][key]=settings[key]}
            }
            for key in ["Ccfl","cfl"] where !settings["cfl"].isNull && !parameters["config"]["solver"][key].isNull {
                parameters["config"]["solver"][key]=settings["cfl"]
            }
            next["canvas"]["nodes"][index]["params"]=parameters
        }
        model.commit(next,close:true)
    }
    var body:some View {
        CardioDialog(model:model,title:"求解设置",subtitle:"当前拓扑适用 \(model.routeName) · 留空的可选参数使用求解器默认值",submit:apply,width:724,height:614) {
            VStack(alignment:.leading,spacing:15) {
                Picker("求解器",selection:$solver){
                    ForEach(["auto","zero","tree","mixed"],id:\.self){id in Text(CardioStore.routeName(id)).tag(id)}
                }.pickerStyle(.segmented)
                Picker("",selection:$tab){
                    ForEach(["基础","0D 收敛","1D 网络","周期","耦合","自适应"].indices,id:\.self){i in
                        Text(["基础","0D 收敛","1D 网络","周期","耦合","自适应"][i]).tag(i)
                    }
                }.pickerStyle(.segmented).labelsHidden()
                ScrollView {
                    VStack(alignment:.leading,spacing:13) {
                        switch tab {
                        case 0:
                            number("hr","心率","75","bpm")
                            Picker("0D 积分器",selection:$options.field("integrator").text){
                                Text("默认").tag("");Text("后向欧拉").tag("backward_euler");Text("RK4").tag("rk4")
                            }.onChange(of:options["integrator"].text){_,key in if key.isEmpty{options["integrator"] = .null}}
                            number("duration_s","瞬态时长","0.02","s")
                            number("macro_dt_s","耦合时间步","0.0004","s")
                            number("max_0d_dt_s","0D 最大时间步","0.0002","s")
                            number("initial_pressure_pa","初始压力","10000","Pa")
                            number("field_stride","沿程场输出间隔","10","步")
                        case 1:
                            ScalarField("每拍步数",$zero.field("steps_per_cycle"))
                            ScalarField("最少拍数",$zero.field("min_cycles"))
                            ScalarField("最多拍数",$zero.field("max_cycles"))
                            ScalarField("收敛容差",$zero.field("tol"))
                            if model.diagnostic && !model.stale && !model.output["zeroCycle"].isNull {
                                let cycle=model.output["zeroCycle"]
                                StudioNotice(text:"上次运行至第 "+cycle["cycles"].text+" 拍尚未判稳。可保留容差和每拍步数，提高最多拍数后重新计算。修改不会覆盖上次记录。",warning:true)
                            }
                            ValueFields(data:$options,omit:Set(options.keys).subtracting(["cycle_norm","stable_cycles","leaflet_contact"]))
                        case 2:
                            number("rho","密度","1060","kg/m³")
                            number("mu","动力黏度","0.004","Pa·s")
                            number("cfl","CFL 数","0.5")
                            if !trial.isNull {
                                Divider();StudioSectionTitle("血管树共同时间轴")
                                ScalarField("计算时长",$trial.field("duration"),units:"s")
                                ScalarField("区间数",$trial.field("steps"))
                                ScalarField("最大步长",$trial.field("maxDt"),units:"s",placeholder:"自动",allowEmpty:true)
                            }
                        case 3:
                            Toggle("启用耦合周期求解",isOn:$periodic)
                            if periodic {
                                number("periodic.phases","每拍相位数","40")
                                number("periodic.max_cycles","最多拍数","60")
                                number("periodic.consecutive","连续稳定拍数","2")
                                number("periodic.relative","相对容差","1e-3")
                                number("periodic.pressure_abs_pa","压力绝对容差","1","Pa")
                                number("periodic.flow_abs_m3_s","流量绝对容差","1e-9","m³/s")
                                number("periodic.volume_abs_m3","体积绝对容差","5e-9","m³")
                                number("periodic.area_abs_m2","面积绝对容差","1e-9","m²")
                            } else {StudioNotice(text:"当前输出瞬态结果。周期求解可比较相邻心动周期的误差，并核查连续稳定拍数。")}
                        case 4:
                            Picker("线性求解器",selection:$options.field("coupling").field("linear_solver").text) {
                                Text("默认").tag("");Text("稠密").tag("dense");Text("稀疏 GMRES").tag("sparse_gmres")
                            }.onChange(of:options["coupling"]["linear_solver"].text){_,key in if key.isEmpty{options["coupling"]["linear_solver"] = .null}}
                            number("coupling.abs_flow_tol_m3_s","流量绝对容差",periodic ? "1e-13":"1e-12","m³/s")
                            number("coupling.rel_flow_tol","流量相对容差",periodic ? "1e-9":"1e-8")
                            number("coupling.max_iterations","最大迭代数","24")
                            number("coupling.max_backtracks","最大回溯次数","16")
                            number("coupling.gmres_restart","GMRES 重启长度","30")
                            number("coupling.gmres_max_iterations","GMRES 迭代上限","300")
                            number("coupling.gmres_relative_tol","GMRES 相对容差","1e-10")
                        default:
                            Toggle("启用自适应时间步",isOn:$adaptive)
                            if adaptive {
                                number("adaptive.pressure_abs_pa","压力绝对容差","1","Pa")
                                number("adaptive.volume_abs_m3","交换体积绝对容差","1e-11","m³")
                                number("adaptive.relative","相对容差","0.001")
                            }
                        }
                    }.padding(10)
                }.id(tab)
            }.padding(20)
        }
    }
}

struct CardioTools:View {
    @ObservedObject var model:CardioStore
    @State private var values:SJ
    @State private var custom:Bool
    init(model:CardioStore) {
        self.model=model
        _values=State(initialValue:model.tools.isNull ? model.library["tools"]:model.tools)
        _custom=State(initialValue:!model.tools.isNull)
    }
    var body:some View {
        CardioDialog(model:model,title:"耦合工具路径",subtitle:"默认选用应用自带的 Apple 芯片求解器。",submit:{
            model.tools=custom ? values:.null;model.persist();model.panel=nil
        },width:685,height:408){
            VStack(alignment:.leading,spacing:14) {
                Toggle("使用自定义工具",isOn:$custom)
                ForEach(["python","compiler","solver"],id:\.self){key in
                    VStack(alignment:.leading) {
                        Text(["python":"Python 解释器","compiler":"图编译器","solver":"耦合求解器"][key]!)
                        HStack {
                            TextField("",text:$values.field(key).text)
                            Button("选择…"){if let url=StudioFiles.pick([]) {values[key] = .string(url.path)}}
                        }
                    }.disabled(!custom)
                }
                if custom {StudioNotice(text:"运行时会执行你指定的程序，请仅使用可信工具。",warning:true)}
            }.padding(20)
        }
    }
}
