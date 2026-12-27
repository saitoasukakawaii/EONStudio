import SwiftUI
import AppKit

struct FieldData:Sendable {
    let x:[Double],times:[Double],values:[[Double]]
    let segments:[SJ],unit:String,units:[String]
    let low:Double,high:Double,index:Int
    let first:Int,end:Int
    let network:Data
    let offsets:[Int]
    var periodic:Bool
    var raster:CGImage?
    init(_ raw:SJ)throws {
        segments=raw["segments"].items;index=raw["index"].int
        x=raw["x"].numbers;times=raw["times"].numbers;values=raw["values"].items.map(\.numbers)
        units=raw["units"].items.map(\.text);unit=raw["unit"].text
        low=raw["range"]["low"].value;high=raw["range"]["high"].value
        first=raw["first"].int;end=raw["end"].int;periodic=raw["periodic"].flag
        var shift=[Int](),size=0
        for vessel in segments {
            shift.append(size)
            size += vessel["count"].int*(end-first)
        }
        offsets=shift
        guard let data=Data(base64Encoded:raw["network"].text),data.count==size*4,
              !x.isEmpty,!times.isEmpty,times.count==values.count,segments.indices.contains(index),
              values.allSatisfy({$0.count==raw["x"].items.count}) else{throw StudioFailure("沿程场数据不完整")}
        network=data
        var pixels=[UInt8]();pixels.reserveCapacity(4*x.count*times.count)
        for row in values.reversed() {
            for v in row {
                let rgb=Self.rgb(v,low,high)
                pixels.append(rgb.0);pixels.append(rgb.1);pixels.append(rgb.2);pixels.append(255)
            }
        }
        if let provider=CGDataProvider(data:Data(pixels) as CFData) {
            raster=CGImage(width:x.count,height:times.count,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:x.count*4,
                space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGBitmapInfo(rawValue:CGImageAlphaInfo.noneSkipLast.rawValue),
                provider:provider,decode:nil,shouldInterpolate:false,intent:.defaultIntent)
        }
    }
    static let ramp:[(Double,Double,Double)]=[(34,58,138),(16,134,192),(12,176,164),(178,211,105),(250,184,64),(214,66,53)]
    static func rgb(_ v:Double,_ low:Double,_ high:Double)->(UInt8,UInt8,UInt8) {
        let t=high>low ? max(0,min(1,(v-low)/(high-low))):0.5
        let u=t.isFinite ? t*Double(ramp.count-1):0
        let i=min(ramp.count-2,Int(u)),r=u-Double(i)
        let a=ramp[i],b=ramp[i+1]
        return (UInt8(a.0+(b.0-a.0)*r),UInt8(a.1+(b.1-a.1)*r),UInt8(a.2+(b.2-a.2)*r))
    }
    func color(_ i:Int,_ frame:Int,_ cell:Int)->Color {
        let n=segments[i]["count"].int
        guard frame>=first && frame<end && cell>=0 && cell<n && segments[i]["units"].items.contains(.string(unit)) else{return .gray}
        let offset=(offsets[i]+n*(frame-first)+cell)*4
        let v=network.withUnsafeBytes{$0.loadUnaligned(fromByteOffset:offset,as:Float.self)}
        let c=Self.rgb(Double(v),low,high)
        return Color(red:Double(c.0)/255,green:Double(c.1)/255,blue:Double(c.2)/255)
    }
}

