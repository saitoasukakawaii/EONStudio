import SwiftUI
import AppKit

struct ResultRows:Sendable {
    let id=UUID()
    let columns:[String]
    let rows:[[String]]
    let partial:Bool
    var skipped:Int=0
    static func read(_ url:URL)throws->ResultRows {
        let bytes=try Data(contentsOf:url,options:.mappedIfSafe)
        var header=[String](),rows=[[String]](),row=[String](),cell=[UInt8]()
        var quoted=false,limit=100_000,skipped=0
        let capacity=min(bytes.count,128<<20)
        var i=bytes.starts(with:[0xef,0xbb,0xbf]) ? 3:0
        func endField()throws {
            guard row.count<2000,let text=String(bytes:cell,encoding:.utf8) else {throw StudioFailure("预览最多 2000 列，文件须为 UTF-8")}
            row.append(text);cell.removeAll(keepingCapacity:true)
        }
        func endRow()throws {
            try endField()
            defer{row=[]}
            if row==[""] {return}
            if header.isEmpty {header=row;limit=min(100000,1500000/header.count)}
            else if row.count==header.count {rows.append(row)}
            else {skipped += 1}
        }
        while i<capacity && rows.count<limit {
            if i%65536==0 {try Task.checkCancellation()}
            let b=bytes[i];i+=1
            if b==34 {
                if quoted && i<capacity && bytes[i]==34 {cell.append(34);i+=1}
                else {quoted.toggle()}
            } else if !quoted && b==44 {try endField()}
            else if !quoted && (b==10 || b==13) {
                if b==13 && i<capacity && bytes[i]==10 {i+=1}
                try endRow()
            } else {cell.append(b)}
            if cell.count>1<<20 {throw StudioFailure("单元格过大，无法预览")}
        }
        if i==bytes.count {
            if quoted {throw StudioFailure("CSV 引号未闭合")}
            if !cell.isEmpty || !row.isEmpty {try endRow()}
        }
        if header.isEmpty {throw StudioFailure("结果表为空")}
        return Self(columns:header,rows:rows,partial:i<bytes.count,skipped:skipped)
    }
    // Preserve the worker's exact original values, including scientific notation and trailing zeros.
    func delimited(_ selected:IndexSet,separator:String)->String {
        func cell(_ value:String)->String {
            if value.isEmpty || value.contains(separator) || value.contains("\"") || value.contains(where:\.isNewline){
                return "\""+value.replacingOccurrences(of:"\"",with:"\"\"")+"\""
            }
            return value
        }
        var result=columns.map(cell).joined(separator:separator)+"\r\n"
        for index in selected where rows.indices.contains(index) {
            result+=rows[index].map(cell).joined(separator:separator)+"\r\n"
        }
        return result
    }
    func width(for column:Int)->CGFloat {
        guard columns.indices.contains(column) else{return 60}
        let chars=rows.prefix(50).reduce(columns[column].utf8.count){max($0,$1[column].utf8.count)}
        return CGFloat(min(300,max(107,chars*8+23)))
    }
    func series(x:Int,y:Int,subset:IndexSet)throws->PlotSpec {
        guard columns.indices.contains(y),x == -1 || columns.indices.contains(x) else {throw StudioFailure("请先选择列")}
        var xs=[Double](),ys=[Double]()
        for (i,row) in rows.enumerated() where subset.count<2 || subset.contains(i) {
            guard let a=x<0 ? Double(i+1):Double(row[x]),let b=Double(row[y]),a.isFinite,b.isFinite else {
                throw StudioFailure("第 \(i+1) 行无法转换为数值")
            }
            xs.append(a);ys.append(b)
        }
        return PlotSpec(xTitle:x<0 ? "行号":columns[x],yTitle:columns[y],lines:[PlotLine(columns[y],xs,ys)],legend:false)
    }
}

