"""Apply Studio's independent frequency sampling to the pinned 1D checkout."""
from hashlib import sha256
from pathlib import Path
import shutil
import sys


def stage_outlets(folder):
    # Only the Studio fixed-step outlet driver includes this variant. The
    # independent micro benchmark and the variable-step coupler keep their API.
    text = (folder / "Microcirculation.hpp").read_text(encoding="utf-8")
    if sha256(text.encode()).hexdigest() != "7e259802fe30dfa7505b6b045e8ea9e0e6867bbe8b27631400b6f54587da5f19":
        raise ValueError("Review Studio's single-ended history against Microcirculation.hpp")
    # Only this generated, fixed-grid variant exposes committed load state
    # to the beat controller. The mixed solver retains its own transactions.
    for cls in ("Network", "Bed"):
        text = text.replace("class "+cls+" {", "class "+cls+" {\n    friend struct RegulatedBoundary;")
    text = text.replace("    std::vector<Pair> history;", """    std::vector<Pair> history;
    std::optional<SingleHistory> single;
    std::optional<PairedHistory> pairHistory;
    std::size_t pairStart=0;""")
    text = text.replace("Pair base,double dt,std::size_t steps)", """Pair base,double dt,std::size_t steps,
            std::shared_ptr<const SingleKernel> cached, std::shared_ptr<SingleHistory::Workspace> scratch,
            std::optional<PairedHistory> compact)""")
    # The port command uses q = bias + Y0*p even for the Z formulation.
    text = text.replace("kernel(weights(tree,a!=v,dt,steps))", """kernel(cached ?
          std::vector<Y<double>>{{cached->impedance ? 1./cached->weights[0] : cached->weights[0],0.,0.}}
          : compact ? std::vector<Y<double>>{compact->first()} : weights(tree,true,dt,steps))""")
    text = text.replace('        for(const auto& b:m["beds"]) {', """        std::map<std::array<double,14>,std::shared_ptr<const SingleKernel>> cache;
        std::shared_ptr<SingleHistory::Workspace> scratch;
        for(const auto& b:m["beds"]) {""")
    text = text.replace('            beds.emplace_back(a,v,Tree(g),Pair{pa,pv},h,m["steps"].as<std::size_t>());',
                        """            const Tree tree(g);
            const auto steps=m["steps"].as<std::size_t>();
            std::shared_ptr<const SingleKernel> cached;
            std::optional<PairedHistory> compact;
            if(!scratch) scratch=std::make_shared<SingleHistory::Workspace>(steps);
            if(paired&&m["compactPairs"].as<bool>(false))compact.emplace(tree,h,steps,scratch);
            if(!paired) {
                const auto mode=b["convolution"] ? b["convolution"].as<std::string>() : "admittance";
                const bool z=mode=="impedance";
                const auto tol=b["tailTolerance"] ? b["tailTolerance"].as<double>() : 0.;
                if((!z && mode!="admittance") || !(tol>=0. && tol<=.01))
                    throw std::invalid_argument("Invalid single-tree convolution or tail tolerance");
                std::array<double,14> key{g.root,g.cutoff,g.exponent,g.asymmetry,g.rho,g.mu,
                    double(g.strictMinimum),g.lengthRatio,g.k1,g.k2,g.k3,g.leafR,double(z),tol};
                auto [it,inserted]=cache.try_emplace(key);
                if(inserted) it->second=singleKernel(tree,h,steps,z,tol,m["compactSingles"].as<bool>(false));
                cached=it->second;
            }
            beds.emplace_back(a,v,tree,Pair{pa,pv},h,steps,cached,scratch,std::move(compact));""")
    text = text.replace("        history.reserve(steps);", """        if (cached) single.emplace(cached,scratch);
        else {
            pairHistory=std::move(compact);
            history.reserve(pairHistory?std::min(steps,compactLagLimit):steps);
        }""")
    text = text.replace("        if(history.size()>=kernel.size())", """        if (single) {
            const auto y=current().aa;
            const auto past=single->bias();
            return {steady-y*initial.a+(single->coefficients().impedance ? -y*past : past),-steady};
        }
        if (pairHistory) {
            const auto y=current();
            const auto [qa,qv]=pairHistory->bias();
            return {steady-y.aa*initial.a-y.av*initial.v+qa,-steady-y.av*initial.a-y.vv*initial.v+qv};
        }
        if(history.size()>=kernel.size())""")
    text = text.replace("    void record(Pair p) {", """    const SingleKernel* singleKernelInfo() const {
        return single ? &single->coefficients() : nullptr;
    }
    void record(Pair p,double flow) {""")
    text = text.replace("        else history.push_back", """        else if (single) single->record(single->coefficients().impedance ? flow-steady : p.a-initial.a);
        else if (pairHistory) {
            Pair value{p.a-initial.a,p.v-initial.v};
            if(history.size()<compactLagLimit)history.push_back(value);
            else {
                history[pairStart]=value;
                if(++pairStart==compactLagLimit)pairStart=0;
            }
            pairHistory->record(value.a,value.v);
        }
        else history.push_back""")
    # Save the actual flux of the accepted 1D step. Newton/velocity retries
    # overwrite the candidate, while rollback never mutates a history buffer.
    text = text.replace("    std::vector<Pair> pressures;", """    std::vector<Pair> pressures;
    std::vector<double> flows;""")
    text = text.replace("pressures.resize(beds.size());","pressures.resize(beds.size()); flows.resize(beds.size());")
    text = text.replace("pressures[j]={a.pressure,v.pressure};","pressures[j]={a.pressure,v.pressure}; flows[j]=a.outflow;")
    text = text.replace("beds[i].record(pressures[i]);","beds[i].record(pressures[i],flows[i]);")
    (folder / "StudioOutlets.hpp").write_text(text, encoding="utf-8")


