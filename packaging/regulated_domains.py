"""Extend the pinned mixed solver after its Studio bed and driver overlays."""
from pathlib import Path
import shutil


def install(root, patch):
    native = Path(__file__).resolve().parents[1] / "native"
    app = root / "apps"
    (app / "regulation").mkdir(exist_ok=True)
    for name in ("studio_feedback.hpp", "regulation/PeripheralRegulation.hpp", "regulation/RegulationConfig.hpp"):
        shutil.copyfile(native / name, app / name)
    shutil.copyfile(native / "studio_cardiac.hpp", root / "include/eoncardiocoupling/studio_cardiac.hpp")

    # Read only the two accepted half steps for adaptive regulation. Moving
    # the first report adds no copy of mesh state to the coupling solver.
    patch(root, "include/eoncardiocoupling/coupling.hpp", [
        ("struct StepReport {", """struct StepReport {
    double studio_mid_s=0.;
    Vector studio_mid_pressure;
    Matrix studio_mid_volume;"""),
        ("class Coupler {", "class Coupler {\n    friend class StudioFeedback;")])
    patch(root, "src/coupling.cpp", [
        ("            return publish(std::move(second), models_, pressure_, time_);",
         """            g.studio_mid_s=mid;
            g.studio_mid_pressure=std::move(first.report.pressure_pa);
            g.studio_mid_volume=std::move(first.report.inward_volume_m3);
            return publish(std::move(second), models_, pressure_, time_);""")])
    patch(root, "include/eoncardiocoupling/cardio0d_adapter.hpp", [
        ('#include <eoncardio0d/cardio.hpp>', '#include <eoncardio0d/cardio.hpp>\n#include "studio_cardiac.hpp"'),
        ('    eon::cardio::Config cfg_;', '''    friend class StudioFeedback;
    StudioCardiac studio_cardiac_;
    eon::cardio::Config cfg_;'''),
        ("    double storage_change_m3() const;",
         """    double storage_change_m3() const;
    void studio_resistance(const std::string& name,double value);""")])
    patch(root, "src/cardio0d_adapter.cpp", [
        ('    auto cfg=cfg_;auto next_state=state_;double external=external_;',
         '''    auto cardiac=studio_cardiac_;
    auto cfg=cfg_;auto next_state=state_;double external=external_;'''),
        ('            auto sum=[&](const auto& c) {', '''            cardiac.sample(time,dt,next_state,next,q);
            auto sum=[&](const auto& c) {'''),
        ('    state_=std::move(next_state);cfg_=std::move(cfg);external_=external;time_=steps.end;last_substeps_=steps.count;',
         '''    studio_cardiac_=std::move(cardiac);
    state_=std::move(next_state);cfg_=std::move(cfg);external_=external;time_=steps.end;last_substeps_=steps.count;'''),
        ("Vector Cardio0DAdapter::advance(double t,double h,const Vector& p)",
         """void Cardio0DAdapter::studio_resistance(const std::string& name,double value){
    if(!std::isfinite(value)||value<=0.)throw std::invalid_argument("Invalid outlet resistance");
    for(auto& b:cfg_.branches)if(b.name==name){
        b.r=value;
        identity_=config_identity(cfg_,ports_,max_h_);
        return;
    }
    throw std::invalid_argument("Unknown outlet branch");
}
Vector Cardio0DAdapter::advance(double t,double h,const Vector& p)""")])
    patch(root, "apps/multiscale.cpp", [
        ("    check(argc==3,", r'''    if(argc==2&&fs::path(argv[1])=="--studio-regulation-version"){std::cout<<"STUDIO_REGULATION_1\n";return 0;}
    check(argc==3,'''),
        ('''            check(d["ports"].size()==2,"Invalid paired bed mapping");
            config_index.push_back(0);
            models.push_back(std::make_unique<StudioBed>(d["config"],s));''',
         '''            config_index.push_back(0);
            models.push_back(std::make_unique<StudioBed>(d["config"],s));
            check(d["ports"].size()==models.back()->port_count(),"Invalid bed mapping");'''),
        ("    fs::create_directories(out);", '''    fs::create_directories(out);
    StudioFeedback feedback(c,ds,s,doc,out);'''),
        ("ds,s,out,zero_configs,config_index,options);", "ds,s,out,zero_configs,config_index,options,feedback);"),
        ("    auto external=[&](std::size_t i){", """    auto external=[&](std::size_t i){
        if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i)))return bed->other_external_inward_m3();"""),
        ('            const auto after=inventory();check(r.end_s<=target&&r.end_s>r.start_s,"invalid accepted clock");',
         '''            const auto after=inventory();check(r.end_s<=target&&r.end_s>r.start_s,"invalid accepted clock");
            feedback.accept(c,r);'''),
        ("    controller.finish();", "    controller.finish();feedback.finish();")])
    patch(root, "include/eoncardiocoupling/periodic.hpp", [
        ("    std::function<StepReport(Coupler&,double,double,const Options&)> studio_step;",
         """    std::function<StepReport(Coupler&,double,double,const Options&)> studio_step;
    std::function<void(Coupler&,const StepReport&)> studio_feedback;"""),
        ("                if(on_accepted_window)on_accepted_window(trial,r,k+1,j+1,w+1);",
         """                if(on_accepted_window)on_accepted_window(trial,r,k+1,j+1,w+1);
                if(p.studio_feedback)p.studio_feedback(trial,r);"""),
        ("        if(report.converged)break;", """        // Waveform stability is not convergence of an intermittent slow load.
        if(report.converged&&!p.studio_feedback)break;""")])
    patch(root, "apps/multiscale_periodic.hpp", [
        ('#include "studio_bed.hpp"', '#include "studio_feedback.hpp"'),
        ("else if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i)))volume+=bed->storage_change_m3();",
         """else if(auto* bed=dynamic_cast<const StudioBed*>(&c.model(i))){
            volume+=bed->storage_change_m3();other+=bed->other_external_inward_m3();
        }"""),
        ("& config_index,const Options& o){", "& config_index,const Options& o,StudioFeedback& feedback){"),
        ("    StudioStepper controller(s,out);", """    StudioStepper controller(s,out);
    if(feedback.active())p.studio_feedback=[&](Coupler& trial,const StepReport& r){feedback.accept(trial,r);};"""),
        ("    controller.finish();", "    controller.finish();feedback.finish();")])


