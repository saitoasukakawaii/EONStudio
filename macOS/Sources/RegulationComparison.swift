import SwiftUI

/// Off and on runs may have different accepted time steps. Never join by row index.
enum RegulationPlot {
    static func chart(_ row:SJ,trend:Bool,count:Int)->PlotSpec {
        let unit=row["unit"].text
        let lines=["off","on"].enumerated().map{ index,key in
            let curve=row[key], y=curve[trend ? "means":"values"].numbers
            let x=trend ? y.indices.map{Double($0+1)}:curve["seconds"].numbers
            var line=PlotLine(index==0 ? "关闭调节":"开启调节",x,y,unit:unit,index:index)
            line.color=index==0 ? "#65778D":"#017C73"
            if index==0 {line.style="dash"}
            if y.count==1 || (trend && y.count<=15) {line.marker=3}
            return line
        }
        return PlotSpec(title:trend ? "逐拍均值":"第 \(count) 拍波形",xTitle:trend ? "心拍":"相位 (s)",
                        yTitle:unit,lines:lines,legendX:0.98,legendY:0.04,fontSize:11)
    }
    static func description(_ row:SJ,period:Double)->String {
        let metric:String
        switch row["method"].text {
        case "native_0d_flux":metric="按 0D 子步净通过量计算。"
        case "native_0d_trapezoid":metric="按已接受的 0D 子步积分。"
        case "sampled_0d_trapezoid":metric="按输出采样点积分，稀疏采样可能遗漏峰值。"
        default:metric="压力按步长加权，净流量以流入末梢为正。"
        }
        guard row["unit"].text=="mL/s" else{return metric}
        let a=row["control"].value,b=row["active"].value
        return "末拍净量 \(studioFormat(a*period,5)) → \(studioFormat(b*period,5)) mL   ·   \(studioFormat(a*0.06,5)) → \(studioFormat(b*0.06,5)) L/min   ·   "+metric
    }
}

struct RegulationComparisonPanel:View {
    @ObservedObject var model:CardioStore
    @State private var search=""
    @State private var selected:Int?=0
    private var study:SJ {model.regulationStudy["study"]}
    private var rows:[SJ] {study["rows"].items}
    private var visible:[Int] {
        rows.indices.filter{index in
            search.isEmpty || rows[index]["metric"].text.localizedCaseInsensitiveContains(search)
        }
    }
    private func export(){
        do {
            let csv=model.regulationStudy["csv"].text
            guard !csv.isEmpty else{throw StudioFailure("当前对照未返回逐拍数据。")}
            try StudioFiles.write(Data(("\u{feff}"+csv).utf8),name:"末梢调节逐拍对照.csv")
        }catch{model.failure=error.localizedDescription}
    }
    var body:some View {
        let count=study["count"].int
        let summary="同一快照 · \(count) 拍 · 周期 \(studioFormat(study["period"].value)) s · 阻抗更新 \(study["updates"].int) 次"
        CardioDialog(model:model,title:"调节对照",subtitle:summary,
                     width:min(1070,(NSScreen.main?.visibleFrame.width ?? 1190)-80),
                     height:min(754,(NSScreen.main?.visibleFrame.height ?? 865)-108)){
            HStack(spacing:0) {
                VStack(alignment:.leading,spacing:10) {
                    StudioSectionTitle("对照通道","\(visible.count) / \(rows.count)")
                    StudioSearchList(prompt:"查找部位或物理量",query:$search,selection:$selected,ids:visible,
                                     activate:{selected=$0}){index,active in
                        let row=rows[index]
                        VStack(alignment:.leading,spacing:4){
                            Text(row["name"].text).lineLimit(1).truncationMode(.middle)
                                .fontWeight(active ? .semibold:.regular)
                            Text(row["change"].text+" "+row["unit"].text)
                                .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                        }
                    }
                    Button(action:export){Label("导出逐拍 CSV…",systemImage:"square.and.arrow.up").frame(maxWidth:.infinity)}
                        .disabled(rows.isEmpty).buttonStyle(.borderedProminent)
                    Button("重新计算对照组"){model.compareRegulation(recalculate:true)}
                        .help("重新读取原结果快照，另存一次关闭调节的运行记录。")
                }.padding(14).frame(width:245).background(.bar)
                Divider()
                if let selected,rows.indices.contains(selected) {
                    charts(rows[selected],count:count).id("\(selected)-"+study["controlId"].text)
                }else{
                    StudioEmpty("没有匹配的通道","magnifyingglass","清空搜索或在左侧选择一个通道。")
                }
            }
        }
    }
    private func metric(_ label:String,_ value:String,tint:Color)->some View {
        VStack(alignment:.leading,spacing:3){
            Text(label).font(.caption).foregroundStyle(.secondary)
            Text(value).font(.title3.monospacedDigit().weight(.medium)).foregroundStyle(tint).lineLimit(1).minimumScaleFactor(0.7)
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
    private func charts(_ row:SJ,count:Int)->some View {
        GeometryReader{geo in
            ScrollView{
                VStack(alignment:.leading,spacing:10){
                    HStack {
                        Text(row["metric"].text).font(.headline)
                        Spacer()
                        if model.stale {Label("取自原任务快照",systemImage:"clock").foregroundStyle(.orange)}
                    }
                    HStack(spacing:12){
                        metric("末拍 · 关闭",studioFormat(row["control"].value),tint:.secondary)
                        metric("末拍 · 开启",studioFormat(row["active"].value),tint:.teal)
                        metric("开启 − 关闭",studioFormat(row["difference"].value),tint:.primary)
                    }
                    Text(RegulationPlot.description(row,period:study["period"].value)).font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal:false,vertical:true)
                    if study["updates"].int==0 {StudioNotice(text:"没有发生阻抗更新，请检查时长、增益和半径阈值。",warning:true)}
                    ForEach([false,true],id:\.self){trend in
                        StudioPlot(spec:RegulationPlot.chart(row,trend:trend,count:count))
                            .frame(height:max(170,(geo.size.height-198)/2))
                            .clipShape(RoundedRectangle(cornerRadius:8))
                            .overlay(RoundedRectangle(cornerRadius:8).stroke(.separator))
                            .help("双击在独立窗口绘图或导出")
                    }
                    Text("累计容积收支误差峰值   关闭 \(studioFormat(study["controlBudget"].value,4)) mL   ·   开启 \(studioFormat(study["activeBudget"].value,4)) mL")
                        .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                    DisclosureGroup("查看对照来源"){
                        Text("开启  \(study["activeId"].text)\n关闭  \(study["controlId"].text)").textSelection(.enabled).font(.caption.monospaced())
                    }.font(.caption)
                }.padding(15)
            }
        }
    }
}
