import Foundation
import CoreGraphics

struct DicomSeries:Identifiable,Equatable,Sendable {
    let id:String,modality:String,number:Int?
    let count:Int
    let dimensions:[Int]
    let spacing:[Double]
    let problem:String?
    var title:String {modality+(number.map{" · 序列 \($0)"} ?? "")+" · \(count) 层"}
    var description:String{
        if let problem{return problem}
        return "\(dimensions[0]) × \(dimensions[1]) · 层距 \(studioFormat(spacing[2],4)) mm"
    }
    init(_ source:SJ)throws{
        id=source["key"].text
        modality=source["modality"].text
        number=source["number"].isNull ? nil:source["number"].int
        count=source["count"].int
        dimensions=source["shape"].items.map(\.int);spacing=source["spacing"].numbers
        problem=source["issue"].isNull ? nil:source["issue"].text
        guard id.count==64,id.allSatisfy(\.isHexDigit),count>0,problem != nil || (
              dimensions.count==3 && dimensions[2]==count && dimensions.allSatisfy({(1...16384).contains($0)}) &&
              spacing.count==3 && spacing.allSatisfy({$0.isFinite && $0>0})) else{
            throw StudioFailure("序列目录缺少尺寸或空间信息。")
        }
    }
}

struct DicomCatalog:Identifiable,Sendable {
    let id=UUID()
    let folder:URL
    let series:[DicomSeries]
    init(_ folder:URL,data:SJ)throws{
        self.folder=folder
        series=try data["series"].items.map(DicomSeries.init)
        guard data["version"].int==1,!series.isEmpty,series.count<=512,Set(series.map(\.id)).count==series.count else{
            throw StudioFailure("没有可识别的影像序列。")
        }
    }
}

/// Bounds in the UI are inclusive and start at 1, matching the slice readout.
/// The numerical adapter receives half-open intervals starting at zero.
struct DicomCrop:Equatable,Sendable {
    let shape:[Int]
    private(set) var start=[1,1,1]
    private(set) var end:[Int]
    init(_ dimensions:[Int]) {shape=dimensions;end=dimensions}
    var dimensions:[Int] {zip(start,end).map{$1-$0+1}}
    var count:Int {dimensions.reduce(1,*)}
    var full:Bool {dimensions==shape}
    var summary:String {dimensions.map(String.init).joined(separator:" × ")}
    var box:SJ {.array(zip(start,end).flatMap{[SJ.integer($0-1),SJ.integer($1)]})}
    mutating func set(_ axis:Int,lower:Int?=nil,upper:Int?=nil){
        if let lower {start[axis]=min(end[axis],max(1,lower))}
        if let upper {end[axis]=max(start[axis],min(shape[axis],upper))}
    }
    mutating func select(_ from:CGPoint,_ to:CGPoint,axis:Int){
        let (col,row)=VolumeStack.axes(axis)
        for (i,a,b) in [(col,from.x,to.x),(row,from.y,to.y)]{
            let low=max(0,min(1,min(a,b))),high=max(0,min(1,max(a,b)))
            start[i]=min(shape[i],1+Int(floor(low*Double(shape[i]))))
            end[i]=max(start[i],Int(ceil(high*Double(shape[i]))))
        }
    }
    func rect(axis:Int,in size:CGSize)->CGRect{
        let (x,y)=VolumeStack.axes(axis)
        let dx=size.width/CGFloat(shape[x]),dy=size.height/CGFloat(shape[y])
        return CGRect(x:CGFloat(start[x]-1)*dx,y:CGFloat(start[y]-1)*dy,
                      width:CGFloat(dimensions[x])*dx,height:CGFloat(dimensions[y])*dy)
    }
}

struct DicomChoice:Equatable,Sendable {
    let series:DicomSeries
    var crop:DicomCrop
    init(_ row:DicomSeries){
        self.series=row
        crop=DicomCrop(row.dimensions)
    }
}

