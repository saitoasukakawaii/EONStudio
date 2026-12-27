import SwiftUI

struct TreeBoard:View {
    let graph:ArteryGraph
    var scale:Double
    @Binding var target:String?
    let select:(String)->Void
    let move:(String,CGPoint)->Void
    let wire:(String,String,String?,String?)->Void
    @State private var moving=""
    @State private var delta=CGSize.zero
    @State private var link:CGPoint?
    @State private var cursor:CGPoint?
    private let w=164.0,h=56.0

    private func origin(_ name:String)->CGPoint {
        let p=graph.positions[name] ?? .zero
        let adjustment=name==moving ? delta:.zero
        return CGPoint(x:max(22,p.x+adjustment.width),y:max(22,p.y+adjustment.height))
    }
    private func end(_ name:String,_ side:String)->CGPoint {
        let p=origin(name)
        return CGPoint(x:p.x+(side=="tn" ? w:0),y:p.y+h/2)
    }
    private func destination(_ location:CGPoint)->(String,String)? {
        for entry in graph.branches {
            let id=entry["label"].text
            for key in ["sn","tn"] {
                let p=end(id,key)
                if hypot(location.x-p.x*scale,location.y-p.y*scale)<=max(10,12*scale){return (id,key)}
            }
        }
        return nil
    }
    var body:some View {
        let width=(graph.positions.values.map(\.x).max() ?? 0)+w+44
        let height=(graph.positions.values.map(\.y).max() ?? 0)+h+44
        GeometryReader{geo in
            ScrollViewReader{proxy in
                ScrollView([.horizontal,.vertical]) {
                    ZStack(alignment:.topLeading) {
                        connections
                        ForEach(graph.branches.indices,id:\.self) {i in
                            let vessel=graph.branches[i],name=vessel["label"].text
                            let point=origin(name)
                            tile(vessel).frame(width:w,height:h).scaleEffect(scale)
                                .position(x:(point.x+w/2)*scale,y:(point.y+h/2)*scale)
                                .id(name)
                            ForEach(["sn","tn"],id:\.self){side in
                                let port=end(name,side)
                                Circle().fill(Color(nsColor:.controlBackgroundColor)).overlay(Circle().stroke(.teal,lineWidth:2))
                                    .frame(width:max(9,12*scale),height:max(9,12*scale))
                                    .contentShape(Rectangle().inset(by:-4))
                                    .position(x:port.x*scale,y:port.y*scale)
                                    .gesture(endpointGesture(name,side))
                                    .help("n\(vessel[side].int)")
                            }
                        }
                    }.frame(width:max(geo.size.width,width*scale),height:max(geo.size.height,height*scale),alignment:.topLeading)
                        .coordinateSpace(name:"artery-board")
                }.onChange(of:target){_,name in
                    if let name{proxy.scrollTo(name,anchor:.center);target=nil}
                }.onAppear{proxy.scrollTo(graph.selected,anchor:.center)}
            }
        }.background(Color(nsColor:.controlBackgroundColor).overlay(Color.accentColor.opacity(0.038)))
    }
    private var connections:some View {
        Canvas {ctx,_ in
            func connect(_ a:CGPoint,_ b:CGPoint,_ color:Color) {
                var path=Path();path.move(to:a)
                let offset=max(24*scale,abs(b.x-a.x)*0.46)
                path.addCurve(to:b,control1:CGPoint(x:a.x+offset,y:a.y),control2:CGPoint(x:b.x-offset,y:b.y))
                ctx.stroke(path,with:.color(color),lineWidth:max(1.4,2.2*scale))
            }
            let groups=Dictionary(grouping:graph.branches,by:{$0["sn"].int})
            for left in graph.branches {
                for right in groups[left["tn"].int] ?? [] {
                    let a=end(left["label"].text,"tn"),b=end(right["label"].text,"sn")
                    connect(CGPoint(x:a.x*scale,y:a.y*scale),CGPoint(x:b.x*scale,y:b.y*scale),.secondary.opacity(0.52))
                }
            }
            if let link,let cursor {connect(link,cursor,.accentColor)}
        }.allowsHitTesting(false)
    }
    private func tile(_ vessel:SJ)->some View {
        let id=vessel["label"].text
        let chosen=id==graph.selected,vein=vessel["vesselType"].text=="vein"
        return VStack(spacing:4){
            Text(id).font(.system(size:13,weight:.semibold)).lineLimit(1).truncationMode(.middle)
            Text("n\(vessel["sn"].text) → n\(vessel["tn"].text) · M \(vessel["M"].text)")
                .font(.caption.monospaced()).foregroundStyle(.secondary)
        }.frame(width:w,height:h)
            .background(Color(nsColor:.controlBackgroundColor),in:RoundedRectangle(cornerRadius:10))
            .overlay(RoundedRectangle(cornerRadius:10).stroke(chosen ? Color.accentColor:(vein ? Color.blue:Color.red).opacity(0.5),lineWidth:chosen ? 2.6:1.1))
            .contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance:0,coordinateSpace:.named("artery-board"))
                .onChanged{value in
                    if moving != id {moving=id;select(id)}
                    delta=CGSize(width:value.translation.width/scale,height:value.translation.height/scale)
                }.onEnded{_ in
                    let point=origin(id)
                    if hypot(delta.width,delta.height)>2 {move(id,point)}
                    moving="";delta = .zero
                })
    }
    private func endpointGesture(_ id:String,_ side:String)->some Gesture {
        DragGesture(minimumDistance:4,coordinateSpace:.named("artery-board"))
            .onChanged{value in link=value.startLocation;cursor=value.location}
            .onEnded{value in
                let match=destination(value.location);link=nil;cursor=nil
                if match?.0==id && match?.1==side {return}
                wire(id,side,match?.0,match?.1)
            }
    }
}
