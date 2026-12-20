"""Bind all consumers to the same compiled parameter description during staging."""
from pathlib import Path
import hashlib
import json
from reflect_parameters import generate


def replace(file, old, new):
    text=file.read_text(encoding="utf-8")
    if text.count(old)!=1:
        raise ValueError(f"Upstream {file.name} changed at {old[:60]}")
    file.write_text(text.replace(old,new),encoding="utf-8")


def block(file, start, stop, value):
    text=file.read_text(encoding="utf-8")
    i=text.index(start)
    replace(file,text[i:text.index(stop,i)],value)


# The catalogs are part of the immutable runtime index. Never derive permission
# to edit or optimize a field from arbitrary keys in a user-supplied document.
LOAD='''_inputs=json.loads((Path(__file__).resolve().parents[1]/"parameters.json").read_text(encoding="utf-8"))
def _valid_scalar(spec,value):
    if type(value) not in (int,float) or not math.isfinite(value):return False
    if spec["type"]=="integer" and type(value) is not int:return False
    return value>0 if spec["domain"]=="positive" else value>=0 if spec["domain"]=="nonnegative" else True

'''


def server_hooks(gui):
    server=gui/"server.py"
    block(server,'STORAGE = "Vinit','def unique(',LOAD)
    block(server,'        if not isinstance(m, dict) or not isinstance(m.get("type")','        check_fields(m, allowed', '''        if not isinstance(m,dict) or not isinstance(m.get("type"),str):
            raise ValueError("模块需要有效类型")
        key=m["type"]
        if "/" in key:raise ValueError("模块类型无效")
        if key=="Chamber":
            if not isinstance(m.get("activation"),str):raise ValueError("心腔需要激活方式")
            key+="/"+m["activation"]
        fields=_inputs["zero"].get(key)
        if not fields:raise ValueError(f"模块 {i+1} 的类型或激活方式不受支持")
        allowed=set(fields)
        optional={k for k,d in fields.items() if d["optional"]}
''')
    block(server,'        keys = {"label", "sn", "tn", "M", "L", "h0", "E"}',
          '        check(type(v["M"])', '''        kind="Vein1D" if "vesselType" in v else "TaperedVessel1D" if "Rp" in v or "Rd" in v else "Vessel1D"
        fields=_inputs["mixed"][kind]["fields"]
        extra={"label","sn","tn","inlet","outletType"}
        if kind=="Vein1D":
            check(v["vesselType"]=="vein" and v.get("Pd",0)==0)
            extra.update(("vesselType","Pd"))
        elif kind=="TaperedVessel1D":
            check(v.get("wellBalancedArtery") is True)
            extra.add("wellBalancedArtery")
        check({"sn","tn"}<=set(v) and set(v)<=extra|set(fields))
        for key,desc in fields.items():
            check((desc["optional"] and key not in v) or _valid_scalar(desc,v.get(key)), "无效血管参数 "+key)
''')
    replace(server, "def unique(pairs):", 'SETTINGS.update(_inputs["global"])\n\ndef unique(pairs):')
    replace(server,'set(blood) == {"rho", "mu", "sigma"}','set(blood) == set(_inputs["blood"]) | {"sigma"}')
    study=gui/"parameter_study.py"
    block(study,"PARAMETERS = {","MAX_PARAMETERS=",LOAD+'''def _fields(kind):
    return _inputs["shared"] if kind=="@global" else _inputs["mixed"].get(kind,{}).get("fields",{})

def _study_nodes(doc):
    result={n["id"]:n for n in doc["nodes"]}
    require("@global" not in result,"Reserved global parameter selector")
    result["@global"]={"type":"@global","params":doc.get("settings",{})}
    return result

''')
    source=study.read_text(encoding="utf-8")
    for name,count in (("graph",3),("result",1)):
        index='nodes={n["id"]:n for n in '+name+'["nodes"]}'
        if source.count(index)!=count:raise ValueError("Upstream study node lookup changed")
        source=source.replace(index,"nodes=_study_nodes("+name+")")
    study.write_text(source,encoding="utf-8")
    replace(study,"result=copy.deepcopy(graph);nodes=_study_nodes(result)",
            'result=copy.deepcopy(graph);result.setdefault("settings",{});nodes=_study_nodes(result)')
    replace(study,'        parameter_container(nodes[p["node"]],p["key"],p.get("vessel"))[p["key"]]=x',
            '''        parameter_container(nodes[p["node"]],p["key"],p.get("vessel"))[p["key"]]=x
        if p["node"]=="@global":
            for item in result["nodes"]:
                if item["type"]!="Network1D":continue
                cfg=item["params"]["config"]
                if p["key"] in cfg.get("blood",{}):cfg["blood"][p["key"]]=x
                if p["key"]=="hr" and "Period" in cfg.get("solver",{}):cfg["solver"]["Period"]=60/x''')
    replace(study,'        require(key in PARAMETERS.get(node.get("type"),()),"Unsupported module parameter")',
            '        kind=node.get("type")')
    block(study,'        require(key in PARAMETERS[kind]', '    return target', '''    spec=_fields(kind).get(key)
    require(spec and spec["study"],"Unsupported study parameter")
    require(key in target or spec["optional"],"Missing required input")
    require(_valid_scalar(spec,target.get(key,spec.get("default"))),"Invalid study parameter")
''')
    replace(study,'def parameter_name(p):','''def study_field(node,target,key,vessel):
    kind=node["type"] if vessel is None else ("Vein1D" if target.get("vesselType")=="vein" else "TaperedVessel1D" if "Rp" in target else "Vessel1D")
    return _fields(kind)[key]

def parameter_name(p):''')
    replace(study,'        x=number(container[key]);lo=number(p["lower"]);hi=number(p["upper"])',
            '''        spec=study_field(n,container,key,vessel)
        x=number(container.get(key,spec.get("default")));lo=number(p["lower"]);hi=number(p["upper"])''')
    replace(study,'0<lo<=x<=hi and lo<hi','_valid_scalar(spec,lo) and lo<=x<=hi and lo<hi')
    replace(study,"Bounds must be positive and contain baseline","Bounds must respect the parameter domain and contain baseline")
    replace(study,'    return [number(parameter_container(nodes[p["node"]],p["key"],p.get("vessel"))[p["key"]]) for p in params]',
            '''    def read(p):
        node,key,vessel=nodes[p["node"]],p["key"],p.get("vessel")
        target=parameter_container(node,key,vessel)
        return number(target.get(key,study_field(node,target,key,vessel).get("default")))
    return [read(p) for p in params]''')


