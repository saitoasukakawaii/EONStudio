import SwiftUI
import AppKit

/// This dialog owns all conversation and credential state. Only the executable choice survives closing.
struct AssistantPanel:View {
    @ObservedObject var model:CardioStore
    @State private var provider="Codex"
    @State private var serviceInfo:SJ=[:]
    @State private var modelID=""
    @State private var effort=""
    @State private var secret=""
    @State private var useEnvironment=false
    @State private var path=""
    @State private var status=""
    @State private var execute=false
    @State private var draft=""
    @State private var log=[SJ]()
    @State private var retained=0
    @State private var snapshot:SJ = .null
    @State private var target=""
    @State private var proposal:SJ = .null
    @State private var askLogout=false
    var providers:[SJ]{model.library["providers"].items}
    var config:SJ {providers.first{$0["id"].text==provider} ?? .null}
    var isCodex:Bool {provider=="Codex"}
    var cli:Bool {isCodex || provider=="GeminiCli"}
    var options:[String]{serviceInfo["models"].items.map(\.text)}
    var levels:[String] {
        let values=serviceInfo["efforts"][modelID]
        return (values.isNull ? config["levels"]:values).items.map(\.text)
    }
    var variable:String {config["environment"].text}
    var environmentAvailable:Bool {!variable.isEmpty && ProcessInfo.processInfo.environment[variable]?.isEmpty==false}
    var website:URL {
        let link=switch provider {
        case "Codex":"https://developers.openai.com/codex/cli/"
        case "GeminiCli":"https://github.com/google-gemini/gemini-api-cli"
        case "Gemini":"https://aistudio.google.com/apikey"
        case "DeepSeek":"https://platform.deepseek.com/api_keys"
        default:"https://platform.openai.com/api-keys"
        }
        return URL(string:link)!
    }
    var body:some View {
        CardioDialog(model:model,title:"EON 研究助手",subtitle:"仅发送已核对的草稿和最近对话。请勿在草稿中放入个人信息、患者资料或密钥。",width:929,height:638){
            HStack(spacing:0) {
                ScrollView{settings.padding(16)}.frame(width:302)
                Divider()
                VStack(alignment:.leading,spacing:10){
                    transcript
                    if !proposal.isNull {editReview}
                    Divider()
                    composer
                }.padding(16)
            }
        }.onAppear {
            configure()
            draft=model.assistantSeed;model.assistantSeed=""
            if model.assistantInsert {model.assistantInsert=false;insert()}
        }.onChange(of:provider){_,_ in configure()}
            .onChange(of:secret){_,_ in clearConversation()}
            .onChange(of:useEnvironment){_,_ in clearConversation()}
            .onChange(of:modelID){_,_ in if !levels.contains(effort){effort=""} }
            .onChange(of:execute){_,_ in proposal = .null}
            .confirmationDialog("退出 EON Studio 的 ChatGPT 登录？",isPresented:$askLogout){
                Button("退出登录",role:.destructive){account("logout")}
            }
    }
    private var settings:some View {
        VStack(alignment:.leading,spacing:13) {
            Picker("服务",selection:$provider){
                ForEach(providers.indices,id:\.self){i in
                    let id=providers[i]["id"].text
                    Text(Self.label(id)).tag(id)
                }
            }
            if cli {
                Text(isCodex ? "官方 codex 程序":"官方 gemini-api 程序").font(.headline)
                HStack{
                    TextField("选择本机程序",text:$path).textFieldStyle(.roundedBorder)
                        .truncationMode(.middle).help(path)
                        .onChange(of:path){_,newValue in model.assistantPaths[provider]=newValue;clearConversation()}
                    Button("浏览…"){if let url=StudioFiles.pick([]){path=url.path}}
                }
                Link("安装说明",destination:website)
            }
            if isCodex {
                HStack {
                    Button("登录"){account("login")}
                    Button("查询状态"){account("status")}
                    Button("退出"){askLogout=true}
                }
                Text("使用单独的 Codex 登录目录和系统钥匙串。请求使用临时只读会话，禁用命令和联网工具。")
                    .font(.callout).foregroundStyle(.secondary)
            }else{
                if environmentAvailable {Toggle("使用 "+variable,isOn:$useEnvironment).font(.caption)}
                SecureField("API Key",text:$secret).textFieldStyle(.roundedBorder).disabled(useEnvironment)
                if !cli {Link("管理密钥",destination:website)}
                Text(provider=="GeminiCli" ? "请确认程序来源。密钥仅传给选中的本机程序，按服务商规则计费。":
                        "仅发送到 \(config["endpoint"].text)，按服务商规则计费。输入的密钥仅用于本窗口。")
                    .font(.callout).foregroundStyle(.secondary)
            }
            Divider()
            HStack {
                Text("模型").font(.headline)
                Spacer()
                Button("刷新模型"){fetchModels()}
            }
            HStack{
                TextField(isCodex ? "默认模型":"模型 ID",text:$modelID).textFieldStyle(.roundedBorder)
                Menu {
                    if isCodex {Button("默认模型"){modelID=""}}
                    ForEach(options,id:\.self){id in Button(id){modelID=id}}
                }label:{Image(systemName:"chevron.up.chevron.down")}.menuStyle(.borderlessButton)
                    .menuIndicator(.hidden).fixedSize().disabled(options.isEmpty && !isCodex)
            }
            Picker("推理级别",selection:$effort){
                Text("默认").tag("")
                ForEach(levels,id:\.self){Text($0).tag($0)}
            }
            Picker("方式",selection:$execute){Text("Plan").tag(false);Text("执行").tag(true)}.pickerStyle(.segmented)
            Text(execute ? "允许提出一项参数修改。核对模块、原值和新值后，由你决定是否应用。":"解释问题并给出可验证的操作步骤。")
                .font(.callout).foregroundStyle(.secondary)
            if !status.isEmpty {Text(status).font(.callout).textSelection(.enabled)}
        }.fixedSize(horizontal:false,vertical:true)
    }
    private var transcript:some View {
        ScrollViewReader{reader in
            ScrollView{
                if log.isEmpty {
                    StudioEmpty("从模型中的一个问题开始","sparkles","选择模块后点“插入节点参数”，或直接输入问题。发送前可以删改草稿。")
                        .frame(minHeight:238)
                }else{
                    VStack(alignment:.leading,spacing:15){
                        ForEach(log.indices,id:\.self){i in
                            let item=log[i]
                            VStack(alignment:.leading,spacing:9){
                                Text(item["question"].text).padding(10).frame(maxWidth:.infinity,alignment:.leading)
                                    .background(Color.accentColor.opacity(0.09),in:RoundedRectangle(cornerRadius:9))
                                HStack{
                                    Text(item["label"].text).font(.caption.weight(.medium)).foregroundStyle(.secondary)
                                    Spacer()
                                    Button("复制回答"){StudioFiles.copy(item["answer"].text)}.buttonStyle(.link)
                                }
                                Text(item["answer"].text).lineSpacing(3).fixedSize(horizontal:false,vertical:true)
                            }.textSelection(.enabled).id(i)
                        }
                    }
                }
            }.onChange(of:log.count){_,count in if count>0 {reader.scrollTo(count-1,anchor:.bottom)} }
        }
    }
    private var editReview:some View {
        let param=proposal["parameter"].text
        return HStack {
            VStack(alignment:.leading,spacing:4) {
                Text("待确认的修改 · \(target).\(param)").font(.headline)
                Text("\(proposal["before"].text) → \(proposal["after"].text) \(model.block["units"][param].text)").monospacedDigit()
            }
            Spacer()
            Button("忽略"){proposal = .null}
            Button("应用修改",action:apply)
        }.padding(10).background(.quaternary,in:RoundedRectangle(cornerRadius:8))
    }
    private var composer:some View {
        VStack(alignment:.leading,spacing:9){
            HStack{
                Button("插入节点参数",action:insert).disabled(model.selectedID==nil)
                Menu("常用问题"){
                    Button("解释参数"){prepend("请解释以下参数的物理含义、单位和相互关系。")}
                    Button("排查收敛"){prepend("请列出可能的收敛问题和逐项验证方法。")}
                    Button("设计敏感性分析"){prepend("请为这个模型设计敏感性分析，列出输出指标、采样方法和验证步骤。")}
                }.fixedSize()
                Spacer()
                Button("新对话"){clearConversation();draft="";snapshot = .null;target=""}
            }
            TextEditor(text:$draft).font(.body).padding(6).frame(height:108)
                .background(Color(nsColor:.textBackgroundColor),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).stroke(.separator))
            HStack{
                Text("附带最近 \(retained) 轮   ·   \(draft.utf16.count) / 12000").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("发送",action:send).keyboardShortcut(.return,modifiers:.command)
                    .buttonStyle(.borderedProminent).disabled(draft.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || draft.utf16.count>12000)
            }
        }
    }
    static func label(_ id:String)->String {
        switch id {case "Codex":"ChatGPT · Codex";case "GeminiCli":"Gemini API CLI";default:id+" API"}
    }
    private func clearConversation(){
        log=[];retained=0;proposal = .null;status="";model.failure=nil
    }
    private func configure(){
        clearConversation();serviceInfo=config;effort="";secret="";useEnvironment=false
        modelID=options.first ?? ""
        let binary=isCodex ? "codex":"gemini-api"
        let roots=["/opt/homebrew/bin","/usr/local/bin","/Applications/Codex.app/Contents/Resources",
                   FileManager.default.homeDirectoryForCurrentUser.child(".local/bin").path]
        path=model.assistantPaths[provider] ?? roots.map{$0+"/"+binary}.first{FileManager.default.isExecutableFile(atPath:$0)} ?? ""
    }
    private func prepend(_ text:String){draft=text+"\n"+draft}
    private func insert(){
        guard let id=model.selectedID else {return}
        let state=model.state
        model.perform("assistantContext",["id":.string(id),"state":state],label:"正在读取所选模块"){value in
            guard draft.utf16.count+value["text"].text.utf16.count+2<=12000 else {model.failure="所选参数过长，请缩短草稿";return}
            draft+=(draft.isEmpty ? "":"\n")+value["text"].text+"\n"
            target=value["editable"].flag ? id:"";snapshot=state;proposal = .null
        }
    }
    private func request(_ operation:String)->SJ {
        var req:SJ=["provider":.string(provider),"operation":.string(operation)]
        if cli {req["executable"] = .string(path)}
        if !isCodex {req["key"] = .string(useEnvironment ? ProcessInfo.processInfo.environment[variable] ?? "":secret)}
        return req
    }
    private func account(_ operation:String){
        clearConversation()
        model.perform("assistant",request(operation),label:operation=="login" ? "请在浏览器中完成授权":"正在查询账号"){data in status=data["status"].text}
    }
    private func fetchModels(){
        model.perform("assistant",request("models"),label:"正在获取可用模型"){reply in
            serviceInfo=reply
            if !options.contains(modelID) && !options.isEmpty {modelID=options[0]}
            effort="";status="可用模型 \(options.count) 个"
        }
    }
    private func send(){
        var input=request("ask")
        input["model"] = .string(modelID);input["effort"] = .string(effort)
        input["execute"] = .bool(execute)
        let question=draft.trimmingCharacters(in:.whitespacesAndNewlines)
        input["question"] = .string(question)
        input["history"] = .array(Array(log.suffix(retained)))
        proposal = .null
        model.perform("assistant",input,label:"等待所选服务回答"){reply in
            let label=[Self.label(provider),modelID.isEmpty ? "默认模型":modelID,effort.isEmpty ? "默认推理":effort,execute ? "执行":"Plan"].joined(separator:"   ·   ")
            log.append(["label":.string(label),"question":.string(question),"answer":reply["answer"]])
            retained=reply["retained"].int;draft=""
            if execute && !target.isEmpty && snapshot==model.state && model.selectedID==target {proposal=reply["proposal"]}
        }
    }
    private func apply(){
        guard let last=log.last,!proposal.isNull,execute,model.state==snapshot,model.selectedID==target else {
            model.failure="目标模块或原工程已变化，请重新核对";return
        }
        let input:SJ=["id":.string(target),"state":snapshot,"answer":last["answer"]]
        model.perform("assistantApply",input,label:"正在本地校验参数"){workspace in
            model.apply(workspace);proposal = .null;snapshot = .null;target=""
            status="已应用建议。可撤销本次修改。"
        }
    }
}
