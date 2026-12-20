"""Extend pinned coupling sources with a two-port microcirculation domain."""
from pathlib import Path
import shutil

def install(root,patch):
    shutil.copyfile(Path(__file__).resolve().parents[1]/"native/studio_bed.hpp",root/"apps/studio_bed.hpp")
    patch(root,"apps/multiscale.cpp",[
        ('    check(argc==3,','    if(argc==2&&std::string(argv[1])=="--studio-bed-version"){std::cout<<"STUDIO_BEDS_1\\n";return 0;}\n    check(argc==3,'),
        ('        }else if(kind=="1d"){','''        }else if(kind=="bed"){
            check(d["ports"].size()==2,"Invalid paired bed mapping");
            config_index.push_back(0);
            models.push_back(std::make_unique<StudioBed>(d["config"],s));
        }else if(kind=="1d"){'''),
        ('            else v.push_back(dynamic_cast<const Cardio1DAdapter&>(c.model(i)).network().volume());',
         '''            else if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i)))v.push_back(bed->storage_change_m3());
            else v.push_back(dynamic_cast<const Cardio1DAdapter&>(c.model(i)).network().volume());'''),
        ('            }else{\n                const auto& net=dynamic_cast<const Cardio1DAdapter&>(c.model(i)).network();',
         '''            }else if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i))){
                const auto name=ds[i]["config"]["name"].as<std::string>();
                bed->observe([&](const std::string& key,const std::string& kind,double value){
                    lumped<<c.time_s()<<','<<i<<','<<name<<'_'<<key<<','<<kind<<','<<value<<'\\n';
                });
            }else{
                const auto& net=dynamic_cast<const Cardio1DAdapter&>(c.model(i)).network();''')])
    patch(root,"apps/multiscale_periodic.hpp",[
        ('#pragma once','#pragma once\n#include "studio_bed.hpp"'),
        ('        if(auto* zero=dynamic_cast<const Cardio0DAdapter*>(&c.model(i))){\n            const auto& s=zero->state();',
         '''        if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i))){
            bed->observe([&](const std::string& key,const std::string& kind,double v){
                z.push(prefix+"bed_"+key,kind,v,kind=="pressure_pa"?a.pressure:kind=="volume_m3"?a.volume:a.flow);
            });
        }else if(auto* zero=dynamic_cast<const Cardio0DAdapter*>(&c.model(i))){
            const auto& s=zero->state();'''),
        ('        else {\n            const auto& one=dynamic_cast<const Cardio1DAdapter&>(c.model(i));',
         '''        else if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i)))volume+=bed->storage_change_m3();
        else {
            const auto& one=dynamic_cast<const Cardio1DAdapter&>(c.model(i));'''),
        ('        if(dynamic_cast<const Cardio0DAdapter*>(&c.model(i))){',
         '''        if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i))){
            bed->observe([&](const std::string& key,const std::string&,double){
                label(prefix+"bed_"+key,d,ds[i]["config"]["name"].as<std::string>());
            });
        }else if(dynamic_cast<const Cardio0DAdapter*>(&c.model(i))){'''),
        ('            }else continue; // direct storage is not a native integration backend',
         '''            }else if(dynamic_cast<const StudioBed*>(&accepted.model(i))){
                count=1;kind="bed";
            }else continue; // direct storage is not a native integration backend''')])

    shutil.copyfile(Path(__file__).resolve().parents[1]/"native/studio_history.hpp",root/"apps/studio_history.hpp")
    patch(root,"include/eoncardiocoupling/periodic.hpp",[
        ('    Vector state_abs;','    std::function<StepReport(Coupler&,double,double,const Options&)> studio_step;\n    Vector state_abs;'),
        ('try{r=trial.step_with_retry(dt,std::min(dt,p.min_step_s),o);}',
         'try{r=p.studio_step?p.studio_step(trial,stop,phase_duration/nominal_count,o):trial.step_with_retry(dt,std::min(dt,p.min_step_s),o);}')])
    patch(root,"apps/multiscale_periodic.hpp",[
        ('    const auto physical=observe(c,ds.size(),a);', '''    StudioStepper controller(s,out);
    if(s["adaptive"])p.studio_step=[&](Coupler& trial,double stop,double nominal,const Options& options){
        return controller.step(trial,stop,nominal,options);
    };
    const auto physical=observe(c,ds.size(),a);'''),
        ('    grid.close();','    controller.finish();\n    grid.close();'),
        ('count=1;kind="bed";','count=s["adaptive"]?2:1;kind="bed";')])
    patch(root,"apps/multiscale.cpp",[
        ('    check(argc==3,','    if(argc==2&&std::string(argv[1])=="--studio-variable-version"){std::cout<<"STUDIO_VARIABLE_1\\n";return 0;}\n    check(argc==3,'),
        ('    std::size_t count=0,windows=', '''    StudioStepper controller(s,out);
    std::size_t count=0,windows='''),
        ('try{r=c.step_with_retry(h,std::min(h,1e-9),options,18);}',
         'try{r=controller.step(c,target,end/windows,options);}'),
        ('    interfaces.close();','    controller.finish();\n    interfaces.close();')])

