import SwiftUI

enum StudioSearch {
    /// Every term may match a different field. Keep results in their original catalog order.
    static func matches(_ text:String,in fields:[String])->Bool {
        let words=text.split(whereSeparator:\.isWhitespace)
        if words.isEmpty {return true}
        let full=fields.joined(separator:" ")
        return words.allSatisfy{full.localizedCaseInsensitiveContains(String($0))}
    }
    static func next<ID:Hashable>(_ ids:[ID],from id:ID?,by delta:Int)->ID? {
        guard !ids.isEmpty else{return nil}
        guard let id,let index=ids.firstIndex(of:id) else{return ids.first}
        return ids[max(0,min(index+delta,ids.count-1))]
    }
}

/// The same focus, selection, Return and empty state for tasks, examples and result channels.
struct StudioSearchList<ID:Hashable,Row:View>:View {
    let prompt:String
    @Binding var query:String
    @Binding var selection:ID?
    let ids:[ID]
    var activate:(ID)->Void
    @ViewBuilder var row:(ID,Bool)->Row
    @FocusState private var focused:Bool
    @State private var hovered:ID?
    private func move(_ delta:Int){
        selection=StudioSearch.next(ids,from:selection,by:delta)
    }
    private func submit() {
        if let key=selection,ids.contains(key){activate(key)}
        else if let first=ids.first {selection=first;activate(first)}
    }
    var body:some View {
        VStack(spacing:10) {
            HStack(spacing:6) {
                Image(systemName:"magnifyingglass").foregroundStyle(.secondary)
                TextField(prompt,text:$query).textFieldStyle(.plain).focused($focused).onSubmit(submit)
                    .onKeyPress(.downArrow){move(1);return .handled}
                    .onKeyPress(.upArrow){move(-1);return .handled}
                if !query.isEmpty {
                    Button{query="";focused=true}label:{Image(systemName:"xmark.circle.fill").foregroundStyle(.secondary)}
                        .buttonStyle(.plain).accessibilityLabel("清除搜索").help("清除搜索")
                }
            }.padding(.horizontal,9).padding(.vertical,7)
                .background(Color(nsColor:.textBackgroundColor),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).stroke(focused ? Color.accentColor:Color(nsColor:.separatorColor)))
            ScrollViewReader{proxy in
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:3){
                        ForEach(ids,id:\.self){key in
                            let chosen=selection==key
                            Button {
                                selection=key;activate(key)
                            }label:{
                                row(key,chosen).padding(.horizontal,9).padding(.vertical,7)
                                    .frame(maxWidth:.infinity,alignment:.leading)
                                    .background(chosen ? Color.accentColor.opacity(0.14):hovered==key ? Color.secondary.opacity(0.08):.clear,
                                                in:RoundedRectangle(cornerRadius:7))
                                    .contentShape(Rectangle())
                            }.buttonStyle(.plain).id(key)
                                .accessibilityAddTraits(chosen ? .isSelected:[])
                                .onHover{over in if over{hovered=key}else if hovered==key{hovered=nil}}
                        }
                    }.padding(4)
                }.background(Color(nsColor:.controlBackgroundColor),in:RoundedRectangle(cornerRadius:9))
                    .overlay(RoundedRectangle(cornerRadius:9).stroke(.separator))
                    .overlay{if ids.isEmpty {
                        VStack(spacing:8){
                            Image(systemName:"magnifyingglass").font(.title2).foregroundStyle(.secondary)
                            Text("没有匹配项").font(.headline)
                            if !query.isEmpty {Button("清除搜索"){query="";focused=true}}
                        }
                    }}
                    .onChange(of:ids,initial:true){_,items in
                        if selection.map({!items.contains($0)}) ?? true {selection=items.first}
                        if let key=selection {proxy.scrollTo(key)}
                    }
                    .onChange(of:query){_,_ in selection=ids.first}
                    .onChange(of:selection){_,key in if let key {proxy.scrollTo(key)}}
            }
        }.onAppear{focused=true}
    }
}