def compiler_hooks(file):
    before=hashlib.sha256(file.read_bytes()).hexdigest()
    block(file,"CATALOG = {","def catalog():",LOAD+'''_models=_inputs["mixed"]
CATALOG={k:(m["dimension"],m["ports"],m["defaults"]) for k,m in _models.items() if not m.get("importOnly")}
''')
    block(file,'    return {**{k: {"dimension": d','def require(','''    return _models

''')
    replace(file,'require(set(defaults)<=set(v),','require(all(k in v or f["optional"] for k,f in _models[kind]["fields"].items()),')
    replace(file,'params={k:v[k] for k in defaults}','params={k:v.get(k,d) for k,d in defaults.items()}')
    replace(file,'number(v,i+"."+k,k not in ("P","P_pa","Pd","V0"))',
            'require(_valid_scalar(_models[t]["fields"][k],v),"invalid "+i+"."+k)')
    replace(file,'                if kind=="C":','''                for key,field in _models[kind]["fields"].items():
                    if field["optional"] and params.get(key,field["default"])!=field["default"]:
                        raise ValueError("直接接口使用简化储血方程，无法使用 "+kind+"."+key+"，请在接口与储血腔之间接入物理支路")
                if kind=="C":''')
    # Top-level physical inputs use the same names in the solver domains and
    # the graph. Keep numerical controls in their respective solver contracts.
    replace(file,'settings={**{"rho":1060.,"mu":.004,"hr":75.,"cfl":.5}',
            'settings={**{k:d["default"] for k,d in _inputs["shared"].items()},"cfl":.5')
    replace(file,'set(blood)<= {"rho","mu","sigma"}','set(blood)<=set(_inputs["blood"])|{"sigma"}')
    replace(file,'for key in ("rho","mu"):','for key in _inputs["blood"]:')
    replace(file,'set(settings)<= {"hr","duration_s","macro_dt_s","max_0d_dt_s","rho","mu","cfl",',
            'set(settings)<=set(_inputs["shared"])|{"duration_s","macro_dt_s","max_0d_dt_s","cfl",')
    replace(file,'settings = {"hr":75.,"duration_s":.02,"macro_dt_s":.0004,"max_0d_dt_s":.0002,"rho":1060.,"mu":.004,',
            'settings = {**{k:d["default"] for k,d in _inputs["shared"].items()},"duration_s":.02,"macro_dt_s":.0004,"max_0d_dt_s":.0002,')
    replace(file,'        else: number(v,k,k!="initial_pressure_pa")',
            '''        elif k in _inputs["shared"]:require(_valid_scalar(_inputs["shared"][k],v),"invalid "+k)
        else: number(v,k,k!="initial_pressure_pa")''')
    replace(file,'cfg={"blood":{"rho":settings["rho"],"mu":settings["mu"],"sigma":.5}',
            'cfg={"blood":{**{k:settings[k] for k in _inputs["blood"]},"sigma":.5}')
    replace(file,'cfg={"hr":settings["hr"],"integrator":settings["integrator"],"modules":[]}',
            'cfg={**{k:settings[k] for k in _inputs["global"]},"integrator":settings["integrator"],"modules":[]}')
    sums=file.with_name("SHA256SUMS")
    if sums.exists():
        replace(sums,before+"  "+file.name,hashlib.sha256(file.read_bytes()).hexdigest()+"  "+file.name)


