import AppKit
import SwiftUI
import ImageIO
import UniformTypeIdentifiers

extension PlotDrawing {
    func svg()->Data {
        func escape(_ raw:String)->String {
            raw.replacingOccurrences(of:"&",with:"&amp;").replacingOccurrences(of:"<",with:"&lt;")
                .replacingOccurrences(of:">",with:"&gt;").replacingOccurrences(of:"\"",with:"&quot;")
        }
        func box(_ r:CGRect)->String {
            "x=\"\(r.minX)\" y=\"\(r.minY)\" width=\"\(r.width)\" height=\"\(r.height)\""
        }
        var s="<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"\(size.width)\" height=\"\(size.height)\" viewBox=\"0 0 \(size.width) \(size.height)\">\n"
        for item in marks {
            switch item {
            case let .box(rect,color):s+="<rect \(box(rect)) fill=\"\(escape(color))\"/>\n"
            case let .path(points,color,width,dash):
                let pattern=dash.isEmpty ? "":" stroke-dasharray=\""+dash.map{String(Double($0))}.joined(separator:" ")+"\""
                s+="<polyline fill=\"none\" stroke=\"\(escape(color))\" stroke-width=\"\(width)\" stroke-linejoin=\"round\" stroke-linecap=\"round\"\(pattern) points=\""
                for p in points {s+="\(p.x),\(p.y) "}
                s+="\"/>\n"
            case let .dots(points,r,color):
                for p in points {s+="<circle cx=\"\(p.x)\" cy=\"\(p.y)\" r=\"\(r)\" fill=\"\(escape(color))\"/>\n"}
            case let .label(text,p,font,color,align,bold):
                let anchor=align==1 ? "end":align==0.5 ? "middle":"start"
                s+="<text x=\"\(p.x)\" y=\"\(p.y)\" dominant-baseline=\"central\" text-anchor=\"\(anchor)\" font-family=\"\(escape(spec.font)), sans-serif\" font-size=\"\(font)\" font-weight=\"\(bold ? 600:400)\" fill=\"\(escape(color))\">"
                for part in StudioMath.parts(text) {
                    if part.level==0 {s+=escape(part.text)}
                    else {s+="<tspan baseline-shift=\"\(part.level>0 ? "super":"sub")\" font-size=\"73%\">\(escape(part.text))</tspan>"}
                }
                s+="</text>\n"
            case .clip(let r):s+="<defs><clipPath id=\"data\"><rect \(box(r))/></clipPath></defs><g clip-path=\"url(#data)\">\n"
            case .restore:s+="</g>\n"
            }
        }
        return Data((s+"</svg>\n").utf8)
    }
    @MainActor func render(to context:CGContext) {
        context.saveGState()
        NSGraphicsContext.saveGraphicsState()
        defer{NSGraphicsContext.restoreGraphicsState();context.restoreGState()}
        context.translateBy(x:0,y:size.height)
        context.scaleBy(x:1,y:-1)
        NSGraphicsContext.current=NSGraphicsContext(cgContext:context,flipped:true)
        render()
    }
    @MainActor func bitmap() throws -> CGImage {
        let width=Int(size.width),height=Int(size.height)
        guard let ctx=CGContext(data:nil,width:width,height:height,bitsPerComponent:8,bytesPerRow:4*width,
                                space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.noneSkipLast.rawValue) else {
            throw StudioFailure("无法创建位图")
        }
        render(to:ctx)
        guard let image=ctx.makeImage() else {throw StudioFailure("图形渲染失败")}
        return image
    }
    @MainActor static func export(_ spec:PlotSpec,width:Int,height:Int,format:String,webP:URL?=nil)throws -> Data {
        guard (320...8192).contains(width),(200...8192).contains(height),width*height<=24_000_000 else {
            throw StudioFailure("宽度须为 320–8192，高度须为 200–8192，最多 2400 万像素")
        }
        let scene=PlotDrawing(spec,size:CGSize(width:width,height:height),export:true)
        if format=="svg" {return scene.svg()}
        let result=NSMutableData()
        if format=="pdf" {
            var page=CGRect(x:0,y:0,width:width,height:height)
            guard let sink=CGDataConsumer(data:result),let ctx=CGContext(consumer:sink,mediaBox:&page,nil) else {throw StudioFailure("无法创建 PDF")}
            ctx.beginPDFPage(nil)
            scene.render(to:ctx)
            ctx.endPDFPage();ctx.closePDF()
        } else {
            let image=try scene.bitmap()
            if format=="webp" {return try encodeWebP(image,library:webP)}
            let types:[String:UTType]=["png":.png,"jpg":.jpeg,"gif":.gif,"tif":.tiff,"bmp":.bmp]
            guard let type=types[format],let sink=CGImageDestinationCreateWithData(result,type.identifier as CFString,1,nil) else {
                throw StudioFailure("无法写入 \(format) 文件")
            }
            CGImageDestinationAddImage(sink,image,[kCGImageDestinationLossyCompressionQuality:0.95] as CFDictionary)
            guard CGImageDestinationFinalize(sink) else {throw StudioFailure("图像编码失败")}
        }
        return result as Data
    }
    private static func encodeWebP(_ image:CGImage,library:URL?) throws -> Data {
        typealias Encode = @convention(c) (UnsafePointer<UInt8>,Int32,Int32,Int32,Float,UnsafeMutablePointer<UnsafeMutablePointer<UInt8>?>)->Int
        typealias Release = @convention(c) (UnsafeMutableRawPointer)->Void
        #if SWIFT_PACKAGE
        let url=library ?? Configuration.developmentApp?.child("Contents/Frameworks/libEONWebP.dylib")
            ?? Bundle.main.privateFrameworksURL?.child("libEONWebP.dylib")
        #else
        let url=library ?? Bundle.main.privateFrameworksURL?.child("libEONWebP.dylib")
        #endif
        guard let url,let lib=dlopen(url.path,RTLD_LOCAL|RTLD_NOW) else {throw StudioFailure("缺少 WebP 编码器")}
        defer{dlclose(lib)}
        guard let fn=dlsym(lib,"WebPEncodeRGB"),let freeFn=dlsym(lib,"WebPFree"),
              let bytes=image.dataProvider?.data,let raw=CFDataGetBytePtr(bytes) else {throw StudioFailure("无法加载 WebP 编码器")}
        let encode=unsafeBitCast(fn,to:Encode.self),release=unsafeBitCast(freeFn,to:Release.self)
        var rgb=Data(count:image.width*image.height*3)
        var output:UnsafeMutablePointer<UInt8>?
        let length=rgb.withUnsafeMutableBytes { buffer -> Int in
            let dest=buffer.bindMemory(to:UInt8.self).baseAddress!
            for row in 0..<image.height {
                let offset=image.bytesPerRow*row
                for x in 0..<image.width {
                    let i=(row*image.width+x)*3,j=offset+x*4
                    dest[i]=raw[j];dest[i+1]=raw[j+1];dest[i+2]=raw[j+2]
                }
            }
            return encode(dest,Int32(image.width),Int32(image.height),Int32(image.width*3),95,&output)
        }
        guard let output,length>0 else {throw StudioFailure("WebP 编码失败")}
        defer{release(output)}
        return Data(bytes:output,count:length)
    }
}

