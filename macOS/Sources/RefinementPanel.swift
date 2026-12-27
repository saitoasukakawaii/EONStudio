import SwiftUI

struct RefinementPanel:View {
    @ObservedObject var model:CardioStore
    @State private var substeps:SJ=4
    @State private var limit:SJ=1
    @State private var result:SJ=[:]
    @State private var threshold=1.0
    @State private var index=0
    var channels:[SJ]{ result["channels"].items }
    var channel:SJ {result["channels"][index]}
    var levels:[SJ] {result["levels"].items}
    var body:some View {
        CardioDialog(model:model,title:"时间与空间离散加密",subtitle:"从同一工程快照独立计算五组耦合模型，比较接口量和外周床响应。",width:898,height:615){
            VStack(alignment:.leading,spacing:12){
                HStack(spacing:18) {
                    ScalarField("1D 固定子步",$substeps)
                    ScalarField("末次相对差阈值",$limit,units:"%")
                    Spacer()
                    Button("开始验证",action:compute).buttonStyle(.borderedProminent).disabled(model.route != "mixed")
                }
                if channels.isEmpty {
                    StudioEmpty(model.route=="mixed" ? "五级网格验证":"需要耦合工程","square.grid.3x3.square",
                                model.route=="mixed" ? "首先将时间步缩短至 1/2 和 1/4。固定最细时间步后，再把血管网格数加倍、增至四倍。":"请打开含 0D 回路和 1D 血管的工程，例如算例库中的耦合回路。")
                }else{
                    ScrollView{
                        VStack(alignment:.leading,spacing:14){
                            levelTable
                            Divider()
                            HStack{
                                Picker("响应",selection:$index){
                                    ForEach(channels.indices,id:\.self){j in Text(channels[j]["label"].text).tag(j)}
                                }
                                Spacer()
                                Text("通过 \(channels.filter{$0["pass"].flag}.count) / \(channels.count)    ·    阈值 \(studioFormat(threshold))%")
                            }
                            differences
                            Label(channel["verdict"].text,systemImage:channel["pass"].flag ? "checkmark.circle.fill":"exclamationmark.triangle")
                                .foregroundStyle(channel["pass"].flag ? Color.green:Color.orange)
                            Text("按公共时间点比较压力，按区间平均流量比较流量。末次差值需小于前次差值且不超过设定阈值。缺少参考峰值或周期尚未收敛时不会通过筛查。")
                                .foregroundStyle(.secondary).font(.callout).fixedSize(horizontal:false,vertical:true)
                        }.padding(4)
                    }
                    HStack {
                        Button("结果目录"){NSWorkspace.shared.open(URL(fileURLWithPath:result["folder"].text))}
                        Spacer()
                        Button("另存差值表…"){exportCSV()}
                    }
                }
            }.padding(16)
        }
    }
    private var levelTable:some View {
        Grid(alignment:.leading,horizontalSpacing:30,verticalSpacing:7) {
            GridRow{
                Text("级别");Text("步长 (ms)");Text("1D 网格");Text("子步");Text("接受步数");Text("周期");Text("状态")
            }.foregroundStyle(.secondary)
            Divider()
            ForEach(levels.indices,id:\.self){i in
                let v=levels[i]
                GridRow{
                    Text(v["id"].text).bold();Text(studioFormat(v["step"].value*1000));Text(v["cells"].text)
                    Text(v["substeps"].text);Text(v["accepted"].text);Text(v["cycles"].text)
                    Text(v["ready"].flag ? "就绪":"未收敛").foregroundStyle(v["ready"].flag ? Color.primary:Color.orange)
                }
            }
        }.monospacedDigit().padding(11).frame(maxWidth:.infinity,alignment:.leading).background(.quaternary,in:RoundedRectangle(cornerRadius:8))
    }
    private var differences:some View {
        Grid(alignment:.leading,horizontalSpacing:22,verticalSpacing:8){
            GridRow{
                Text("维度");Text("工况");Text("离散尺度");Text("绝对差 (\(channel["unit"].text))")
                Text("相对峰值");Text("阶数")
            }.foregroundStyle(.secondary)
            Divider()
            ForEach(channel["rows"].items.indices,id:\.self){i in
                let row=channel["rows"][i]
                GridRow {
                    Text(row["axis"].text);Text(row["pair"].text);Text(row["mesh"].text)
                    Text(studioFormat(row["delta"].value));Text(row["peak"].text);Text(row["rate"].text)
                }.foregroundStyle(row["ready"].flag ? Color.primary:Color.orange)
            }
        }.monospacedDigit().textSelection(.enabled)
    }
    private func compute(){
        guard let threshold=limit.double,threshold.isFinite,threshold>0,(2...512).contains(substeps.int) else {
            model.failure="请输入 2–512 的整数子步数和正的百分比阈值";return
        }
        model.perform("refine",["state":model.state,"tools":model.tools,"substeps":substeps,"limit":limit],label:"计算时间和空间加密序列"){data in
            self.threshold=threshold;index=0;result=data
            model.record("加密验证完成 · \(channels.count) 个响应量")
        }
    }
    private func exportCSV(){
        let file=URL(fileURLWithPath:result["folder"].text).child("differences.csv")
        do {try StudioFiles.write(try Data(contentsOf:file),name:"differences.csv")}
        catch {model.failure=error.localizedDescription}
    }
}
