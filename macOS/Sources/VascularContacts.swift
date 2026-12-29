import SwiftUI

private struct ContactFrame:Sendable {
    let plain,overlay:PixelImage
    let marker:CGPoint
    let size:CGSize
    init(_ study:VascularStudy,_ row:SJ,_ axis:Int,_ offset:Int)throws{
        (plain,marker,size)=try study.contactSlice(row,axis:axis,offset:offset,overlay:false)
        overlay=try study.contactSlice(row,axis:axis,offset:offset,overlay:true).0
    }
}

struct VascularContacts:View{
    let study:VascularStudy
    @Binding var draft:VascularDraft
    @Environment(\.dismiss) private var dismiss
    @State private var axis=1
    @State private var offset=0
    @State private var index:Int
    @State private var frame:ContactFrame?
    @State private var problem:String?
    @State private var loaded=""
    init(_ study:VascularStudy,draft:Binding<VascularDraft>,initial:Int) {
        self.study=study;_draft=draft
        _index=State(initialValue:min(max(initial-1,0),max(study.contacts.count-1,0)))
    }
    private var row:SJ {study.contacts[index]}
    private var approved:Bool {draft.approved.contains(index+1)}
    private var layer:Int {Int(floor(study.index(row["point"])[axis]+0.5))}
    private var key:String {"\(index)-\(axis)-\(offset)"}
    private var current:Bool {loaded==key}
    private var selectedLayer:Int {min(max(0,layer+offset),study.shape[axis]-1)}
    var body:some View{
        VStack(alignment:.leading,spacing:13){
            HStack{
                Label("接触候选复核",systemImage:"scope").font(.title2.bold())
                Spacer()
                Text(draft.pending.isEmpty ? "已全部复核":"还有 \(draft.pending.count) 处待复核")
                    .foregroundStyle(.secondary)
                Button("完成"){dismiss()}.keyboardShortcut(.cancelAction)
            }
            HStack{
                Picker("候选",selection:$index){
                    ForEach(study.contacts.indices,id:\.self){i in
                        let done=draft.approved.contains(i+1)
                        Text("C\(i+1) · B\(study.contacts[i]["branch"].int)"+(done ? "   ✓":"")).tag(i)
                    }
                }.frame(width:177)
                Text("接触面积 \(studioFormat(row["area"].value,5)) mm²").monospacedDigit()
                Spacer()
                Picker("切片平面",selection:$axis) {
                    ForEach([2,1,0],id:\.self){i in Text(VolumeStack.planeNames[i]).tag(i)}
                }.labelsHidden().pickerStyle(.segmented).frame(width:165)
            }
            HStack(spacing:10){
                layerView("原灰度",overlay:false)
                layerView("标签叠加",overlay:true)
            }.frame(minHeight:255,maxHeight:.infinity)
            HStack{
                Text("第 \(selectedLayer+1) / \(study.shape[axis]) 层").monospacedDigit()
                Slider(value:Binding(get:{Double(selectedLayer)},set:{offset=Int($0.rounded())-layer}),
                       in:0...Double(max(1,study.shape[axis]-1)),step:1)
                    .disabled(study.shape[axis]==1).accessibilityLabel("查看相邻切片")
                Stepper("相邻层",value:$offset,in:(-layer)...(study.shape[axis]-1-layer)).labelsHidden()
                Button("回到候选层"){offset=0}.disabled(offset==0)
            }.controlSize(.small)
            Text("LPS  "+row["point"].numbers.map{studioFormat(abs($0)<1e-9 ? 0:$0,5)}.joined(separator:" , ")+"  mm    ·    青色为真腔，橙色为假腔")
                .font(.callout.monospacedDigit()).foregroundStyle(.secondary).textSelection(.enabled)
            if let problem{StudioNotice(text:problem,warning:true)}
            Text("黄色准星标记两腔标签的接触位置。请对照灰度检查相邻层。确认后模型会保留此连接，无法判断时请返回调整分割。")
                .foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            Divider()
            HStack{
                Button("定位对应截面"){
                    draft.section=study.nearest(row);dismiss()
                }
                Spacer()
                if approved {
                    Button("撤销确认"){draft.approve(index+1,false)}
                    if let next=draft.pending.first{
                        Button("下一处待复核"){index=next-1}.buttonStyle(.borderedProminent)
                    }
                }else{
                    Button(draft.pending.count>1 ? "确认并查看下一处":"确认此处连接"){
                        draft.approve(index+1,true)
                        if let next=draft.pending.first{index=next-1}else{dismiss()}
                    }.buttonStyle(.borderedProminent).disabled(!current || frame==nil || offset != 0)
                        .help("查看相邻层后，请先回到候选层再确认")
                }
            }
        }.padding(21).frame(minWidth:702,idealWidth:802,minHeight:526,idealHeight:586)
            .onChange(of:axis){offset=0}
            .onChange(of:index){offset=0}
            .task(id:key){
                let plane=axis,delta=offset,source=study,item=row,token=key
                problem=nil
                do{
                    let result=try await Task.detached(priority:.userInitiated){
                        try ContactFrame(source,item,plane,delta)
                    }.value
                    guard !Task.isCancelled else{return}
                    frame=result;loaded=token
                }catch{if !Task.isCancelled {frame=nil;problem=error.localizedDescription}}
            }
    }
    private func layerView(_ label:String,overlay:Bool)->some View{
        ZStack(alignment:.topLeading){
            Color(white:0.075)
            if current,let frame,let image=try? (overlay ? frame.overlay:frame.plain).image(){
                GeometryReader{proxy in
                    let factor=min(proxy.size.width/frame.size.width,proxy.size.height/frame.size.height)
                    let w=factor*frame.size.width,h=factor*frame.size.height
                    Image(decorative:image,scale:1).resizable().interpolation(overlay ? .none:.high)
                        .frame(width:w,height:h)
                        .overlay(alignment:.topLeading){
                            Image(systemName:"scope").font(.system(size:26,weight:.medium))
                                .foregroundStyle(.yellow).shadow(color:.black,radius:1)
                                .position(x:frame.marker.x*w,y:frame.marker.y*h)
                        }.position(x:proxy.size.width/2,y:proxy.size.height/2)
                }
            }else if problem==nil {
                ProgressView().frame(maxWidth:.infinity,maxHeight:.infinity)
            }
            Text(label).font(.callout.weight(.medium)).foregroundStyle(.white)
                .padding(.horizontal,8).padding(.vertical,4).background(.black.opacity(0.62),in:Capsule()).padding(10)
        }.clipShape(RoundedRectangle(cornerRadius:9))
    }
}
