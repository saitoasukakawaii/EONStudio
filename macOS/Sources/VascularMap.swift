import SwiftUI

/// Orthographic LPS projection, with a single physical scale for both axes.
struct VascularProjection {
    let points:[CGPoint]
    let scale:CGFloat
    let axes:(Int,Int)
    init(_ rows:[SJ],axis:Int,size:CGSize){
        let (col,row)=VolumeStack.axes(axis)
        let xyz=rows.map{$0["point"].numbers}
        let xs=xyz.map{$0[col]},ys=xyz.map{$0[row]}
        let left=xs.min() ?? 0,right=xs.max() ?? 0,bottom=ys.min() ?? 0,top=ys.max() ?? 0
        let scale=max(0,min((size.width-56)/max(0.001,right-left),(size.height-50)/max(0.001,top-bottom)))
        self.scale=scale;self.axes=(col,row)
        let midX=0.5*(left+right),midY=0.5*(top+bottom)
        points=zip(xs,ys).map{x,y in
            CGPoint(x:size.width*0.5+(x-midX)*scale,y:size.height*0.5-(y-midY)*scale)
        }
    }
    func translated(_ point:[Double],by delta:CGSize)->[Double]{
        guard scale>0,point.count==3 else{return point}
        var target=point
        target[axes.0]+=delta.width/scale
        target[axes.1]-=delta.height/scale
        return target
    }
    func closest(_ p:CGPoint)->Int?{
        let distances=points.map{hypot(p.x-$0.x,p.y-$0.y)}
        guard let i=distances.indices.min(by:{distances[$0]<distances[$1]}),distances[i]<20 else{return nil}
        return i
    }
}

