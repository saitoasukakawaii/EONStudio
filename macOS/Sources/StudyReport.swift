import SwiftUI

struct StudyReport:View {
    var data:SJ
    @State private var item=0
    @State private var physical=false
    @State private var iteration=true
    var params:[SJ]{data["parameters"].items}
    var stats:[SJ]{data["statistics"].items}
    var columns:[SJ]{data["sensitivity_columns"].items}
    var iterations:[SJ]{data["calibration"]["trace"].items}
    var inverse:Bool {data["mode"].text=="inverse"}
    var morris:Bool {data["mode"].text=="morris"}
    var series:[SJ]{data["series"].items}
    func fmt(_ v:SJ)->String {v.double.map{studioFormat($0)} ?? "—"}
    func name(_ i:Int)->String {params[i]["node"].text+"."+params[i]["key"].text}
    var body:some View {
        HStack(alignment:.top,spacing:18){
            VStack(alignment:.leading,spacing:14){
                Text("本机候选求解 \(data["native_evaluations"].text) 次").font(.title3.weight(.medium))
                if inverse {
                    Text("目标函数   \(fmt(data["objective_initial"])) → \(fmt(data["objective_final"]))").font(.headline.monospacedDigit())
                    Text("停止原因   "+data["calibration"]["reason"].text).foregroundStyle(.secondary)
                }
                if !data["local_rank"].isNull {
                    let rank=data["local_rank"]["rank"].int
                    Label("局部灵敏度矩阵秩   \(rank) / \(params.count)",systemImage:rank<params.count ? "exclamationmark.triangle":"function")
                        .foregroundStyle(rank<params.count ? Color.orange:Color.primary)
                }
                Divider()
                ScrollView {
                    VStack(alignment:.leading,spacing:12) {
                        ForEach(params.indices,id:\.self){i in
                            let p=params[i]
                            VStack(alignment:.leading,spacing:5){
                                Text(name(i)).bold()
                                Text(fmt(p["initial"])+(inverse ? " → "+fmt(data["final_parameters"][i]):"")+"   "+p["unit"].text)
                                if !columns.isEmpty {Text("归一化 RMS   "+fmt(data["sensitivity_columns"][i]["rms_normalized"])).foregroundStyle(.secondary)}
                                if !stats.isEmpty {
                                    let stat=data["statistics"][item]
                                    let a=morris ? "mean_absolute":"first", b=morris ? "standard_deviation":"total"
                                    Text((morris ? "μ*   ":"S₁   ")+fmt(stat[a][i])+(morris ? "    σ   ":"    ST   ")+fmt(stat[b][i]))
                                }
                            }.monospacedDigit().frame(maxWidth:.infinity,alignment:.leading)
                            Divider()
                        }
                    }.textSelection(.enabled)
                }
                Text(stats.isEmpty ? "局部秩不足提示可能无法独立识别全部参数。请结合观测误差和参数边界评估结果。":"有限样本提供探索性估计。请增加样本或更换随机种子，检查指数的稳定性。")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            }.frame(width:306)
            Divider()
            VStack(alignment:.leading,spacing:13) {
                HStack{
                    if inverse && !iterations.isEmpty {
                        Picker("图形",selection:$iteration){Text("目标函数").tag(true);Text("灵敏度").tag(false)}
                            .pickerStyle(.segmented).labelsHidden().frame(width:180)
                    }
                    if !showTrace {
                        Picker("响应",selection:$item){
                            ForEach(series.indices,id:\.self){i in
                                Text(series[i]["channel"].text+" · "+series[i]["metric"].text).tag(i)
                            }
                        }
                        if !columns.isEmpty {Toggle("原始尺度",isOn:$physical)}
                    }
                }
                let spec=plot
                StudioPlot(spec:spec).clipShape(RoundedRectangle(cornerRadius:7))
                Text(data["method"].text).foregroundStyle(.secondary).font(.caption).lineLimit(3)
                HStack {
                    Button("保存完整报告…"){try? StudioFiles.write(Data(data.pretty.utf8),name:"study_report.json")}
                    Spacer()
                    Button("编辑图形…"){FigureController.show(spec)}.disabled(spec.lines.isEmpty)
                }
            }
        }
    }
    var showTrace:Bool {inverse && iteration && !iterations.isEmpty}
    var plot:PlotSpec {
        if showTrace {
            let x=[0.0]+iterations.map{$0["iteration"].value}
            let y=[data["objective_initial"].value]+iterations.map{$0["objective"].value}
            var line=PlotLine("目标函数",x,y);line.marker=4
            return PlotSpec(xTitle:"迭代次数",yTitle:"目标函数",lines:[line])
        }
        if !stats.isEmpty {
            let s=data["statistics"][item]
            var lines:[PlotLine]=[]
            let keys=morris ? ["mean_absolute","standard_deviation"]:["first","total"]
            for i in keys.indices {
                var x=[Double](),y=[Double]()
                for j in params.indices {
                    if let v=s[keys[i]][j].double {x.append(Double(j+1));y.append(v)}
                }
                let labels=morris ? ["μ*","σ"]:["S₁","ST"]
                var line=PlotLine(labels[i],x,y,index:i)
                line.marker=6;lines.append(line)
            }
            return PlotSpec(title:s["channel"].text,xTitle:"参数编号（按左侧次序）",yTitle:morris ? "基本效应":"敏感性指数",lines:lines,
                            xTicks:params.indices.map{Double($0+1)})
        }
        let start=series.prefix(item).reduce(0){$0+$1["samples"].items.count}
        let times=data["series"][item]["samples"].items.map{$0[0].value}
        let lines=columns.indices.map{i in
            let values=columns[i][physical ? "physical":"normalized"].numbers
            var line=PlotLine(columns[i]["parameter"].text,times,Array(values.dropFirst(start).prefix(times.count)),index:i)
            if times.count<5 {line.marker=6}
            return line
        }
        return PlotSpec(xTitle:"时间 (s)",yTitle:physical ? "响应导数":"归一化灵敏度",lines:lines)
    }
}