struct StudioGridView:NSViewRepresentable {
    let data:ResultRows
    @Binding var selection:IndexSet
    @MainActor final class ResultTable:NSTableView {
        @objc func copy(_ sender:Any?) {
            guard !selectedRowIndexes.isEmpty,let source=dataSource as? Source else{return}
            StudioFiles.copy(source.value.data.delimited(selectedRowIndexes,separator:"\t"))
        }
    }
    @MainActor final class Source:NSObject,NSTableViewDataSource,NSTableViewDelegate {
        var value:StudioGridView
        var updating=false
        init(_ table:StudioGridView){value=table}
        func numberOfRows(in tableView:NSTableView)->Int{value.data.rows.count}
        func tableView(_ tableView:NSTableView,objectValueFor column:NSTableColumn?,row:Int)->Any? {
            guard let id=column?.identifier.rawValue,let index=Int(id),value.data.rows.indices.contains(row) else{return nil}
            return index<0 ? String(row+1):value.data.rows[row][index]
        }
        func tableView(_ tableView:NSTableView,viewFor column:NSTableColumn?,row:Int)->NSView? {
            guard let raw=self.tableView(tableView,objectValueFor:column,row:row) as? String else{return nil}
            let key=NSUserInterfaceItemIdentifier("ResultField")
            let label=tableView.makeView(withIdentifier:key,owner:nil) as? NSTextField ?? NSTextField(labelWithString:"")
            label.identifier=key;label.stringValue=raw;label.toolTip=raw
            label.usesSingleLineMode=true;label.lineBreakMode = .byTruncatingTail
            label.font = .monospacedDigitSystemFont(ofSize:12,weight:.regular)
            return label
        }
        func tableViewSelectionDidChange(_ notification:Notification) {
            if !updating,let table=notification.object as? NSTableView {value.selection=table.selectedRowIndexes}
        }
    }
    func makeCoordinator()->Source {Source(self)}
    func makeNSView(context:Context)->NSScrollView {
        let scroll=NSScrollView()
        scroll.hasVerticalScroller=true;scroll.hasHorizontalScroller=true;scroll.autohidesScrollers=true
        let table=ResultTable()
        table.allowsMultipleSelection=true;table.allowsColumnResizing=true
        table.columnAutoresizingStyle = .noColumnAutoresizing
        table.usesAlternatingRowBackgroundColors=true
        table.rowHeight=22
        table.delegate=context.coordinator;table.dataSource=context.coordinator
        table.gridStyleMask=[.solidVerticalGridLineMask]
        scroll.documentView=table
        return scroll
    }
    func updateNSView(_ scroll:NSScrollView,context:Context) {
        guard let table=scroll.documentView as? NSTableView else{return}
        let source=context.coordinator
        source.updating=true;defer{source.updating=false}
        let reload=source.value.data.id != data.id || table.tableColumns.isEmpty
        source.value=self
        if reload {
            for column in table.tableColumns {table.removeTableColumn(column)}
            for i in -1..<data.columns.count {
                let column=NSTableColumn(identifier:.init(String(i)))
                column.title=i<0 ? "#":data.columns[i]
                column.width=data.width(for:i)
                column.headerToolTip=column.title
                column.isEditable=false
                table.addTableColumn(column)
            }
            table.sizeLastColumnToFit();table.reloadData()
        }
        if selection != table.selectedRowIndexes {table.selectRowIndexes(selection,byExtendingSelection:false)}
    }
}

