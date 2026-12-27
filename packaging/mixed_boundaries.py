"""Install the Studio driver extension in pinned, disposable build sources."""
from pathlib import Path
import shutil
import sys

def patch(root, name, edits):
    path=root/name
    text=path.read_text(encoding="utf8")
    for before,after in edits:
        if after in text:
            continue
        if text.count(before)!=1:
            raise ValueError(f"Check upstream {name} at {before}")
        text=text.replace(before,after)
    path.write_text(text,encoding="utf8",newline="\n")

def install(root):
    native=Path(__file__).resolve().parents[1]/"native"
    shutil.copyfile(native/"studio_drives.hpp",root/"include/eoncardiocoupling/studio_drives.hpp")
    shutil.copyfile(native/"studio_ports.inc",root/"src/studio_ports.inc")
    patch(root,"include/eoncardiocoupling/cardio1d_adapter.hpp",[
        ("#pragma once",'#pragma once\n#include "studio_drives.hpp"'),
        ("    std::unique_ptr<eon::cardio1d::CoupledNetwork> net_;",'''    std::shared_ptr<const studio::Drives> drivers_;
    double studio_external_=0.;
    std::size_t study_substeps_=0;
    Vector advance_driven(double,double,const PressureWaveform&);
public:
    void set_drivers(std::shared_ptr<const studio::Drives> value){drivers_=std::move(value);}
    void set_study_substeps(std::size_t n){study_substeps_=n;}
    double other_external_inward_m3() const {return studio_external_;}
private:
    std::unique_ptr<eon::cardio1d::CoupledNetwork> net_;''')])
    patch(root,"src/cardio1d_adapter.cpp",[
        ("noexcept{return net_->ports().size();}",'noexcept{return net_->ports().size()-(drivers_?drivers_->size():0);}\n#include "studio_ports.inc"'),
        ("result->last_work_=last_work_;","result->set_drivers(drivers_);result->set_study_substeps(study_substeps_);result->studio_external_=studio_external_;result->last_work_=last_work_;"),
        ("if(w.kind==Waveform::held)return advance(t,h,w.end_pa);","if(drivers_)return advance_driven(t,h,w);\n    if(w.kind==Waveform::held)return advance(t,h,w.end_pa);"),
        ("auto r=native_window(*net_,h,commands,cfl_,max_substeps_,window_tangent_);",'''auto r=study_substeps_
              ?net_->trialPressureWaveform(h,{p,Vector(p.size())},study_substeps_,cfl_)
              :native_window(*net_,h,commands,cfl_,max_substeps_,window_tangent_);'''),
        ("commands.reserve(port_count());","if(drivers_)return advance_driven(t,h,{p,p,Waveform::held});\n    commands.reserve(port_count());")])
    patch(root,"src/cardio0d_adapter.cpp",[
        ("n.pactive,n.qsource});}",'''n.pactive,n.qsource});
        for(const auto* samples:{&n.boundary_samples,&n.injection_samples}){
            s<<samples->size()<<' ';for(const auto& p:*samples)nums({p.first,p.second});
        }}'''),
        ("external+=dt*m3_per_ml*(supplied_+sum(other_crossings_));",'''double supply=supplied_;
            for(const auto& node:cfg.nodes)if(!node.injection_samples.empty()||
                    (node.activation==eon::cardio::Activation::junction&&!node.boundary_samples.empty())){
                const double q=node.supply(time);
                supply+=(cfg.rk4?(node.supply(time-dt)+4*node.supply(time-dt*.5)+q)/6.:q)-node.qsource;
            }
            external+=dt*m3_per_ml*(supply+sum(other_crossings_));'''),
        ("bool Cardio0DAdapter::supports_full_field_be() const noexcept {",'''bool Cardio0DAdapter::supports_full_field_be() const noexcept {
    for(const auto& n:cfg_.nodes)if(!n.boundary_samples.empty()||!n.injection_samples.empty())return false;''')])
    patch(root,"apps/multiscale_periodic.hpp",[
        ('        else volume+=dynamic_cast<const Cardio1DAdapter&>(c.model(i)).network().volume();',
         '''        else {
            const auto& one=dynamic_cast<const Cardio1DAdapter&>(c.model(i));
            volume+=one.network().volume();other+=one.other_external_inward_m3();
        }''')])
    patch(root,"apps/multiscale.cpp",[
        ('    check(argc==3,','    if(argc==2&&std::string(argv[1])=="--studio-drive-version"){std::cout<<"STUDIO_DRIVES_1\\n";return 0;}\n    check(argc==3,'),
        ('            if(cfg.cuff_protocol){','            if(d["drives"])studio::set_sources(cfg,d["drives"]);\n            if(cfg.cuff_protocol){'),
        ('''            check(ids.size()==net->ports().size(),"1D port count differs from manifest");
            for(std::size_t k=0;k<ids.size();++k)check(ids[k]==net->ports()[k].node,"1D port order differs from manifest");
            config_index.push_back(0);
            models.push_back(std::make_unique<Cardio1DAdapter>(std::move(net)));''','''            auto forced=d["drives"]?studio::ports(d["drives"]):nullptr;
            std::size_t k=0,matched=0;
            for(const auto& p:net->ports()){
                if(forced&&std::any_of(forced->begin(),forced->end(),[&](auto& f){return f.node==p.node;})){++matched;continue;}
                check(k<ids.size()&&ids[k++]==p.node,"1D free port mismatch");
            }
            check(k==ids.size()&&matched==(forced?forced->size():0),"1D port count differs from manifest");
            config_index.push_back(0);
            auto adapter=std::make_unique<Cardio1DAdapter>(std::move(net));
            adapter->set_drivers(forced);
            adapter->set_study_substeps(s["study_substeps"].as<std::size_t>(0));
            models.push_back(std::move(adapter));'''),
        ('auto* z=dynamic_cast<const Cardio0DAdapter*>(&c.model(i));return z?', '''if(auto* a=dynamic_cast<const Cardio1DAdapter*>(&c.model(i)))return a->other_external_inward_m3();
        auto* z=dynamic_cast<const Cardio0DAdapter*>(&c.model(i));return z?''')])

    import paired_domains
    paired_domains.install(root,patch)
    native_paths(root)
    import regulated_domains
    regulated_domains.install(root,patch)

