"""Change only solver input readers in a scratch checkout. No Studio key lists."""
from pathlib import Path
import json
import shutil
import runpy
import sys
import tempfile
import subprocess

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/"packaging"))
from stage_editors import stage,replace

zero,one,compiler=map(Path,sys.argv[1:4])
with tempfile.TemporaryDirectory() as folder:
    root=Path(folder)
    src=root/"zero"
    for item in ("src","include","examples","gui","validation/lechuga/cases","validation/replay/sharma-sinus","experimental/transient-api/cases"):
        shutil.copytree(zero/item,src/item)
    vessel=root/"one/Artery.cpp"
    vessel.parent.mkdir()
    shutil.copyfile(one/"Artery.cpp",vessel)
    (vessel.parent/"examples").mkdir()
    for name in ("singleTree","pairedTree","multiWK","pairedMultiWK"):
        shutil.copyfile(one/"examples"/(name+".yaml"),vessel.parent/"examples"/(name+".yaml"))
    replace(src/"src/config.cpp",'else if (type == "R") m.fields({"type","name","from","to","R","K"});',
            'else if (type == "R") m.fields({"type","name","from","to","R","K","lossOffset"});')
    replace(src/"src/config.cpp",'b.k = m.optional("K");',
            'b.k = m.optional("K"); if(type=="R") b.k+=m.optional("lossOffset");')
    replace(vessel,'    Cf = -2*(gamma_profile+2)*M_PI*mu/rho;',
            '    Cf = -2*(gamma_profile+2)*M_PI*mu/rho * node["frictionScale"].as<double>(1.25);')
    replace(vessel,'    mu = bloodMaterial["mu"] ? bloodMaterial["mu"].as<double>() : 4.0e-3;',
            '    mu = bloodMaterial["mu"] ? bloodMaterial["mu"].as<double>() : 4.0e-3;\n'
            '    mu *= bloodMaterial["muScale"] ? bloodMaterial["muScale"].as<double>() : 1.0;')
    engine=root/"engine"
    (engine/"native").mkdir(parents=True)
    graph=engine/"native/multiscale_graph.py"
    shutil.copyfile(compiler,graph)
    stage(src,engine,root/"one")
    static=engine/"gui/static"
    study=runpy.run_path(str(engine/"gui/parameter_study.py"))
    check=runpy.run_path(str(engine/"gui/server.py"))["checked"]
    defaults=[]
    check({"hr":75,"modules":[{"name":"sample","type":"R","from":"A","to":"B","R":1}]},defaults)
    assert "lossOffset" in defaults[0]
    config=json.loads((static/"multiscale-example.json").read_text())
    for node in config["nodes"]:
        if node["type"]=="R":
            node["params"]["lossOffset"]=.2
            study["parameter_container"](node,"lossOffset")
        if node["type"]=="Vessel1D":
            node["params"]["frictionScale"]=1.4
            study["parameter_container"](node,"frictionScale")
    config["settings"]["muScale"]=1.1
    result=runpy.run_path(str(graph))["compile_graph"](config)
    assert '"muScale": 1.1' in json.dumps(result["domains"])
    assert '"lossOffset": 0.2' in json.dumps(result)
    assert '"frictionScale": 1.4' in json.dumps(result)
    # Use the actual staged JS modules, including the study and assistant paths.
    subprocess.run(["node","--input-type=module","-e",r"""
        import assert from "node:assert/strict";
        import {schema} from "./reflected.js";
        import {parameters,candidate} from "./zero_math.js";
        import {collectParameters} from "./parameter_study.js";
        import {bindAssistant} from "./parameter_model.js";
        import {parameterLabels} from "./network_editor.js";
        import {makeModule,issues,fromConfig} from "./model.js";
        const r={...makeModule("R"),name:"sample",from:"A",to:"B",lossOffset:.2};
        const cfg={hr:75,modules:[{name:"A",type:"Pressure",P:10},{name:"B",type:"Pressure",P:5},r]};
        assert.ok(!issues(fromConfig(cfg)).some(s=>s.includes("lossOffset")));
        const p=parameters(cfg).find(x=>x.key==="lossOffset");
        assert.equal(candidate(cfg,[{...p,low:0,high:1}],[.7]).modules[2].lossOffset,.7);
        const v=schema.mixed.Vessel1D.defaults;
        assert.equal(v.frictionScale,1.25);
        assert.equal(parameterLabels.frictionScale,"frictionScale");
        const list=collectParameters({nodes:[{id:"tube",type:"Vessel1D",params:v},{id:"a",type:"R",params:r}]});
        assert.ok(list.some(x=>x.key==="frictionScale")&&list.some(x=>x.key==="lossOffset"));
        assert.ok(!list.some(x=>x.key==="M"));
        assert.ok(list.some(x=>x.node==="@global"&&x.key==="muScale"&&x.initial===1));
        globalThis.window={};
        bindAssistant(true);
        assert.ok(window.studioInputs(r,r).some(p=>p.key==="lossOffset"));
        bindAssistant(false);
        assert.ok(window.studioInputs({type:"Vessel1D"},v).some(p=>p.key==="frictionScale"));
        console.log("Solver-only changes reached schema, editors, studies, AI and mixed manifest");
    """],cwd=static,check=True)