struct ResultBrowser:View {
    @ObservedObject var model:CardioStore
    var sourceFolder:String?
    @State private var files=[URL]()
    @State private var file:URL?
    @State private var data:ResultRows?
    @State private var x = -1
    @State private var y = 0
    @State private var rows=IndexSet()
    @State private var graph:PlotSpec?
    @State private var issue:String?
    private var folder:String {sourceFolder ?? model.output["folder"].text}
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Picker("结果文件",selection:$file) {
                    if file==nil {Text("选择表格").tag(Optional<URL>.none)}
                    ForEach(files,id:\.self){item in
                        Text(String(item.path.dropFirst(folder.count+1))).tag(Optional(item))
                    }
                }.frame(maxWidth:340)
                Spacer()
                if let file {
                    if let data,!rows.isEmpty {
                        Menu("所选 \(rows.count) 行"){
                            Button("复制所选行及表头"){StudioFiles.copy(data.delimited(rows,separator:"\t"))}
                            Button("保存所选行…"){
                                do{
                                    let text=data.delimited(rows,separator:",")
                                    try StudioFiles.write(Data(text.utf8),name:file.deletingPathExtension().lastPathComponent+"-selected.csv")
                                }catch{issue=error.localizedDescription}
                            }
                        }.fixedSize()
                    }
                    Button("保存原表…"){
                        if let target=StudioFiles.target(file.lastPathComponent){
                            do{try Data(contentsOf:file,options:.mappedIfSafe).write(to:target,options:.atomic)}
                            catch{issue=error.localizedDescription}
                        }
                    }
                    Button("在访达中显示"){NSWorkspace.shared.activateFileViewerSelecting([file])}
                }
            }
            if let data {
                HStack {
                    Picker("横轴",selection:$x) {
                        Text("行号").tag(-1)
                        ForEach(data.columns.indices,id:\.self){Text(data.columns[$0]).tag($0)}
                    }
                    Picker("纵轴",selection:$y) {
                        ForEach(data.columns.indices,id:\.self){Text(data.columns[$0]).tag($0)}
                    }
                    Button("绘制\(rows.count>1 ? "所选 \(rows.count) 行":"全部")"){
                        do{graph=try data.series(x:x,y:y,subset:rows);issue=nil}
                        catch{issue=error.localizedDescription}
                    }.disabled(data.rows.isEmpty)
                    if graph != nil {Button("收起图形"){graph=nil}}
                }
                if data.skipped>0 {StudioNotice(text:"有 \(data.skipped) 行列数与表头不一致，预览已跳过。",warning:true)}
                VSplitView{
                    StudioGridView(data:data,selection:$rows).frame(minHeight:126)
                    if let graph {StudioPlot(spec:graph).frame(minHeight:182,idealHeight:242)}
                }
                Text("显示 \(data.rows.count) 行 · \(data.columns.count) 列"+(data.partial ? " · 部分预览，保存原表可获得完整数据":"")+" · ⇧ 多选行，⌘C 复制，双击图形独立编辑")
                    .font(.caption).foregroundStyle(.secondary)
            } else if files.isEmpty {
                StudioEmpty("没有可预览的表格","tablecells","运行计算或导入结果包后，在此处查看原始数据表。")
            } else if issue==nil { ProgressView().frame(maxWidth:.infinity,maxHeight:.infinity)}
            if let issue {StudioNotice(text:issue,warning:true)}
        }.padding(17)
            .task(id:folder){
                files=[];file=nil;data=nil
                guard !folder.isEmpty else {return}
                let url=URL(fileURLWithPath:folder)
                let paths=FileManager.default.enumerator(at:url,includingPropertiesForKeys:[.isRegularFileKey,.isSymbolicLinkKey],options:.skipsHiddenFiles)
                files=(paths?.allObjects as? [URL] ?? []).filter{url in
                    guard url.pathExtension.lowercased()=="csv",let v=try? url.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey]) else{return false}
                    return v.isRegularFile==true && v.isSymbolicLink != true
                }.sorted{$0.path.localizedStandardCompare($1.path) == .orderedAscending}
                file=files.first
            }.task(id:file) {
                data=nil;graph=nil;rows=[];issue=nil
                guard let file else{return}
                do{
                    let task=Task.detached(priority:.userInitiated){try ResultRows.read(file)}
                    let loaded=try await withTaskCancellationHandler{try await task.value}onCancel:{task.cancel()}
                    try Task.checkCancellation()
                    data=loaded
                    x=loaded.columns.firstIndex{["time_s","t","t_s","hz","phase_s"].contains($0)} ?? -1
                    y=loaded.columns.firstIndex{["p_pa","pressure_pa","prox_p"].contains($0)} ?? min(1,loaded.columns.count-1)
                }catch{if !Task.isCancelled {issue=error.localizedDescription}}
            }
    }
}

struct TaskTables:View {
    @ObservedObject var model:CardioStore
    var folder:String
    @Environment(\.dismiss) var dismiss
    var body:some View{
        VStack(spacing:0){
            HStack {
                Text("结果表与绘图").font(.title2.weight(.semibold))
                Text(URL(fileURLWithPath:folder).lastPathComponent).font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("完成"){dismiss()}.keyboardShortcut(.cancelAction)
            }.padding(16)
            Divider()
            ResultBrowser(model:model,sourceFolder:folder)
        }.frame(width:938,height:595)
    }
}