def native_paths(root):
    # Keep Windows paths wide from wmain to the filesystem. YAML::LoadFile
    # takes a narrow string, so let the native stream open the file instead.
    flags=("coupling-options","studio-drive","studio-bed","studio-variable")
    patch(root,"apps/multiscale.cpp",[
        ("int main(int argc,char** argv)try{",
         "int main(int argc,fs::path::value_type** argv)try{"),
        *((f'std::string(argv[1])=="--{flag}-version"',
           f'fs::path(argv[1])=="--{flag}-version"') for flag in flags),
        ("const auto doc=YAML::LoadFile(argv[1]),",'''std::ifstream manifest{fs::path(argv[1]),std::ios::binary};
    check(bool(manifest),"Cannot open multiscale manifest");
    const auto doc=YAML::Load(manifest),''')])

if __name__=="__main__":
    install(Path(sys.argv[1]))
    if len(sys.argv)>2:
        import paired_domains
        paired_domains.reuse_mesh(Path(sys.argv[2]),patch)

def compiler(path):
    from hashlib import sha256
    before=sha256(path.read_bytes()).hexdigest()
    patch(path.parent,path.name,[
        ("def compile_graph(doc):",'''def compile_graph(doc, drivers=()):
    forced={}
    pins={d["name"]:d for d in drivers if d["scope"]=="1d"}
    sources=[d for d in drivers if d["scope"]=="0d"]
    require(len(pins)+len(sources)==len(drivers),"duplicate or unknown driver")'''),
        ("        if a and b:\n            if s:",'''        if s and s[0][0] in pins:
            name=s[0][0]
            require(len(ps)==2 and len(b)==1 and nd[name][0]=="Pressure","1D source must own exactly one terminal")
            forced[j]=pins[name]
            continue
        if a and b:
            if s:'''),
        ('and i not in direct.values()]','and i not in direct.values() and i not in pins]'),
        ('            keymap={}; terminals=[]; network=[]','            keymap={}; terminals=[]; network=[]; outer=[]'),
        ('                    if j in mixed: terminals.append((keymap[key],j))','''                    if j in forced:
                        d=forced[j]
                        outer.append({"node":keymap[key],"kind":d["kind"],"samples":d["samples"]})
                    if j in mixed: terminals.append((keymap[key],j))'''),
        ('if a in mixed:v["inlet"]','if a in mixed or a in forced:v["inlet"]'),
        ('if b in mixed:v["outletType"]','if b in mixed or b in forced:v["outletType"]'),
        ('            compiled.append({"dimension":d,"config":cfg,"ports":ports})\n    if "periodic" in settings:', '''            compiled.append({"dimension":d,"config":cfg,"ports":ports})
            if outer:compiled[-1]["drives"]=outer
    require(sum(len(d.get("drives",[])) for d in compiled)==len(pins),"unmatched 1D boundary")
    for wave in sources:
        found=[(d,m) for d in compiled if d["dimension"]=="0d" for m in d["config"]["modules"] if m["name"]==wave["name"]]
        require(len(found)==1,"unmatched 0D source "+wave["name"]+"; use an internal node, not direct interface storage")
        domain,module=found[0]
        if wave["kind"]=="flow":
            require(module["type"]=="Pressure","flow marker")
            del module["P"]
            module.update(type="Junction",Qsource=0)
        domain.setdefault("drives",[]).append(wave)
    if "periodic" in settings:'''),
        ('    ap.add_argument("--catalog",action="store_true")','    ap.add_argument("--catalog",action="store_true")\n    ap.add_argument("--studio-drives",type=Path)'),
        ('            result=compile_graph(json.loads(a.graph.read_text(encoding="utf-8"),object_pairs_hook=unique))','''            drivers=[]
            if a.studio_drives:
                require(a.studio_drives.stat().st_size<=32*1024*1024,"driver size")
                drivers=json.loads(a.studio_drives.read_text(encoding="utf-8"),object_pairs_hook=unique)
                require(isinstance(drivers,list) and 1<=len(drivers)<=512,"driver count")
                for row in drivers:
                    require(set(row)=={"scope","name","kind","samples"} and row["scope"] in ("0d","1d"),"driver schema")
                    pts=row["samples"]
                    require(2<=len(pts)<=20003 and pts[0][0]==0,"driver samples")
                    previous=-1
                    for t,y in pts:
                        number(t,"time");number(y,"sample")
                        require(t>previous,"driver time")
                        previous=t
            result=compile_graph(json.loads(a.graph.read_text(encoding="utf-8"),object_pairs_hook=unique),drivers)''')])
    # Reflected R includes its optional quadratic loss. CuffSegment has no
    # such term. Only the physically neutral default may be discarded.
    if 'v.update(type="CuffSegment"' in path.read_text(encoding="utf8"):
        patch(path.parent,path.name,[('        v.update(type="CuffSegment",Pinit=init,',
            '''        require(v.get("K",0)==0,"0D cuff does not support quadratic loss K")
        v.pop("K",None)
        v.update(type="CuffSegment",Pinit=init,''')])
    import paired_domains
    paired_domains.compiler(path,patch)
    import regulated_domains
    regulated_domains.compiler(path,patch)
    index=path.with_name("SHA256SUMS")
    if index.exists():
        after=sha256(path.read_bytes()).hexdigest()
        patch(path.parent,index.name,[(before+"  "+path.name,after+"  "+path.name)])
