import AppKit
import SwiftUI

/// One geometry pass produces the same paths for AppKit, PDF, SVG and raster export.
struct PlotDrawing {
    enum Item {
        case box(CGRect,String)
        case path([CGPoint],String,Double,[CGFloat])
        case dots([CGPoint],Double,String)
        case label(String,CGPoint,Double,String,Double,Bool)
        case clip(CGRect)
        case restore
    }
    var marks=[Item]()
    let spec:PlotSpec
    let size:CGSize
    let data:PlotBounds
    let plot:CGRect
    private(set) var legend=CGRect.zero
    let fontSize:Double
    let ratio:Double

    init(_ spec:PlotSpec,size:CGSize,export:Bool=false) {
        self.spec=spec;self.size=size;data=spec.extent
        let k=export ? max(0.75,min(size.width/800,size.height/480)):1.0
        ratio=k
        let font=spec.fontSize*k
        fontSize=font
        let left=min(size.width*0.23,max(57*k,6.5*font))
        let top=spec.title.isEmpty ? font*2.3:font*4.1
        let foot=font*3.9
        plot=CGRect(x:left,y:top,width:max(1,size.width-left-2.2*font),height:max(1,size.height-top-foot))
        draw(export:export)
    }
    func position(_ x:Double,_ y:Double)->CGPoint {
        CGPoint(x:plot.minX+(x-data.left)/data.dx*plot.width,y:plot.maxY-(y-data.bottom)/data.dy*plot.height)
    }
    func coordinates(_ p:CGPoint)->CGPoint {
        CGPoint(x:data.left+data.dx*(p.x-plot.minX)/plot.width,y:data.top-data.dy*(p.y-plot.minY)/plot.height)
    }
    static func ticks(_ a:Double,_ b:Double,_ count:Int)->[Double] {
        let raw=(b-a)/Double(max(2,count))
        guard raw.isFinite,raw>0 else {return []}
        let p=pow(10.0,floor(log10(raw)))
        guard p>0 else {return []}
        let step=([1.0,2,2.5,5,10].first{$0*p>=raw} ?? 10)*p
        let first=ceil(a/step)*step
        var result=[Double]()
        for i in 0..<32 {
            let value=first+Double(i)*step
            if value>b+step*1e-9 {break}
            result.append(abs(value)<step*1e-10 ? 0.0:value)
        }
        return result
    }
    private mutating func text(_ s:String,_ x:Double,_ y:Double,_ anchor:Double=0,_ size:Double=1,_ bold:Bool=false,_ color:String?=nil) {
        guard !s.isEmpty else{return}
        marks.append(.label(s,CGPoint(x:x,y:y),fontSize*size,color ?? spec.ink,anchor,bold))
    }
    private mutating func line(_ a:CGPoint,_ b:CGPoint,_ color:String,_ width:Double=1,_ dash:[CGFloat]=[]) {
        marks.append(.path([a,b],color,width*ratio,dash.map{$0*ratio}))
    }
    private mutating func draw(export:Bool) {
        marks.append(.box(CGRect(origin:.zero,size:size),spec.paper))
        guard size.width>120,size.height>80,data.valid else{return}
        let f=fontSize,ink=spec.ink
        let grid=NSColor(studio:spec.paper).blended(withFraction:0.125,of:NSColor(studio:ink))?.studioHex ?? "#E0E6EF"
        let ticksX=spec.xTicks.isEmpty ? Self.ticks(data.left,data.right,Int(plot.width/(f*5.6))):spec.xTicks
        let ticksY=spec.yTicks.isEmpty ? Self.ticks(data.bottom,data.top,Int(plot.height/(f*2.8))):spec.yTicks
        for x in ticksX where x>=data.left && x<=data.right {
            let pixel=position(x,data.bottom).x
            if spec.grid {line(.init(x:pixel,y:plot.minY),.init(x:pixel,y:plot.maxY),grid,0.8)}
            line(.init(x:pixel,y:plot.maxY),.init(x:pixel,y:plot.maxY+4*ratio),ink,0.9)
            text(studioFormat(x,5),pixel,plot.maxY+f*1.05,0.5,0.92)
        }
        for y in ticksY where y>=data.bottom && y<=data.top {
            let pixel=position(data.left,y).y
            if spec.grid {line(.init(x:plot.minX,y:pixel),.init(x:plot.maxX,y:pixel),grid,0.8)}
            line(.init(x:plot.minX-4*ratio,y:pixel),.init(x:plot.minX,y:pixel),ink,0.9)
            text(studioFormat(y,5),plot.minX-8*ratio,pixel,1,0.9)
        }
        line(.init(x:plot.minX,y:plot.minY),.init(x:plot.minX,y:plot.maxY),ink)
        line(.init(x:plot.minX,y:plot.maxY),.init(x:plot.maxX,y:plot.maxY),ink)
        text(spec.title,size.width/2,1.25*f,0.5,1.23,true)
        text(spec.yTitle,plot.minX,plot.minY-f*1.22,0,1.0,true)
        text(spec.xTitle,plot.midX,size.height-f*1.07,0.5,1.0,true)
        marks.append(.clip(plot.insetBy(dx:-1,dy:-1)))
        for series in spec.lines where series.visible {
            let digits=export ? Array(series.x.indices):series.reduced()
            let points=digits.compactMap{index -> CGPoint? in
                let p=position(series.x[index],series.y[index])
                return p.x.isFinite && p.y.isFinite ? p:nil
            }
            if series.width>0 {
                var path=points
                if series.hold && points.count>1 {
                    path=[points[0]]
                    for index in 1..<points.count {
                        path.append(CGPoint(x:points[index].x,y:points[index-1].y))
                        path.append(points[index])
                    }
                }
                marks.append(.path(path,series.color,series.width*ratio,series.dash.map{$0*ratio}))
            }
            if series.marker>0 {marks.append(.dots(points,series.marker*ratio,series.color))}
        }
        for note in spec.notes {
            let p=position(note.x,note.y)
            if note.vertical {line(.init(x:p.x,y:plot.minY),.init(x:p.x,y:plot.maxY),note.color,1.4,[6,4])}
            text(note.label,p.x+4*ratio,note.vertical ? plot.minY+f:p.y,0,1,true,note.color)
        }
        marks.append(.restore)
        let visible=spec.lines.filter(\.visible)
        if spec.legend && !visible.isEmpty {
            let h=Double(visible.count)*f*1.55+f*0.6
            let w=min(plot.width,max(76*ratio,Double(visible.map{$0.name.count}.max() ?? 0)*f*0.75+3.6*f))
            legend=CGRect(x:plot.minX+(plot.width-w)*spec.legendX,y:plot.minY+(plot.height-h)*spec.legendY,width:w,height:h)
            marks.append(.box(legend,spec.paper))
            for (i,curve) in visible.enumerated(){
                let y=legend.minY+f*(1.1+1.55*Double(i))
                line(.init(x:legend.minX+7*ratio,y:y),.init(x:legend.minX+2.1*f,y:y),curve.color,max(1,curve.width),curve.dash)
                text(curve.name,legend.minX+2.55*f,y,0,0.94)
            }
        }
    }
    @MainActor func render() {
        guard let cg=NSGraphicsContext.current?.cgContext else{return}
        cg.saveGState();defer{cg.restoreGState()}
        cg.setLineJoin(.round);cg.setLineCap(.round)
        for item in marks {
            switch item {
            case let .box(rect,fill):
                cg.setFillColor(NSColor(studio:fill).cgColor);cg.fill(rect)
            case let .path(points,color,width,dash):
                guard !points.isEmpty else{continue}
                cg.setStrokeColor(NSColor(studio:color).cgColor);cg.setLineWidth(width)
                cg.setLineDash(phase:0,lengths:dash)
                cg.beginPath();cg.addLines(between:points);cg.strokePath()
            case let .dots(points,radius,color):
                cg.setFillColor(NSColor(studio:color).cgColor)
                for p in points {cg.fillEllipse(in:CGRect(x:p.x-radius,y:p.y-radius,width:2*radius,height:2*radius))}
            case let .label(s,p,pt,color,alignment,bold):
                let font=NSFont(name:spec.font,size:pt) ?? .systemFont(ofSize:pt)
                let body=StudioMath.label(s,font:bold ? NSFontManager.shared.convert(font,toHaveTrait:.boldFontMask):font,color:NSColor(studio:color))
                let area=body.size()
                body.draw(at:CGPoint(x:p.x-area.width*alignment,y:p.y-area.height/2))
            case .clip(let rect):cg.saveGState();cg.clip(to:rect)
            case .restore:cg.restoreGState()
            }
        }
    }
}
extension NSColor {
    var studioHex:String {
        let c=usingColorSpace(.sRGB) ?? .black
        return String(format:"#%02X%02X%02X",Int(c.redComponent*255),Int(c.greenComponent*255),Int(c.blueComponent*255))
    }
}
