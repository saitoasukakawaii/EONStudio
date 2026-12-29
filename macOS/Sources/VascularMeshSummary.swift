import SwiftUI

/// Physical groups are checked against the exported MSH before the worker
/// reports them. The viewport's three ordinal colours are only a legend.
struct VascularMeshSummary:View {
    @ObservedObject var model:SuiteStore
    private var report:SJ {
        guard !model.stale,model.snapshot?.referenceMesh==true else{return .null}
        return model.result?.vascularMesh ?? .null
    }
    var body:some View{
        VStack(alignment:.leading,spacing:12){
            StudioSectionTitle("重建模型","LPS · Tet4")
            if !report.isNull {
                HStack{
                    Text("\(report["segments"].int) 段血管")
                    Spacer()
                    Text("间距 \(studioFormat(report["step"].value,4)) mm")
                }.font(.callout.monospacedDigit())
                Text("输出单位为 m，阶梯边界修正了 \(report["regularized"].int) 个体素。")
                    .fixedSize(horizontal:false,vertical:true).font(.callout).foregroundStyle(.secondary)
                Divider()
                StudioSectionTitle("Gmsh 边界标签","已按网格核对")
                VStack(spacing:7){
                    HStack{
                        Text("位置").frame(maxWidth:.infinity,alignment:.leading)
                        Text("标签").frame(width:44,alignment:.trailing)
                        Text("三角面").frame(width:68,alignment:.trailing)
                    }.font(.caption).foregroundStyle(.secondary)
                    Divider()
                    ForEach(report["ports"].items.indices,id:\.self){i in
                        let item=report["ports"][i],id=item["node"].int,closed=item["closed"].flag
                        let kind=closed ? "盲端":(id==report["inlet"].int ? "入口":"出口")
                        entry("N\(id)  \(kind)",tag:item["tag"].int,wall:closed)
                    }
                    entry("管壁含盲端",tag:3,wall:false)
                }.padding(10).background(.background,in:RoundedRectangle(cornerRadius:9))
                Text("视图颜色按 0 入口、1 管壁、2 出口分组。设置边界时请用表内标签。")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
                Button("导出边界表…"){export()}
            }else{
                StudioNotice(text:"运行后核对实际网格标签。请保留配方与 lumen.npz、端口和双腔标签的完整目录。")
            }
            HStack{
                Button(model.dirty ? "编辑配方 *":"查看配方…"){model.panel = .editor}
                if let folder=model.input.source?.deletingLastPathComponent(){
                    Button("模型目录"){NSWorkspace.shared.open(folder)}
                }
            }.controlSize(.small)
        }
    }
    private func entry(_ label:String,tag:Int,wall:Bool)->some View{
        HStack{
            Text(label).frame(maxWidth:.infinity,alignment:.leading)
            Text(String(tag)).frame(width:44,alignment:.trailing)
            Text(wall ? "并入壁面":report["faces"][String(tag)].text).frame(width:68,alignment:.trailing)
        }.font(.callout.monospacedDigit()).textSelection(.enabled)
    }
    static func csv(_ report:SJ)->String{
        var lines=["node,role,physical_tag,triangle_count"]
        for entry in report["ports"].items {
            let node=entry["node"].int,closed=entry["closed"].flag
            let role=closed ? "blind":(node==report["inlet"].int ? "inlet":"outlet")
            let tag=entry["tag"].int
            let faces=closed ? "":String(report["faces"][String(tag)].int)
            lines.append("\(node),\(role),\(tag),\(faces)")
        }
        lines.append(",wall,3,\(report["faces"]["3"].int)")
        return lines.joined(separator:"\n")+"\n"
    }
    private func export(){
        do{try StudioFiles.write(Data(Self.csv(report).utf8),name:"血管边界标签.csv")}
        catch{model.error=error.localizedDescription}
    }
}
