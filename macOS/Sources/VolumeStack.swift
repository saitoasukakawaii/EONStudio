import Foundation
import CoreGraphics
import simd
import ImageIO
import UniformTypeIdentifiers

struct PixelImage:Sendable {
    let width:Int,height:Int
    let bytes:Data
    func image()throws->CGImage{
        guard width>0,height>0,width<=128_000_000/height,bytes.count==width*height*4,
              let provider=CGDataProvider(data:bytes as CFData),
              let result=CGImage(width:width,height:height,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:width*4,
                                 space:CGColorSpace(name:CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB(),
                                 bitmapInfo:CGBitmapInfo(rawValue:CGImageAlphaInfo.noneSkipLast.rawValue),
                                 provider:provider,decode:nil,shouldInterpolate:true,intent:.defaultIntent)
        else{throw StudioFailure("无法生成图像")}
        return result
    }
    func png()throws->Data{
        let output=NSMutableData()
        guard let dest=CGImageDestinationCreateWithData(output,UTType.png.identifier as CFString,1,nil) else {throw StudioFailure("无法创建 PNG")}
        CGImageDestinationAddImage(dest,try image(),nil)
        guard CGImageDestinationFinalize(dest)else{throw StudioFailure("PNG 编码失败")}
        return output as Data
    }
}

/// One physical transform for displayed slices, seed picking and candidate review.
/// Direction columns are voxel axes expressed in LPS millimetres.
struct ImageGeometry:Sendable {
    let shape:[Int]
    private let origin:SIMD3<Double>
    private let inverse:simd_double3x3
    init?(_ shape:[Int],_ spacing:[Double],_ offset:[Double],_ direction:[[Double]]){
        guard shape.count==3,shape.allSatisfy({$0>0}),offset.count==3,spacing.count==3,
              spacing.allSatisfy({$0.isFinite && $0>0}),direction.count==3,
              direction.allSatisfy({$0.count==3 && $0.allSatisfy(\.isFinite)}) else{return nil}
        let rotation=simd_double3x3(rows:direction.map{SIMD3<Double>($0)})
        guard abs(rotation.determinant)>1e-8 else{return nil}
        self.shape=shape
        origin=SIMD3(offset)
        inverse=(rotation*simd_double3x3(diagonal:SIMD3(spacing))).inverse
    }
    func location(_ lps:[Double])->[Double]?{
        guard lps.count==3 else{return nil}
        let index=inverse*(SIMD3<Double>(lps)-origin)
        let coordinates=[index.x,index.y,index.z]
        return coordinates.indices.allSatisfy{coordinates[$0] >= -0.5 && coordinates[$0]<Double(shape[$0])-0.5} ? coordinates:nil
    }
    func voxel(_ point:[Double])->[Int]?{
        location(point)?.map{Int(floor($0+0.5))}
    }
}

struct ImageSeed:Equatable {
    let voxel:[Int]
    let secondary:Bool
    func position(in stack:VolumeStack,axis:Int,index:Int)->CGPoint?{
        guard voxel.indices.contains(axis),voxel[axis]==index else{return nil}
        let (x,y)=VolumeStack.axes(axis)
        return CGPoint(x:(Double(voxel[x])+0.5)/Double(stack.shape[x]),y:(Double(voxel[y])+0.5)/Double(stack.shape[y]))
    }
    static func coordinates(_ source:String)->[[Double]]?{
        let tokens=source.replacingOccurrences(of:"；",with:";").split(separator:";")
        var result=[[Double]]()
        for group in tokens {
            if group.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty{continue}
            let entries=group.replacingOccurrences(of:"，",with:",").split(separator:",",omittingEmptySubsequences:false)
            let numbers=entries.compactMap{Double($0.trimmingCharacters(in:.whitespacesAndNewlines))}
            guard entries.count==3,numbers.count==3,numbers.allSatisfy(\.isFinite) else{return nil}
            result.append(numbers)
        }
        return result
    }
}

struct VolumeStack:Sendable {
    let root:URL
    let shape:[Int],spacing:[Double],origin:[Double],direction:[[Double]]
    let metrics:[[String]]
    let gray,mask:Data
    let labels:[String],z:[Double],profile:[[Double]]
    let handoff:Bool
    let dual:Bool
    static let planeNames=["YZ","XZ","XY"]
    static func axes(_ axis:Int)->(Int,Int){(axis==0 ? 1:0,axis==2 ? 1:2)}
    init(root:URL,metadata:SJ)throws{
        self.root=root;dual=metadata["dual"].flag
        let info=metadata["spatial"]
        let dims=metadata["shape"].items.map(\.int)
        let steps=metadata["spacing"].numbers
        let base=info["origin"].numbers,rotation=info["direction"].items.map(\.numbers)
        guard metadata["version"].int==1,metadata["module"].text=="image",
              dims.count==3,dims.allSatisfy({$0>0 && $0<=128_000_000}),
              dims[0]<=128_000_000/dims[1]/dims[2],metadata["count"].int==dims[2],
              steps.count==3,steps.allSatisfy({$0.isFinite && $0>0}),
              metadata["fields"].items.count==2,
              (base.isEmpty || (base.count==3 && base.allSatisfy(\.isFinite))),
              (rotation.isEmpty || (rotation.count==3 && rotation.allSatisfy{$0.count==3 && $0.allSatisfy(\.isFinite)}))
        else {throw StudioFailure("切片尺寸、间距或空间方向不完整")}
        let count=dims.reduce(1,*)
        func data(_ name:String)throws->Data{
            let file=try root.checked(name,maxBytes:count)
            let data=try Data(contentsOf:file,options:.mappedIfSafe)
            guard data.count==count else {throw StudioFailure("切片数据长度有误 · \(name)")}
            return data
        }
        gray=try data("gray.bin");mask=try data("mask.bin")
        shape=dims;spacing=steps;origin=base;direction=rotation
        labels=metadata["fields"].items.map(\.text)
        metrics=metadata["metrics"].items.map{$0.items.map(\.text)}
        let table=try NumericTable(root,file:"profile.csv")
        guard table.rows.count==dims[2] else {throw StudioFailure("截面数据与影像层数不一致")}
        func column(_ name:String)throws->[Double]{
            try table.rows.map{row in
                guard let value=row[name],value.isFinite && value>=0 else {throw StudioFailure("截面数据无效 · \(name)")}
                return value
            }
        }
        let positions=try column("z_mm")
        guard zip(positions,positions.dropFirst()).allSatisfy({$0<$1})else{throw StudioFailure("截面距离没有递增")}
        z=positions
        profile=try [column("area_mm2"),column("equivalent_radius_mm")]
        handoff = !dual && metadata["handoff"].flag && (try? root.checked("tube.json")) != nil
    }
    func planeSize(_ axis:Int)->CGSize{
        let (col,row)=Self.axes(axis)
        return CGSize(width:Double(shape[col])*spacing[col],height:Double(shape[row])*spacing[row])
    }
    func slice(axis:Int,index:Int,overlay:Bool)throws->PixelImage{
        guard shape.indices.contains(axis),(0..<shape[axis]).contains(index) else {throw StudioFailure("切片编号超出范围")}
        let (col,row)=Self.axes(axis)
        let width=shape[col],height=shape[row]
        let stride=[1,shape[0],shape[0]*shape[1]]
        var bytes=Data(count:width*height*4)
        try bytes.withUnsafeMutableBytes{(pixels:UnsafeMutableRawBufferPointer) in
            try gray.withUnsafeBytes{(values:UnsafeRawBufferPointer) in
                try mask.withUnsafeBytes{(select:UnsafeRawBufferPointer) in
                    for y in 0..<height{
                        if y%128==0 {try Task.checkCancellation()}
                        var src=stride[axis]*index+y*stride[row]
                        var dest=y*width*4
                        for _ in 0..<width{
                            let v=values[src]
                            if overlay && dual && select[src]==2 {
                                pixels[dest]=156+v/3;pixels[dest+1]=64+v/3;pixels[dest+2]=v/5
                            }else if overlay && select[src] != 0 {
                                pixels[dest]=v/3;pixels[dest+1]=110+v/2;pixels[dest+2]=100+v/2
                            }else{pixels[dest]=v;pixels[dest+1]=v;pixels[dest+2]=v}
                            pixels[dest+3]=255;dest+=4;src+=stride[col]
                        }
                    }
                }
            }
        }
        return PixelImage(width:width,height:height,bytes:bytes)
    }
    var geometry:ImageGeometry? {ImageGeometry(shape,spacing,origin,direction)}
    func seeds(_ text:String,secondary:Bool)->[ImageSeed]?{
        guard let points=ImageSeed.coordinates(text),let geometry else{return nil}
        let results=points.compactMap{geometry.voxel($0)}.map{ImageSeed(voxel:$0,secondary:secondary)}
        return results.count==points.count ? results:nil
    }
    func point(axis:Int,index:Int,x:Double,y:Double)->[Double]?{
        guard origin.count==3,direction.count==3,shape.indices.contains(axis),index>=0,index<shape[axis],
              x>=0,x<=1,y>=0,y<=1 else {return nil}
        let (col,row)=Self.axes(axis)
        var voxel=[0,0,0]
        voxel[col]=min(shape[col]-1,Int(x*Double(shape[col])))
        voxel[row]=min(shape[row]-1,Int(y*Double(shape[row])))
        voxel[axis]=index
        var position=origin
        for i in 0...2 {
            for j in 0...2 {position[i]+=direction[i][j]*Double(voxel[j])*spacing[j]}
        }
        return position.allSatisfy(\.isFinite) ? position:nil
    }
    func plot(field:Int)->PlotSpec{
        let label=labels[field]
        return PlotSpec(title:label,xTitle:"沿体素 Z 轴的距离 (mm)",yTitle:label,lines:[PlotLine(label,z,profile[field])])
    }
}
