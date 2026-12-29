import SwiftUI
import AppKit
import UniformTypeIdentifiers

enum SignalUnits:String,CaseIterable {
    case medical="常用单位",si="SI",cgs="CGS"
    func conversion(_ unit:String) -> (label:String,factor:Double) {
        switch (self,unit) {
        case (.medical,"Pa"): ("mmHg",1/133.322387415)
        case (.medical,"Pa·s/m³"): ("mmHg·s/mL",1/133.322387415e6)
        case (.cgs,"Pa·s/m³"): ("dyn·s/cm⁵",1e-5)
        case (.medical,"m³/s"): ("mL/s",1e6)
        case (.medical,"m³"): ("mL",1e6)
        case (.medical,"m²"): ("mm²",1e6)
        case (.cgs,"Pa"): ("dyn/cm²",10)
        case (.cgs,"m³/s"): ("cm³/s",1e6)
        case (.cgs,"m³"): ("cm³",1e6)
        case (.cgs,"m²"): ("cm²",1e4)
        case (.medical,"m/s"),(.cgs,"m/s"): ("cm/s",100)
        default: (unit,1)
        }
    }
}

func studioFormat(_ value:Double,_ digits:Int=6)->String {
    guard value.isFinite else {return "—"}
    return String(format:"%.*g",locale:Locale(identifier:"en_US_POSIX"),digits,value)
}

extension NSColor {
    convenience init(studio hex:String) {
        let n = UInt64(hex.trimmingCharacters(in:CharacterSet(charactersIn:"#")),radix:16) ?? 0x1979D9
        self.init(srgbRed:CGFloat((n>>16)&255)/255,green:CGFloat((n>>8)&255)/255,blue:CGFloat(n&255)/255,alpha:1)
    }
}

func moduleSymbol(_ kind:String)->String {
    if kind.contains("Chamber") || kind.contains("Heart") { return "heart.fill" }
    if kind.contains("Valve") || kind.contains("Leaflet") {return "arrow.right.to.line.compact"}
    if kind.hasSuffix("1D") && kind != "Network1D" {return "arrow.left.and.right"}
    if kind.hasPrefix("BC_") {
        if kind.contains("paired") { return "arrow.triangle.2.circlepath" }
        return kind=="BC_pressure" ? "gauge.with.dots.needle.50percent":"waveform.path"
    }
    if kind.hasPrefix("Z_") {return "heart.text.square"}
    switch kind {
    case "R","RL","RCR":return "waveform.path.ecg"
    case "Junction":return "circle.grid.cross"
    case "C":return "pause.fill"
    case "Ground":return "arrow.down.to.line"
    default:return "point.3.connected.trianglepath.dotted"
    }
}

struct StudioSectionTitle:View {
    var text:String
    var detail:String?
    init(_ title:String,_ detail:String?=nil){text=title;self.detail=detail}
    var body:some View {
        HStack {
            Text(text).font(.headline)
            Spacer()
            if let detail {Text(detail).font(.caption).foregroundStyle(.secondary)}
        }
    }
}

struct StudioNotice:View {
    let text:String
    var warning=false
    var body:some View {
        Label(text,systemImage:warning ? "exclamationmark.triangle":"info.circle")
            .font(.callout).foregroundStyle(warning ? Color.orange:Color.secondary)
            .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
    }
}

struct StudioEmpty:View {
    let title:String
    let symbol:String
    let detail:String
    init(_ title:String,_ symbol:String,_ detail:String) {self.title=title;self.symbol=symbol;self.detail=detail}
    var body:some View {
        VStack(spacing:12) {
            Image(systemName:symbol).font(.system(size:36,weight:.light)).foregroundStyle(.tertiary)
            Text(title).font(.title3.bold())
            Text(detail).foregroundStyle(.secondary).multilineTextAlignment(.center)
                .frame(maxWidth:340).fixedSize(horizontal:false,vertical:true)
        }.padding(24).frame(maxWidth:.infinity,maxHeight:.infinity)
    }
}

struct StudioProgress:View {
    let text:String
    var start:Date?
    var stop:(()->Void)?
    var body:some View {
        HStack(spacing:10) {
            ProgressView().controlSize(.small)
            Text(text).lineLimit(1).truncationMode(.middle)
            if let start {
                TimelineView(.periodic(from:start,by:1)) { time in
                    Text(String(format:"%.0f s",max(0,time.date.timeIntervalSince(start))))
                        .monospacedDigit().foregroundStyle(.secondary)
                }
            }
            if let stop { Button("停止",action:stop).controlSize(.small) }
        }
    }
}

@MainActor enum StudioFiles {
    static func resolvedInput(_ url:URL)->URL {
        if (try? url.resourceValues(forKeys:[.isDirectoryKey]).isDirectory)==true {
            let receipt=url.child("result.eonview")
            if FileManager.default.fileExists(atPath:receipt.path){return receipt}
            if FileManager.default.fileExists(atPath:url.child("cta-manifest.json").path),
               let network=try? url.checked("tree1d.json",maxBytes:4_000_000){return network}
        }
        return url
    }
    static func pick(_ extensions:[String],directory:Bool=false)->URL? {
        let dialog=NSOpenPanel()
        dialog.allowsMultipleSelection=false
        dialog.canChooseDirectories=directory;dialog.canChooseFiles = !directory
        if !extensions.isEmpty { dialog.allowedContentTypes=extensions.compactMap{UTType(filenameExtension:$0)} }
        return dialog.runModal() == .OK ? dialog.url:nil
    }
    static func target(_ filename:String)->URL? {
        let dialog=NSSavePanel()
        dialog.nameFieldStringValue=filename
        let ext=(filename as NSString).pathExtension
        if let type=UTType(filenameExtension:ext){dialog.allowedContentTypes=[type]}
        return dialog.runModal() == .OK ? dialog.url:nil
    }
    static func copy(_ text:String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text,forType:.string)
    }
    static func write(_ data:Data,name:String) throws {
        if let url=target(name){ try data.write(to:url,options:.atomic) }
    }
    static func read(_ url:URL,limit:Int=1<<20) throws -> String {
        guard let size=try url.resourceValues(forKeys:[.fileSizeKey]).fileSize,size<=limit else {throw StudioFailure("文件超过允许的大小")}
        return try String(contentsOf:url,encoding:.utf8).trimmingCharacters(in:CharacterSet(charactersIn:"\u{feff}"))
    }
}