def compiler(path, patch):
    """Single-port loads face one external outlet and own no 0D pressure node."""
    patch(path.parent, path.name, [
        ('        if t in ("BC_pairedMultiWK","BC_pairedTree"):', '''        if t=="BC_terminal":
            raw=n.get("params")
            require(isinstance(raw,dict) and set(raw)=={"kind","params"},"invalid outlet block")
            kind,params=raw["kind"],raw["params"]
            require(kind in ("R","RC","RCR","RCRL","multiWK","singleTree") and isinstance(params,dict),"invalid outlet model")
            spec=_inputs["outlets"][kind]
            other={"convolution","tailTolerance"} if kind=="singleTree" else {"sections"} if kind=="multiWK" else set()
            require(set(spec["fields"])<=set(params)<=set(spec["fields"])|other,"invalid outlet fields")
            def validate_values(values,fields):
                require(isinstance(values,dict) and fields.keys()==values.keys(),"invalid outlet section")
                for key,d in fields.items():
                    v=values[key]
                    require(type(v) is bool if d["type"]=="boolean" else
                            _valid_scalar(d,v) and d.get("min",v)<=v<=d.get("max",v),"invalid outlet parameter "+key)
            validate_values({k:params[k] for k in spec["fields"]},spec["fields"])
            if kind=="singleTree":
                require(params["cutoff"]<=params["root"] and params.get("convolution","admittance") in
                        ("admittance","impedance"),"invalid outlet tree")
                tail=params.get("tailTolerance",0.)
                require(type(tail) in (int,float) and 0<=tail<=.01,"invalid tree tolerance")
            if kind=="multiWK":
                require(isinstance(params.get("sections"),list) and 1<=len(params["sections"])<=64,"invalid outlet sections")
                for row in params["sections"]:validate_values(row,spec["section"])
            beds[i]=dict(params,name=i,type=kind)
            nd[i]=(t,"0d",["p"],params)
            endpoints.append((i,"p"))
            continue
        if t in ("BC_pairedMultiWK","BC_pairedTree"):'''),
        ('"type" not in params,"invalid paired bed"', '"type" not in params and "regulation" not in params,"invalid paired bed"'),
        ('        s=[p for p in a if p[1]=="p"]','        s=[p for p in a if p[1]=="p" and p[0] not in beds]'),
        ('            vein=nd[vessel][0]=="Vein1D"', '''            if side=="p":
                require(end=="out","terminal bed must face a 1D outlet")
                pinit[j]=beds[name].get("Pa0",pinit[j])
                continue
            vein=nd[vessel][0]=="Vein1D"'''),
        ('require(len(ids)==1 and len(relevant)==2,"invalid paired bed domain")',
         'require(len(ids)==1 and len(relevant)==len(nd[ids[0]][2]),"invalid bed domain")'),
        ('            for side in ("in","out"):', '            for side in nd[ids[0]][2]:')])
