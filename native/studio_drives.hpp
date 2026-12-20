#pragma once
#include <yaml-cpp/yaml.h>
#include <algorithm>
#include <cmath>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace studio {
using Samples=std::vector<std::pair<double,double>>;
inline Samples samples(const YAML::Node& row){
    Samples out;
    const auto data=row["samples"];
    if(!data.IsSequence()||data.size()<2||data.size()>20003)throw std::invalid_argument("Invalid Studio wave count");
    for(const auto& item:data){
        const double t=item[0].as<double>(),y=item[1].as<double>();
        if(!std::isfinite(t)||!std::isfinite(y)||(out.empty()?t!=0:t<=out.back().first))
            throw std::invalid_argument("Invalid Studio wave time or value");
        out.emplace_back(t,y);
    }
    return out;
}
struct Drive {
    size_t node;
    std::string kind;
    Samples points;
    double mean(double a,double b)const {
        const double period=points.back().first;
        double area=0.;
        for(double t=a;t<b;){
            const double x=std::fmod(t,period);
            auto hi=std::upper_bound(points.begin(),points.end(),x,[](double u,const auto& p){return u<p.first;});
            const auto& lo=*(hi-1);
            const double dt=std::min(b-t,hi->first-x);
            if(t+dt==t){t=std::nextafter(t,b);continue;}
            const double w=(x-lo.first+.5*dt)/(hi->first-lo.first);
            area+=dt*std::lerp(lo.second,hi->second,w);
            t+=dt;
        }
        return area/(b-a);
    }
};
using Drives=std::vector<Drive>;
inline std::shared_ptr<const Drives> ports(const YAML::Node& list){
    auto result=std::make_shared<Drives>();
    for(const auto& row:list){
        auto kind=row["kind"].as<std::string>();
        if(kind!="pressure"&&kind!="flow"&&kind!="velocity")throw std::invalid_argument("Invalid 1D driver");
        result->push_back({row["node"].as<size_t>(),kind,samples(row)});
    }
    return result;
}
template<class Config>
void set_sources(Config& cfg,const YAML::Node& list){
    using A=decltype(cfg.nodes.front().activation);
    for(const auto& row:list){
        auto name=row["name"].as<std::string>(),kind=row["kind"].as<std::string>();
        auto it=std::find_if(cfg.nodes.begin(),cfg.nodes.end(),[&](const auto& n){return n.name==name;});
        if(it==cfg.nodes.end()||!((kind=="pressure"&&it->activation==A::pressure)||
           (kind=="flow"&&it->activation==A::junction)||
           ((kind=="reference"||kind=="injection")&&it->activation==A::passive)))
            throw std::invalid_argument("Invalid Studio drive at "+name);
        auto& dest=kind=="injection"?it->injection_samples:it->boundary_samples;
        if(!dest.empty())throw std::invalid_argument("Duplicate driver "+name);
        dest=samples(row);
        if(kind=="pressure")it->pext=dest.front().second;
    }
}
}