extension PlotDrawing {
    @MainActor static func measurementImage(_ spec:PlotSpec,line:PlotLine,a:Int,b:Int)throws->Data {
        guard let reading=line.measure(a,b) else{throw StudioFailure("测量区间无效")}
        let u=line.unit
        let head="A   \(studioFormat(line.x[a],8)) s    \(studioFormat(line.y[a],8)) \(u)         B   \(studioFormat(line.x[b],8)) s    \(studioFormat(line.y[b],8)) \(u)"
        let values="B − A   \(studioFormat(reading.dt,8)) s    \(studioFormat(reading.dy,8)) \(u)       峰峰值 \(studioFormat(reading.range,8)) \(u)"
        let low="最小值 \(studioFormat(reading.low,8)) (\(studioFormat(reading.minTime,7)) s)"
        let high="最大值 \(studioFormat(reading.high,8)) (\(studioFormat(reading.maxTime,7)) s)"
        let summary="\(reading.count) 点     \(low)     \(high)     均值 \(studioFormat(reading.mean,8)) \(u)"
        return try reportImage(spec,rows:[line.channel,head,values,summary])
    }
    @MainActor static func reportImage(_ spec:PlotSpec,rows:[String])throws->Data {
        let scene=PlotDrawing(spec,size:CGSize(width:1440,height:698),export:true)
        let image=try scene.bitmap()
        let body=VStack(alignment:.leading,spacing:0){
            Image(decorative:image,scale:1).resizable().frame(width:1440,height:698)
            VStack(alignment:.leading,spacing:10){
                ForEach(rows.indices,id:\.self){index in
                    Text(rows[index]).fontWeight(index==0 ? .semibold:.regular)
                }
            }.font(.system(size:21).monospacedDigit()).lineLimit(1).minimumScaleFactor(0.7)
                .padding(.horizontal,52).padding(.vertical,22).frame(width:1440,alignment:.leading)
                .background(Color(nsColor:NSColor(studio:"#EFF4FA")))
        }.environment(\.colorScheme,.light).foregroundStyle(Color(nsColor:NSColor(studio:"#132438")))
        guard let result=ImageRenderer(content:body).cgImage,
              let data=NSBitmapImageRep(cgImage:result).representation(using:.png,properties:[:]) else {
            throw StudioFailure("无法保存游标读数")
        }
        return data
    }
}
