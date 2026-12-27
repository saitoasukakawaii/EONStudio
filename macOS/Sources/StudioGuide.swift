import SwiftUI

/// A compact reader for the same local feature map distributed with the source tree.
struct GuideIndex:Sendable {
    struct Entry:Identifiable,Sendable {
        let id:Int
        let name:String
        let detail:String
        let note:String
        let destination:String?
        func matches(_ text:String)->Bool {
            [name,detail,note].joined(separator:" ").localizedCaseInsensitiveContains(text)
        }
    }
    struct Section:Identifiable,Sendable {
        let id:Int
        let title:String
        var entries:[Entry]=[]
        var icon:String {
            switch id {
            case 0:"book"
            case 1:"command"
            case 2:"waveform.path.ecg"
            case 3:"cube.transparent"
            default:"checklist"
            }
        }
    }
    private(set) var sections:[Section]=[]
    init(_ markdown:String) {
        let targets=["⌥⌘0":"main","⌘1":"cardio","⌘2":"image","⌘3":"mesh","⌘4":"sim","⌘5":"viewer"]
        for (id,raw) in markdown.split(whereSeparator:\.isNewline).enumerated(){
            var line=raw.trimmingCharacters(in:.whitespaces).replacingOccurrences(of:"`",with:"")
            if line.hasPrefix("# ") || line.hasPrefix("## ") {
                sections.append(Section(id:sections.count,title:line.hasPrefix("# ") ? "关于本版":String(line.dropFirst(3))))
                continue
            }
            guard !sections.isEmpty,!line.isEmpty else{continue}
            let index=sections.count-1
            let entry:Entry
            if line.hasPrefix("|"){
                let cells=line.split(separator:"|").map{$0.trimmingCharacters(in:.whitespaces)}
                guard let heading=cells.first,!["---","Windows 原生入口","工作"].contains(heading) else{continue}
                if cells.count==4{
                    entry=Entry(id:id,name:cells[1],detail:cells[3],
                                note:cells[2]+"    ·    Windows  "+heading,destination:targets[cells[2]])
                }else if cells.count==3{
                    entry=Entry(id:id,name:heading,detail:cells[1],note:cells[2],destination:nil)
                }else{continue}
            }else{
                if line.hasPrefix("- "){line=String(line.dropFirst(2))}
                entry=Entry(id:id,name:"",detail:line,note:"",destination:nil)
            }
            sections[index].entries.append(entry)
        }
    }
    static func load(_ resources:URL?)->GuideIndex {
        guard let file=resources?.child("PORTING.md"),
              let content=try? String(contentsOf:file,encoding:.utf8) else{return GuideIndex("")}
        return GuideIndex(content)
    }
    func items(_ section:Int,query:String)->[Section]{
        let term=query.trimmingCharacters(in:.whitespacesAndNewlines)
        if term.isEmpty{return sections.filter{$0.id==section}}
        return sections.compactMap{group in
            if group.title.localizedCaseInsensitiveContains(term){return group}
            var found=group
            found.entries=group.entries.filter{$0.matches(term)}
            return found.entries.isEmpty ? nil:found
        }
    }
}

struct StudioGuide:View {
    @Environment(\.openWindow) private var openWindow
    @State private var selection=1
    @State private var query=""
    let guide:GuideIndex
    init(guide:GuideIndex=GuideIndex.load(Configuration.workerResources)){
        self.guide=guide
    }
    var body:some View {
        HStack(spacing:0){
            VStack(alignment:.leading,spacing:8){
                Label("EON Studio",systemImage:"book.closed.fill")
                    .font(.title3.bold()).padding(.horizontal,10).padding(.bottom,12)
                ForEach(guide.sections){group in
                    Button{
                        selection=group.id;query=""
                    }label:{
                        HStack(spacing:9){
                            Image(systemName:group.icon).frame(width:18).foregroundStyle(.tint)
                            Text(group.title).lineLimit(2).fixedSize(horizontal:false,vertical:true)
                            Spacer(minLength:0)
                        }.padding(.horizontal,10).padding(.vertical,9)
                            .background(selection==group.id && query.isEmpty ? Color.accentColor.opacity(0.14):.clear,
                                        in:RoundedRectangle(cornerRadius:8))
                            .contentShape(Rectangle())
                    }.buttonStyle(.plain)
                }
                Spacer()
                Text("离线使用指南").font(.callout).foregroundStyle(.secondary).padding(.horizontal,10)
            }.padding(15).frame(width:205).background(.quaternary.opacity(0.45))
            Divider()
            VStack(spacing:0){
                HStack{
                    Image(systemName:"magnifyingglass").foregroundStyle(.secondary)
                    TextField("搜索功能、快捷键或 Windows 应用名",text:$query).textFieldStyle(.plain)
                    if !query.isEmpty {
                        Button{query=""}label:{Image(systemName:"xmark.circle.fill")}.buttonStyle(.plain)
                            .help("清空搜索")
                    }
                }.padding(.horizontal,24).padding(.vertical,16)
                Divider()
                let groups=guide.items(selection,query:query)
                if guide.sections.isEmpty {
                    StudioEmpty("找不到使用指南","book.closed","请检查主应用内的 PORTING.md 和同级应用版本。")
                }else if groups.isEmpty{
                    StudioEmpty("没有匹配内容","magnifyingglass","可尝试搜索“波分析”、“网格”或“F5”。")
                }else{
                    ScrollView {
                        LazyVStack(alignment:.leading,spacing:16){
                            ForEach(groups){group in
                                Text(group.title).font(.title2.bold()).padding(.bottom,4)
                                ForEach(group.entries){entry in
                                    VStack(alignment:.leading,spacing:6){
                                        if !entry.name.isEmpty {
                                            HStack{
                                                Text(entry.name).font(.headline)
                                                Spacer()
                                                if let id=entry.destination{
                                                    Button("打开"){openWindow(id:id)}.controlSize(.small)
                                                        .accessibilityLabel("打开 "+entry.name)
                                                }
                                            }
                                        }
                                        Text(entry.detail).lineSpacing(3).fixedSize(horizontal:false,vertical:true)
                                        if !entry.note.isEmpty {
                                            Text(entry.note).font(.callout).foregroundStyle(.secondary)
                                                .lineSpacing(2).fixedSize(horizontal:false,vertical:true)
                                        }
                                    }
                                    Divider()
                                }
                            }
                        }.textSelection(.enabled).padding(24).frame(maxWidth:.infinity,alignment:.leading)
                    }.id("\(selection)-\(query)")
                }
            }.frame(maxWidth:.infinity,maxHeight:.infinity)
        }.frame(minWidth:744,minHeight:478)
    }
}
