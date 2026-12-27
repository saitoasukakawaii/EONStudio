#pragma once
#include <eoncardio0d/cardio.hpp>
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <vector>

namespace eon::cardio::coupling {
// Lives inside a candidate 0D adapter. Both the numeric state and these
// integrals are rolled back on retry. Only a single finished beat is retained.
struct StudioCardiac {
    struct Signal {
        std::size_t index;
        char kind;
        double integral=0.,last=0.;
    };
    double period=0.;
    std::size_t cycle=0;
    std::vector<Signal> signals;

    void sample(double end,double dt,const eon::cardio::State& old,const eon::cardio::State& next,
                const std::vector<double>& flux){
        if(signals.empty())return;
        const double boundary=(cycle+1.)*period;
        const double eps=16.*std::numeric_limits<double>::epsilon()*boundary;
        const bool complete=end>=boundary-eps;
        const double tail=complete&&end>boundary+eps?std::min(dt,end-boundary):0.;
        const double head=dt-tail;
        for(auto& s:signals){
            const auto i=s.index;
            // q is the same quadrature used to advance 0D storage (BE end
            // flux or RK4 stage average). Interpolate p and v at a split.
            double left,right;
            if(s.kind=='q')left=right=flux.at(i);
            else if(s.kind=='p'){left=old.p.at(i);right=next.p.at(i);}
            else {left=old.v.at(i);right=next.v.at(i);}
            const double at=tail?left+(right-left)*(head/dt):right;
            s.integral+=head*(.5*left+.5*at);
            if(complete){
                s.last=s.integral/period;
                s.integral=tail*(.5*at+.5*right);
            }
        }
        if(complete)++cycle;
    }
};
} // namespace eon::cardio::coupling