def zero_hooks(static):
    model=static/"model.js"
    replace(model,'function checkModule(m, s, fail) {','''import {globalFields,zeroFields} from "./parameter_model.js";
function checkModule(m, s, fail) {''')
    replace(model,"  const required = Object.keys(defaults.get(t)), optional = [], fields = ['type','name'];",
            '''  const descriptors=zeroFields(m),required=[],optional=[],fields=['type','name'];
  for(const [key,desc] of Object.entries(descriptors))
    if(desc.type!=="text")(desc.optional?optional:required).push(key);''')
    # Remove redundant lists, retaining variant-specific physical checks.
    for line in model.read_text(encoding="utf-8").splitlines():
        if "optional.push(" in line or "required.push(" in line:
            replace(model,line+"\n","")
    block(model,"    const positive = ['C','Ep'",'    if (!Number.isFinite(m[k]))', '''    const positive = descriptors[k].domain==="positive";
    const signed = descriptors[k].domain==="signed";
''')
    replace(model,'if (!keys.includes(k)) errors.push(\'未知设置 \' + k);',
            "if (!keys.includes(k)&&!Object.hasOwn(globalFields,k)) errors.push('未知设置 ' + k);")
    replace(model,"} else fail('请选择心腔激活函数 activation');",
            """} else if(!Object.keys(descriptors).length)fail("请选择心腔激活函数 activation");
    else if(!rk4)fail("该激活方式需要 RK4");""")
    inspector=static/"inspector.js"
    block(inspector,"  const defaults = settings ? solverDefaults", "  const current = key",'''  const reflected=settings?globalFields:zeroFields(data);
  const defaults=Object.assign(settings?{...solverDefaults}:{},Object.fromEntries(Object.entries(reflected).filter(([,p])=>p.optional).map(([k,p])=>[k,p.default])));
  const shown=new Set();
''')
    replace(inspector,'export function renderInspector(','''import {globalFields,zeroFields,activations} from "./parameter_model.js";
for(const a of activations)choices.activation[1][a]??=a;
export function renderInspector(''')
    replace(inspector,'  function field(key) {','''  function field(key) {
    if(!settings && !Object.hasOwn(reflected,key))return "";
    shown.add(key);''')
    replace(inspector,"'+preview(data,hr)+'","'+(Object.hasOwn(reflected,'Ep')?preview(data,hr):'')+'")
    replace(inspector,"      delete next.Pactive;",'''      const allowed=zeroFields(next);
      for(const k of Object.keys(reflected))if(!Object.hasOwn(allowed,k))delete next[k];
      delete next.Pactive;''')
    replace(inspector,": fields[key];",": fields[key]??[key];")
    replace(inspector,"  panel.innerHTML = parts.join('');",'''  const extra=Object.keys(reflected).filter(k=>reflected[k].type!=="text"&&!shown.has(k));
  if(extra.length)section("求解器参数",extra);
  panel.innerHTML = parts.join('');''')
    replace(static/"app.js","window.studioZeroNode=id=>",'''import {globalFields,zeroFields,bindAssistant,validValue} from "./parameter_model.js";
bindAssistant(true,()=>graph.settings);
window.studioZeroNode=id=>''')
    replace(static/"app.js","next.settings.hr=config.hr;",
            "for(const k of Object.keys(globalFields))if(Object.hasOwn(config,k))next.settings[k]=config[k];")
    replace(static/"app.js",'!Object.hasOwn(node.data,k)||node.data[k]!==before||!Number.isFinite(after)',
            '''!validValue(zeroFields(node.data)[k],after)||(node.data[k]??zeroFields(node.data)[k].default)!==before''')