struct VascularMap:View{
    let study:VascularStudy
    @Binding var draft:VascularDraft
    var moveCenter:([Double])->Void
    @State private var shiftMode=false
    @GestureState private var shift:DragGesture.Value?
    @State private var axis=1
    @State private var list=false
    private var branch:Int{study.branchIndex(draft.section)}
    var body:some View{
        VStack(alignment:.leading,spacing:10){
            StudioSectionTitle("中心线","\(study.branches.count) 条支路 · \(study.raw["cycles"].int) 个回路")
            Picker("定位方式",selection:$list) {
                Text("投影").tag(false)
                Text("支路列表").tag(true)
            }.labelsHidden().pickerStyle(.segmented)
            if list{
                branchList
            }else{
                chart.frame(minHeight:108)
                HStack{
                    Text("LPS").foregroundStyle(.secondary).font(.caption)
                    Picker("投影",selection:$axis){
                        ForEach([2,1,0],id:\.self){i in Text(VolumeStack.planeNames[i]).tag(i)}
                    }.labelsHidden().pickerStyle(.segmented)
                }.controlSize(.small)
                Toggle("拖动中心线",isOn:$shiftMode)
                    .controlSize(.small).disabled(!draft.edits.isEmpty)
                    .help("先选择支路内部截面，再拖动高亮点。投影的另一方向保持不变。轮廓修改后不可移动。")
                    .onChange(of:draft.edits.isEmpty){if !draft.edits.isEmpty{shiftMode=false}}
            }
            Divider()
            selection
            if study.clipped.count>0 {
                Button("定位触边截面 · \(study.clipped.count)"){draft.cycle(study.clipped)}
                    .help("沿部分方向未能在视野内找到边界。逐一检查后再生成模型。")
            }
            if !draft.edits.isEmpty {
                Button("查看修改 · \(draft.edits.count)"){draft.cycle(draft.edits.keys.sorted())}
            }
        }.padding(15).background(.bar)
    }
    private var selection:some View{
        let selected=study.branches[branch]
        return VStack(alignment:.leading,spacing:6){
            Picker("当前支路",selection:Binding(get:{branch},set:{select($0)})){
                ForEach(study.branches.indices,id:\.self){index in
                    Text(name(study.branches[index])).tag(index)
                }
            }.labelsHidden()
            Text(detail(selected)).font(.callout.monospacedDigit()).foregroundStyle(.secondary)
        }
    }
    private func name(_ item:SJ)->String{
        "B\(item["id"].int)   ·   N\(item["start"].int) – N\(item["end"].int)"
    }
    private func detail(_ item:SJ)->String{
        "\(studioFormat(item["length"].value,4)) mm   ·   \(item["sections"].items.count) 个截面"
    }
    private func select(_ index:Int){
        guard study.branches.indices.contains(index) else{return}
        let list=study.branches[index]["sections"].items
        draft.section=list[list.count/2]["id"].int
    }
    private var branchList:some View{
        ScrollViewReader{reader in
            ScrollView{
                LazyVStack(spacing:3){
                    ForEach(study.branches.indices,id:\.self){i in
                        let item=study.branches[i]
                        Button{select(i)}label:{
                            VStack(alignment:.leading,spacing:4){
                                Text(name(item)).font(.body.weight(.medium))
                                Text(detail(item)).foregroundStyle(.secondary).font(.caption)
                            }.padding(8).frame(maxWidth:.infinity,alignment:.leading)
                                .background(i==branch ? Color.accentColor.opacity(0.16):.clear,in:RoundedRectangle(cornerRadius:7))
                                .contentShape(Rectangle())
                        }.buttonStyle(.plain).id(i)
                    }
                }
            }.onAppear{reader.scrollTo(branch,anchor:.center)}
                .onChange(of:branch){reader.scrollTo(branch,anchor:.center)}
        }
    }
    private var chart:some View{
        GeometryReader{proxy in
            let view=VascularProjection(study.rows,axis:axis,size:proxy.size)
            Canvas{context,size in
                let points=view.points
                for line in study.branches {
                    let sections=line["sections"].items
                    let selected=line["id"].int==branch+1
                    for (a,b) in zip(sections,sections.dropFirst()){
                        var path=Path()
                        path.move(to:points[a["id"].int]);path.addLine(to:points[b["id"].int])
                        let color:Color=a["lumen"].int==2 ? .orange:.teal
                        context.stroke(path,with:.color(color.opacity(selected ? 1:0.65)),
                                       style:StrokeStyle(lineWidth:selected ? 5:2.5,lineCap:.round))
                    }
                }
                for row in study.rows {
                    let point=points[row["id"].int]
                    let dot=Path(ellipseIn:CGRect(x:point.x-1.6,y:point.y-1.6,width:3.2,height:3.2))
                    context.fill(dot,with:.color(draft.edits[row["id"].int]==nil ? .primary.opacity(0.45):.yellow))
                }
                for n in study.outlets {
                    let pos=points[study.endSection(n)["id"].int]
                    let color:Color=n==draft.inlet ? .blue:(draft.blind.contains(n) ? .orange:.teal)
                    context.fill(Path(ellipseIn:CGRect(x:pos.x-5,y:pos.y-5,width:10,height:10)),with:.color(color))
                    let label=Text("N\(n)").font(.system(size:11,weight:.bold)).foregroundColor(color)
                    let dy:CGFloat=pos.y>size.height/2 ? 13:-13
                    context.draw(label,at:CGPoint(x:pos.x,y:pos.y+dy))
                }
                var selected=points[draft.section]
                if shiftMode,draft.canMove,let shift,view.closest(shift.startLocation)==draft.section{
                    let target=CGPoint(x:selected.x+shift.translation.width,y:selected.y+shift.translation.height)
                    var path=Path()
                    path.move(to:selected);path.addLine(to:target)
                    context.stroke(path,with:.color(.pink),style:StrokeStyle(lineWidth:2,dash:[4,3]))
                    selected=target
                }
                let marker=Path(ellipseIn:CGRect(x:selected.x-7,y:selected.y-7,width:14,height:14))
                context.stroke(marker,with:.color(.primary),lineWidth:3.6)
                context.stroke(marker,with:.color(Color(nsColor:.controlBackgroundColor)),lineWidth:1.6)
            }.contentShape(Rectangle())
                .gesture(DragGesture(minimumDistance:0)
                    .updating($shift){value,state,_ in state=value}
                    .onEnded{value in
                        guard let n=view.closest(value.startLocation) else{return}
                        if shiftMode,draft.canMove,draft.section==n,
                           hypot(value.translation.width,value.translation.height)>=3{
                            moveCenter(view.translated(draft.row["point"].numbers,by:value.translation))
                        }else{draft.section=n}
                    })
                .accessibilityLabel("中心线投影，点选支路或下方列表定位截面")
        }.background(.background,in:RoundedRectangle(cornerRadius:10))
            .help("点选投影上的中心线跳转到对应截面。重叠部分可换投影或选用支路列表。")
    }
}