struct FieldMap:View {
    let data:FieldData
    let frame:Int,cell:Int
    var network=false
    let measure:SignalUnits
    var pick:((Int,Int,Int)->Void)?
    private var maxColumn:Int {1+(data.segments.map{$0["column"].int}.max() ?? 0)}
    private var maxLane:Int {1+(data.segments.map{$0["lane"].int}.max() ?? 0)}
    private var units:(label:String,factor:Double) {measure.conversion(data.unit)}
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            HStack {
                Text(data.segments[data.index]["label"].text).font(.headline)
                Spacer()
                Text("t = \(studioFormat(data.times[frame])) s ·  x = \(studioFormat(data.x[cell]*1000)) mm")
                Text(studioFormat(data.values[frame][cell]*units.factor)+" "+units.label).fontWeight(.semibold)
            }.monospacedDigit()
            if network {networkGraph}else{heatMap}
            HStack{
                Text(studioFormat(data.low*units.factor))
                LinearGradient(colors:FieldData.ramp.map{Color(red:$0.0/255,green:$0.1/255,blue:$0.2/255)},startPoint:.leading,endPoint:.trailing)
                    .frame(height:10).clipShape(Capsule())
                Text(studioFormat(data.high*units.factor)+" "+units.label)
            }.font(.caption.monospacedDigit())
        }.padding(14).background(Color(nsColor:.controlBackgroundColor))
    }
    @ViewBuilder private var heatMap:some View {
        HStack(alignment:.center,spacing:10) {
            VStack{Text(studioFormat(data.times.last ?? 0));Spacer();Text("t (s)");Spacer();Text(studioFormat(data.times.first ?? 0))}.font(.caption)
            VStack(spacing:4) {
                GeometryReader{area in
                    let size=area.size
                    if let raster=data.raster {
                        Image(decorative:raster,scale:1).resizable().interpolation(.none).frame(width:size.width,height:size.height)
                            .overlay {
                                Canvas { ctx,_ in
                                    let x=(Double(cell)+0.5)/Double(data.x.count)*size.width
                                    let y=size.height-(Double(frame)+0.5)/Double(data.times.count)*size.height
                                    var p=Path()
                                    p.move(to:.init(x:x,y:0));p.addLine(to:.init(x:x,y:size.height))
                                    p.move(to:.init(x:0,y:y));p.addLine(to:.init(x:size.width,y:y))
                                    ctx.stroke(p,with:.color(.black.opacity(0.35)),lineWidth:3)
                                    ctx.stroke(p,with:.color(.white),lineWidth:1)
                                }
                            }.gesture(DragGesture(minimumDistance:0).onChanged{g in
                                let col=Int(g.location.x/max(1,size.width)*Double(data.x.count))
                                let row=Int((1-g.location.y/max(1,size.height))*Double(data.times.count))
                                pick?(data.index,max(0,min(col,data.x.count-1)),max(0,min(row,data.times.count-1)))
                            })
                    }
                }
                HStack{Text("0");Spacer();Text("沿程位置 (mm)");Spacer();Text(studioFormat(data.segments[data.index]["length"].value*1000))}.font(.caption)
            }
        }
    }
    private func segment(_ index:Int,_ size:CGSize)->CGRect {
        let w=size.width/Double(maxColumn),h=size.height/Double(maxLane),part=data.segments[index]
        return CGRect(x:(Double(part["column"].int)+0.12)*w,y:(Double(part["lane"].int)+0.5)*h-6,width:0.76*w,height:12)
    }
    private var networkGraph:some View {
        GeometryReader{area in
            Canvas{ctx,size in
                for (i,vessel) in data.segments.enumerated(){
                    let r=segment(i,size),count=vessel["count"].int
                    for (j,next) in data.segments.enumerated() where vessel["domain"]==next["domain"] && vessel["end"]==next["start"] {
                        let dest=segment(j,size)
                        var path=Path();path.move(to:.init(x:r.maxX,y:r.midY))
                        path.addCurve(to:.init(x:dest.minX,y:dest.midY),control1:.init(x:r.maxX+18,y:r.midY),control2:.init(x:dest.minX-18,y:dest.midY))
                        ctx.stroke(path,with:.color(.secondary.opacity(0.6)),lineWidth:2)
                    }
                    for j in 0..<count {
                        let width=r.width/Double(count)
                        let box=CGRect(x:r.minX+Double(j)*width,y:r.minY,width:width+0.3,height:r.height)
                        ctx.fill(Path(box),with:.color(data.color(i,frame,j)))
                    }
                    if i==data.index {
                        let cx=r.minX+r.width*(Double(cell)+0.5)/Double(count)
                        ctx.stroke(Path(r.insetBy(dx:-2,dy:-3)),with:.color(.primary),lineWidth:1)
                        ctx.fill(Path(CGRect(x:cx-1,y:r.minY-4,width:2,height:20)),with:.color(.primary))
                    }
                    if size.height/Double(maxLane)>41 && r.width>60 {
                        let label="\(vessel["start"].int) · \(vessel["name"].text) · \(vessel["end"].int)"
                        ctx.draw(Text(String(label.prefix(max(5,Int(r.width/6))))).font(.caption),at:CGPoint(x:r.midX,y:r.minY-13))
                    }
                }
            }.contentShape(Rectangle())
                .gesture(SpatialTapGesture().onEnded{event in
                    for (i,vessel) in data.segments.enumerated() {
                        let rect=segment(i,area.size)
                        if rect.insetBy(dx:0,dy:-7).contains(event.location) {
                            let col=Int((event.location.x-rect.minX)/max(1,rect.width)*Double(vessel["count"].int))
                            pick?(i,min(vessel["count"].int-1,max(0,col)),frame);break
                        }
                    }
                })
        }
    }
}