struct DicomPreview:Sendable {
    let bytes:Data
    let shape:[Int]
    let series:DicomSeries
    init(_ root:URL,_ row:DicomSeries)throws {
        let record=try SJ(data:Data(contentsOf:root.checked("preview.json",maxBytes:16384)))
        shape=record["shape"].items.map(\.int)
        series=row
        guard record["version"].int==1,record["key"].text==row.id,record["full"].items.map(\.int)==row.dimensions,
              shape==zip(row.dimensions,[256,256,96]).map({min($0,$1)}) else{throw StudioFailure("预览与所选序列不一致。")}
        let size=shape.reduce(1,*)
        bytes=try Data(contentsOf:root.checked("preview.bin",maxBytes:size))
        if bytes.count != size {throw StudioFailure("预览缓存不完整。")}
    }
    func plane(_ axis:Int,layer:Int)throws->CGImage {
        let (x,y)=VolumeStack.axes(axis)
        let width=shape[x],height=shape[y],stride=[1,shape[0],shape[0]*shape[1]]
        let index=min(shape[axis]-1,max(0,Int((Double(layer)-0.5)*Double(shape[axis])/Double(series.dimensions[axis]))))
        var samples=Data(count:width*height)
        samples.withUnsafeMutableBytes{(values:UnsafeMutableRawBufferPointer) in
            bytes.withUnsafeBytes{(source:UnsafeRawBufferPointer) in
                for j in 0..<height {
                    var input=j*stride[y]+index*stride[axis]
                    for i in 0..<width {values[j*width+i]=source[input];input+=stride[x]}
                }
            }
        }
        guard let src=CGDataProvider(data:samples as CFData),
              let image=CGImage(width:width,height:height,bitsPerComponent:8,bitsPerPixel:8,bytesPerRow:width,
                                space:CGColorSpaceCreateDeviceGray(),bitmapInfo:[],provider:src,decode:nil,
                                shouldInterpolate:true,intent:.defaultIntent) else{throw StudioFailure("无法绘制预览。")}
        return image
    }
    func fit(_ axis:Int,in canvas:CGSize)->CGSize{
        let (x,y)=VolumeStack.axes(axis)
        let width=Double(series.dimensions[x])*series.spacing[x]
        let height=Double(series.dimensions[y])*series.spacing[y]
        let scale=min(canvas.width/width,canvas.height/height)
        return CGSize(width:width*scale,height:height*scale)
    }
}

extension SuiteService {
    func dicomIndex(_ url:URL)async throws->DicomCatalog{
        let root=try create(FileManager.default.temporaryDirectory)
        defer{try? FileManager.default.removeItem(at:root)}
        try await run(["module":"dicom_index","source":.string(url.path)],in:root)
        let data=try SJ(data:Data(contentsOf:root.checked("series.json",maxBytes:2<<20)))
        return try DicomCatalog(url,data:data)
    }
    func dicomPreview(_ url:URL,row:DicomSeries)async throws->DicomPreview{
        let root=try create(FileManager.default.temporaryDirectory)
        defer{try? FileManager.default.removeItem(at:root)}
        try await run(["module":"dicom_preview","source":.string(url.path),"seriesKey":.string(row.id)],in:root)
        return try DicomPreview(root,row)
    }
}

@MainActor extension SuiteStore {
    func scanSeries(_ url:URL){
        guard module == .image,!running,!reviewOpen,catalog==nil else{return}
        perform("读取 DICOM 序列目录"){[self] in
            let items=try await service.dicomIndex(url)
            try Task.checkCancellation()
            catalog=items
        }
    }
    func acceptSeries(_ selection:DicomChoice,runNow:Bool) {
        guard let catalog,selection.series.problem==nil,catalog.series.contains(selection.series),
              selection.crop.shape==selection.series.dimensions,!running else{return}
        let same=input.source==catalog.folder && input.dicom?.series==selection.series
        if !same {
            guard confirmReplace() else{return}
            clear();initialized=true;initial=""
            input=SuiteInput(source:catalog.folder,solver:input.solver)
        }
        input.dicom=selection
        self.catalog=nil
        status=selection.series.title+" · "+selection.crop.summary+" · 按 F5 分割"
        if runNow{run()}
    }
}