def reuse_mesh(one,patch):
    # The existing per-clone-family pool restores committed vessel and
    # junction state and never releases a pending trial to the pool.
    patch(one,"CoupledNetwork.cpp",[
        ("if(cuff->enabled())pool=std::make_shared<Pool>();",
         "pool=std::make_shared<Pool>(); // Studio: reuse ordinary network meshes too")])

def compiler(path,patch):
    patch(path.parent,path.name,[
        ('def validate_settings(settings):', 'def validate_settings(settings,cuff=None):'),
        ('set(defaults)|{"periodic","coupling"}', 'set(defaults)|{"periodic","coupling","adaptive","study_substeps"}'),
        ('settings=validate_settings({k:v for k,v in raw.items() if k!="cuff"})',
         'settings=validate_settings({k:v for k,v in raw.items() if k!="cuff"},cuff)'),
        ('        if k in ("periodic","coupling"): continue','''        if k=="study_substeps":
            require(cuff is None and "adaptive" not in settings and type(v) is int and 2<=v<=512,"invalid study substeps")
            continue
        if k=="adaptive":
            require(cuff is None and isinstance(v,dict) and set(v)=={"pressure_abs_pa","volume_abs_m3","relative"},"invalid adaptive options or cuff protocol")
            for field in ("pressure_abs_pa","volume_abs_m3"):number(v[field],field,True)
            number(v["relative"],"relative")
            require(0<=v["relative"]<=.1,"invalid adaptive relative tolerance")
            continue
        if k in ("periodic","coupling"): continue'''),
        ('    nd, endpoints, total_cells = {},[],0','''    beds={}
    nd, endpoints, total_cells = {},[],0'''),
        ('        require(isinstance(t,str) and t in CATALOG,"unsupported module "+str(t))','''        if t in ("BC_pairedMultiWK","BC_pairedTree"):
            params=n.get("params")
            require(isinstance(params,dict) and "name" not in params and "type" not in params,"invalid paired bed")
            for field in ("Pa0","Pv0"):number(params.get(field),field)
            if t=="BC_pairedTree":
                for field in ("root","cutoff"):number(params.get(field),field,True)
                require(params["root"]>=params["cutoff"],"invalid tree radii")
            else:
                require(isinstance(params.get("sections"),list) and 1<=len(params["sections"])<=64,"invalid bed modes")
            beds[i]=dict(params,name=i,type=t[3:])
            nd[i]=(t,"0d",["in","out"],params)
            endpoints.extend([(i,"in"),(i,"out")])
            continue
        require(isinstance(t,str) and t in CATALOG,"unsupported module "+str(t))'''),
        ('        if js:explicit_initial.add(j)','''        if js:explicit_initial.add(j)
        for name,side in a:
            if name not in beds:continue
            require(len(ps)==2 and len(b)==1,"bed must have an exclusive vascular connection")
            vessel,end=b[0]
            vein=nd[vessel][0]=="Vein1D"
            require((side=="in" and end=="out" and not vein) or
                    (side=="out" and end=="in" and vein),"paired bed facing wrong vessel end")
            pinit[j]=beds[name]["Pa0" if side=="in" else "Pv0"]'''),
        ('        if d=="0d":\n            cfg={**{k:settings[k] for k in _inputs["global"]}', '''        if ids[0] in beds:
            require(len(ids)==1 and len(relevant)==2,"invalid paired bed domain")
            ports=[]
            for side in ("in","out"):
                j=nets.find((ids[0],side))
                jp[j].append({"model":k,"port":len(ports)})
                ports.append(jnames[j])
            compiled.append({"dimension":"bed","config":beds[ids[0]],"ports":ports})
            continue
        if d=="0d":
            cfg={**{k:settings[k] for k in _inputs["global"]}'''),
        ('    storage_index={}', '''    if beds:
        connected=Union(list(nd))
        for ps in groups.values():
            for name,port in ps[1:]:connected.join(ps[0][0],name)
        require(len({connected.find(name) for name in nd})==1,"动静脉负载、血管树和 0D 回路须实际相连")
        if "periodic" in settings:
            extra=sum(4+2*len(b.get("sections",[])) for b in beds.values())
            require((4*total_cells+10*len(nodes)+len(endpoints)+extra)*p["phases"]<=2000000,"bed channel budget")
    storage_index={}''')])