def install(one):
    folder = one / "include" / "eoncardio1d"
    stage_outlets(folder)
    header = folder / "StructuredTree.hpp"
    text = header.read_text(encoding="utf-8")
    if sha256(text.encode()).hexdigest() != "8b8ac4ed3edd232dd35c5a353e7fa21dd45574ffd5c5e8d7fde2842dbc910a3e":
        raise ValueError("Review Studio's frequency sampling against a clean pinned StructuredTree.hpp")
    text = text.replace("#pragma once", '#pragma once\n#include "studio_samples.hpp"\n#include <optional>')
    # Both the periodic and transient solvers share this validated Tree.
    # Periodic inputs may give two independent daughter ratios directly.
    text = text.replace("explicit Tree(Geometry geometry):g(geometry) {", """struct Daughters { double left, right; };
    double lumen=1.;
    explicit Tree(Geometry geometry, std::optional<Daughters> ratios=std::nullopt, double scale=1.)
        :g(geometry),lumen(scale) {
        if(!positive(lumen)) throw std::invalid_argument("Invalid functional arterial radius");""")
    # Functional dilation preserves the original lengths, daughter topology,
    # terminal loads and venous radii, as in EONCardio1D's regulated Tree.
    text = text.replace("const double r=n.radius;\n            const auto y=tube(r,r*g.lengthRatio,",
                        "const double r=n.radius*lumen;\n            const auto y=tube(r,n.radius*g.lengthRatio,")
    text = text.replace("(arterialLength(r)/g.arterialEhR+", "(lumen*lumen*arterialLength(r)/g.arterialEhR+")
    text = text.replace("auto a=tube(r,la,g.arterialEhR,z,s);",
                        "auto a=tube(r*lumen,la,g.arterialEhR,lumen==1.?z:longitudinal(r*lumen,s),s);")
    if "r=n.radius*lumen;" not in text or "auto a=tube(r*lumen," not in text:
        raise ValueError("Functional lumen scaling was not applied to both tree types")
    text = text.replace("build(0,0,a,a*std::sqrt(g.asymmetry),index);", """const auto d=ratios.value_or(Daughters{a,a*std::sqrt(g.asymmetry)});
        if(!positive(d.left)||!positive(d.right)||d.left>=1.||d.right>=1.)
            throw std::invalid_argument("daughter ratios must be between zero and one");
        build(0,0,d.left,d.right,index);""")
    text = text.replace("for(int k=32+int(10*std::sqrt(x));k>=3;--k) ratio=x2/(2.*k+ratio);",
                        """const int depth=32+int(10*std::sqrt(x));
        if (x2.real()==0.) ratio=studio_imaginary_ratio(x2.imag(),depth);
        else for(int k=depth;k>=3;--k) ratio=x2/(2.*k+ratio);""")
    text = text.replace("for(std::size_t k=0;k<=m/2;++k) {",
                        "studio_frequency_samples(m/2+1,[&](std::size_t k) {")
    text = text.replace("    }\n    for(auto& x:data) {", "    });\n    for(auto& x:data) {")
    shutil.copyfile(Path(__file__).resolve().parents[1] / "native/studio_samples.hpp",
                    folder / "studio_samples.hpp")
    header.write_text(text, encoding="utf-8")


if __name__ == "__main__":
    install(Path(sys.argv[1]))
