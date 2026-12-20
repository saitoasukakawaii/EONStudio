"""Patch the pinned Cardio0D build copy before compiling Studio's native runtime."""
from pathlib import Path
import sys

def install(base):
    def patch(name,before,after):
        f=base/name
        s=f.read_text(encoding="utf8")
        if after in s:return
        if s.count(before)!=1:raise ValueError(f"Update waveform integration in {name} at {before}")
        f.write_text(s.replace(before,after),encoding="utf8")
    h="include/eoncardio0d/cardio.hpp"
    patch(h,"#include <cstddef>","#include <cstddef>\n#include <algorithm>\n#include <cmath>\n#include <utility>")
    patch(h,"    double qsource = 0;",'''    double qsource = 0; // signed external supply (mL/s)
    std::vector<std::pair<double,double>> boundary_samples{};
    std::vector<std::pair<double,double>> injection_samples{};
    double boundary(double t, double fallback) const {
        return sample(boundary_samples,t,fallback);
    }
    double injected(double t) const { return sample(injection_samples,t,0.); }
    double exterior(double t) const {
        return activation==Activation::pressure ? boundary(t,pext) : pext+boundary(t,0.);
    }
    double supply(double t) const {
        return activation==Activation::junction ? boundary(t,qsource) : injected(t);
    }
    static double sample(const std::vector<std::pair<double,double>>& w,double t,double fallback) {
        if (w.empty()) return fallback;
        t = std::fmod(t,w.back().first);
        if(t < 0) t+=w.back().first;
        const auto hi=std::upper_bound(w.begin(),w.end(),t,[](double x,const auto& a){return x<a.first;});
        if(hi==w.end() || hi==w.begin())return w.front().second;
        const auto& lo=*(hi-1);
        return lo.second+(hi->second-lo.second)*((t-lo.first)/(hi->first-lo.first));
    }
    // Prescribed waveform overrides the scalar when present.''')
    patch("src/main.cpp",'        if (arg == "--out") dir = next();','''        if (arg == "--out") dir = next();
        else if(arg=="--studio-boundaries") {
            std::ifstream file{fs::path(next())};
            Json::Value list;
            if(!(file>>list)||!list.isArray()||list.size()>2*cfg.nodes.size())
                throw std::invalid_argument("Invalid boundary file");
            for(const auto& entry:list) {
                auto it=std::find_if(cfg.nodes.begin(),cfg.nodes.end(),[&](const auto& n){return n.name==entry["name"].asString();});
                const auto kind=entry["kind"].asString();
                if(it==cfg.nodes.end() ||
                   !((it->activation==Activation::pressure && kind=="pressure") ||
                     (it->activation==Activation::junction && kind=="flow") ||
                     (it->activation==Activation::passive && (kind=="injection"||kind=="reference"))))
                    throw std::invalid_argument("Invalid boundary node");
                const auto& points=entry["samples"];
                if(!points.isArray()||points.size()<2||points.size()>20001)
                    throw std::invalid_argument("Invalid boundary sample count");
                auto& w = kind=="injection"?it->injection_samples:it->boundary_samples;
                if(!w.empty())throw std::invalid_argument("Duplicate boundary channel");
                for(const auto& p:points) {
                    if(!p.isArray()||p.size()!=2||!p[0].isNumeric()||!p[1].isNumeric())
                        throw std::invalid_argument("Invalid boundary point");
                    double x=p[0].asDouble(),y=p[1].asDouble();
                    if(!std::isfinite(x)||!std::isfinite(y)||(w.empty()?x!=0:x<=w.back().first))
                        throw std::invalid_argument("Invalid boundary time series");
                    w.emplace_back(x,y);
                }
                const double period=60./cfg.hr;
                if(std::abs(w.back().first-period)>1e-8*period ||
                   std::abs(w.front().second-w.back().second)>1e-8*std::max(1.,std::abs(w.front().second)))
                    throw std::invalid_argument("Boundary period must equal the cardiac period with matching endpoints");
                if(it->activation==Activation::pressure) it->pext=w.front().second;
                else if(it->activation==Activation::junction)it->qsource=w.front().second;
            }
        }''')
    patch("src/network.cpp","rhs[i] = u.pext - y.p[i];","rhs[i] = u.boundary(time,u.pext) - y.p[i];")
    patch("src/network.cpp","rhs[i] = u.qsource - out[i];","rhs[i] = u.boundary(time,u.qsource) - out[i];")
    # A compliance stores flow at its hydraulic port. Its reference is an
    # imposed exterior pressure, never a second path for fluid transport.
    patch("src/network.cpp","const double delta = y.p[i] - (u.pext +", "out[i] -= u.injected(time);\n            const double delta = y.p[i] - (u.exterior(time) +")
    patch("src/rk4.cpp","y.p[i] = u.pext + E[i]*v;","y.p[i] = u.exterior(t) + E[i]*v;")
    patch("src/rk4.cpp","y.p[i] = u.pext - std::log1p", "y.p[i] = u.exterior(t) - std::log1p")
    patch("src/rk4.cpp","if (cfg_.nodes[i].activation == Activation::pressure) dy.v[i] = 0;",
          "if (cfg_.nodes[i].activation == Activation::pressure) dy.v[i] = 0;\n                else dy.v[i] += cfg_.nodes[i].injected(t);")
    patch("src/rk4.cpp","? -u.qsource-dy.v[i]", "? -u.boundary(t,u.qsource)-dy.v[i]")
    patch("src/simulation.cpp","    for (const auto& node : cfg.nodes) supplied += node.qsource;",'''    std::vector<const Node*> drivers;
    for (const auto& node : cfg.nodes) {
        if ((node.activation==Activation::junction && !node.boundary_samples.empty()) || !node.injection_samples.empty())drivers.push_back(&node);
        else supplied+=node.qsource;
    }''')
    patch("src/simulation.cpp","            result.boundary_net_ml += result.dt * supplied;",'''            result.boundary_net_ml += result.dt * supplied;
            for (const auto* node:drivers) {
                const double h=result.dt,t=(i+1)*h;
                const double q=node->supply(t);
                result.boundary_net_ml += h*(cfg.rk4?(node->supply(t-h)+4.*node->supply(t-h/2)+q)/6.:q);
            }''')

if __name__=="__main__":
    install(Path(sys.argv[1]).resolve())