def mixed_hooks(static):
    study=static/"parameter_study.js"
    block(study,"const PARAMETERS={","const MAX_PARAMETERS=",'''import {mixedFields,rangeFor,validValue} from "./parameter_model.js";
''')
    block(study,'            for(const key of PARAMETERS[kind]', '            }\n        };', '''            for(const [key,spec] of Object.entries(mixedFields(kind))){
                const x=params?.[key]??(spec.optional?spec.default:undefined);
                if(!spec.study||!validValue(spec,x))continue;
                result.push({node:n.id,key,spec,initial:x,...(vessel?{vessel}:{})});
''')
    block(study,'                lo.value=parameters[i].initial*','                hi.value=parameters[i].initial*(1+percent/100);',
          '                [lo.value,hi.value]=rangeFor(parameters[i],percent/100);')
    replace(study,'                hi.value=parameters[i].initial*(1+percent/100);','')
    replace(study,'lo.valueAsNumber>0&&lo.valueAsNumber<=parameters[i].initial',
            'validValue(parameters[i].spec,lo.valueAsNumber)&&lo.valueAsNumber<=parameters[i].initial')
    replace(study,'lo.value=x*.7;hi.value=x*1.3;', '[lo.value,hi.value]=rangeFor(p,.3);')
    replace(study,'lower>0&&lower<=p.initial','validValue(p.spec,lower)&&lower<=p.initial')
    replace(study,'参数边界必须为正且包含基线','参数边界须符合取值范围且包含基线')
    replace(study,'范围须为正并包含基线','范围须符合参数定义并包含基线')
    replace(study,'    for(const n of graph.nodes){','''    for(const n of [...graph.nodes,{id:"@global",type:"@global",params:graph.settings}]){''')
    model=static/"multiscale_model.js"
    replace(model,'export const defaultSettings={hr:75,duration_s:.02,macro_dt_s:.0004,max_0d_dt_s:.0002,rho:1060,mu:.004,',
            '''import {mixedFields} from "./parameter_model.js";
const physicalDefaults=Object.fromEntries(Object.entries(mixedFields("@global")).map(([k,f])=>[k,f.default]));
export const defaultSettings={...physicalDefaults,duration_s:.02,macro_dt_s:.0004,max_0d_dt_s:.0002,''')
    nw=static/"network_editor.js"
    replace(nw,'fieldsOnly(blood,["rho","mu","sigma"])','fieldsOnly(blood,[...Object.keys(bloodFields),"sigma"])')
    replace(nw,'for(const k of ["rho","mu"])','for(const k of Object.keys(bloodFields))')
    replace(nw,'export function validateVesselParams(','''import {bloodFields,validValue,mixedFields} from "./parameter_model.js";
export function validateVesselParams(''')
    replace(nw,'(k==="Pd"||v>0)','validValue(mixedFields(kind)[k],v)')
    replace(nw,'const params=Object.fromEntries(keys.map(k=>[k,v[k]]));',
            '''const params=Object.fromEntries(keys.map(k=>[k,Object.hasOwn(v,k)?v[k]:
            (mixedFields(kind)[k].optional?mixedFields(kind)[k].default:undefined)]));''')
    replace(nw,'export function geometrySummary(','''for(const kind of ["Vessel1D","TaperedVessel1D","Vein1D"])
    for(const [k,f] of Object.entries(mixedFields(kind)))parameterLabels[k]??=f.label?k+" · "+f.label+(f.unit&&f.unit!=="1"?" ("+f.unit+")":""):k;
export function geometrySummary(''')
    file=static/"multiscale.js"
    replace(file,'const catalog=await fetchJson("multiscale-catalog.json");',
            '''import {bindAssistant,validValue,mixedFields} from "./parameter_model.js";
bindAssistant(false,()=>graph.settings);
const catalog=await fetchJson("multiscale-catalog.json");''')
    replace(file,'if(!Object.hasOwn(params,k)||params[k]!==before||!Number.isFinite(after)||["sn","tn"].includes(k))return false;',
            '''const kind=vessel?(params.vesselType==="vein"?"Vein1D":"Rp" in params?"TaperedVessel1D":"Vessel1D"):n.type;
    const spec=mixedFields(kind)[k];
    if(!validValue(spec,after)||(params[k]??spec.default)!==before)return false;''')
    replace(file,'import {bindAssistant,validValue,mixedFields}', 'import {withBlood} from "./tree_model.js";\nimport {bindAssistant,validValue,mixedFields}')
    replace(file,'treeLab(n,graph.settings,catalog,post,(next,aliases)=>','treeLab(n,graph.settings,catalog,post,(next,aliases,blood)=>')
    replace(file,'restoreGraph(replaceTree(graph,n,next,catalog,aliases),catalog)','restoreGraph(withBlood(replaceTree(graph,n,next,catalog,aliases),blood),catalog)')
    replace(file,'        else if(!["P","Pd","P_pa","V0"].includes(k)&&after<=0)return false;','')


def bind(engine,source,one,compiler):
    native=engine/"native/multiscale_graph.py"
    schema=generate(source,one,compiler,engine)
    gui=engine/"gui"
    static=gui/"static"
    (static/"reflected.js").write_text("// Generated by the build-host C++20 reflector.\nexport const schema="+
        json.dumps(schema,ensure_ascii=False,allow_nan=False)+";\n",encoding="utf-8")
    (static/"multiscale-catalog.json").write_text(json.dumps(schema["mixed"],indent=2),encoding="utf-8")
    import outlets
    server_hooks(gui)
    outlets.hooks(gui,replace,block)
    zero_hooks(static)
    mixed_hooks(static)
    import canvas_hooks
    canvas_hooks.hooks(gui,replace)
    import unified_hooks
    unified_hooks.hooks(gui,replace)
    import selection_hooks
    selection_hooks.hooks(gui,replace)
    import unit_hooks
    unit_hooks.hooks(gui,replace)
    import result_hooks
    result_hooks.hooks(gui,replace)
    if native.exists():
        compiler_hooks(native)
