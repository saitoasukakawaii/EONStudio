import SwiftUI

struct StudioHome:View {
    @ObservedObject var session:StudioSession
    var icon:NSImage?
    @Environment(\.openWindow) private var openWindow
    @Environment(\.colorScheme) var scheme
    var body:some View {
        ZStack{
            Color(nsColor:.windowBackgroundColor)
            LinearGradient(colors:[Color.accentColor.opacity(0.075),.clear,.clear],startPoint:.topLeading,endPoint:.bottomTrailing)
            VStack(alignment:.leading,spacing:17) {
                HStack(spacing:14){
                    Image(nsImage:icon ?? NSApplication.shared.applicationIconImage).resizable().scaledToFit().frame(width:68,height:68)
                    VStack(alignment:.leading,spacing:2) {
                        Text("EON Studio").font(.system(size:31,weight:.semibold,design:.rounded))
                        Text("心血管建模与三维仿真").font(.title3).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button{session.beginSearch(in:"main")}label:{
                        HStack(spacing:9){
                            Label("查找操作",systemImage:"magnifyingglass")
                            Text("⌘K").font(.caption.monospaced()).foregroundStyle(.secondary)
                        }
                    }.controlSize(.large).help("搜索工作区、算例、工具和最近工程")
                    Button(action:session.choose){Label("打开文件…",systemImage:"folder")}.controlSize(.large)
                }
                Grid(horizontalSpacing:16,verticalSpacing:16) {
                    GridRow{
                        tile("cardio","EONCardio","血流建模","连接 0D 回路、1D 血管树和耦合模型，分析波形、反射与参数敏感性。","#1F71D6","waveform.path.ecg")
                        tile("image","EONMedImage","医学影像","分割影像，复核分支与双腔截面，生成 1D 血管树或四面体网格。","#008B80","square.3.layers.3d")
                    }
                    GridRow{
                        tile("mesh","EONMesh","网格生成与检查","生成流体或共形流固网格，检查四面体质量、体积与材料界面。","#7855C9","cube.transparent")
                        tile("sim","EONSim","三维有限元求解","运行本机算例，查看压力、速度、位移和随时间变化的流固场。","#136FA8","water.waves")
                    }
                }
                HStack(spacing:12) {
                    Text("快速开始").font(.callout.weight(.semibold)).foregroundStyle(.secondary)
                    Button{session.useCardio{$0.example("RegulatedOutlets")}}label:{Label("双出口调节",systemImage:"arrow.triangle.branch")}
                    Button{session.useCardio{$0.example("heartRegulated")}}label:{Label("四腔心脏闭环",systemImage:"heart.text.square")}
                    Button{session.imageExample(.branch)}label:{Label("Y 形 CTA",systemImage:"square.3.layers.3d")}
                    Button{session.useCardio{$0.panel = .scenarios}}label:{Label("浏览算例",systemImage:"books.vertical")}
                    Button{session.useCardio{$0.runs()}}label:{Label("计算历史",systemImage:"clock.arrow.circlepath")}
                    Spacer()
                }
                HStack(spacing:16){
                    Button{openWindow(id:"viewer")}label:{Label("三维分析与回放",systemImage:"play.rectangle.on.rectangle")}
                    Menu("随包样例") {
                        Button("左心室与体循环"){session.useCardio{$0.example("default")}}
                        Button("三树闭环"){session.useCardio{$0.example("avWK")}}
                        Button("分叉主动脉弓"){if let url=session.viewer.sample {session.openViewer(url)}}
                        Button("双腔夹层"){if let url=session.viewer.dissectionSample{session.openViewer(url)}}
                        Button("单拍解剖模型"){if let url=session.viewer.shortCase{session.open(url)}}
                    }.fixedSize()
                    RecentProjects(model:session.cardio,open:session.open)
                    Spacer()
                    Button{openWindow(id:"guide")}label:{Label("使用指南",systemImage:"questionmark.circle")}
                    SettingsLink{Label("设置",systemImage:"gearshape")}
                }.controlSize(.regular).buttonStyle(.borderless)
                Divider()
                HStack{
                    Text("拖入工程、影像、网格或计算结果即可打开。").foregroundStyle(.secondary)
                    Spacer()
                    Text("仅供研究使用").foregroundStyle(.secondary)
                }.font(.callout)
            }.padding(.horizontal,37).padding(.vertical,26).frame(maxWidth:1100)
        }.frame(minWidth:839,minHeight:590)
            .dropDestination(for:URL.self){urls,_ in
                guard let url=urls.first else{return false}
                session.open(url);return true
            }
            .alert("无法打开",isPresented:Binding(get:{session.alert != nil},set:{if !$0{session.alert=nil}})){
                Button("好"){session.alert=nil}
            }message:{Text(session.alert ?? "")}
    }
    private func tile(_ id:String,_ title:String,_ subtitle:String,_ text:String,_ color:String,_ symbol:String)->some View {
        StudioTile(id:id,title:title,subtitle:subtitle,detail:text,color:Color(nsColor:NSColor(studio:color)),symbol:symbol){
            openWindow(id:id)
        }
    }
}
private struct RecentProjects:View{
    @ObservedObject var model:CardioStore
    let open:(URL)->Void
    var body:some View{
        if !model.recent.isEmpty{
            Menu("最近工程"){
                ForEach(model.recent,id:\.self){file in
                    let url=URL(fileURLWithPath:file)
                    Button(url.lastPathComponent){open(url)}.help(file)
                }
            }.fixedSize()
        }
    }
}
private struct StudioTile:View {
    let id:String,title:String,subtitle:String,detail:String
    let color:Color
    let symbol:String
    let action:()->Void
    @State private var hovered=false
    @Environment(\.colorScheme) var scheme
    var body:some View {
        Button(action:action){
            VStack(alignment:.leading,spacing:10){
                HStack(spacing:12){
                    ZStack{
                        RoundedRectangle(cornerRadius:13,style:.continuous).fill(color.opacity(scheme == .light ? 0.11:0.22))
                        Image(systemName:symbol).font(.system(size:25,weight:.medium)).foregroundStyle(color)
                    }.frame(width:50,height:50)
                    VStack(alignment:.leading,spacing:3){
                        Text(title).font(.system(size:21,weight:.semibold,design:.rounded))
                        Text(subtitle).font(.headline).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Image(systemName:"arrow.up.right").font(.system(size:15,weight:.semibold))
                        .foregroundStyle(hovered ? color:Color.secondary.opacity(0.7))
                }
                Spacer(minLength:0)
                Text(detail).font(.system(size:13)).lineSpacing(4).foregroundStyle(.secondary)
                    .fixedSize(horizontal:false,vertical:true).multilineTextAlignment(.leading)
            }.padding(18).frame(maxWidth:.infinity,minHeight:136,maxHeight:197,alignment:.topLeading)
                .background(.background,in:RoundedRectangle(cornerRadius:17,style:.continuous))
                .overlay(RoundedRectangle(cornerRadius:17,style:.continuous).stroke(hovered ? color.opacity(0.8):Color.primary.opacity(0.09),lineWidth:hovered ? 1.6:1))
                .shadow(color:.black.opacity(hovered ? 0.07:0.025),radius:hovered ? 9:4,y:3)
                .contentShape(RoundedRectangle(cornerRadius:17,style:.continuous))
        }.buttonStyle(.plain).onHover{hovered=$0}.animation(.easeInOut(duration:0.15),value:hovered)
            .accessibilityIdentifier("workspace-"+id).accessibilityLabel(title+" · "+subtitle)
    }
}
