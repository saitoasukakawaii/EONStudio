// Offline two-element Windkessel identification. Q[i] is held on [t[i],t[i+1]).
#include <eonopt/core.hpp>
#include <algorithm>
#include <cmath>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <stdexcept>

int main() try {
    using namespace eonopt;
    std::ifstream input("observations.dat");
    Vector t, p, q;
    double time, pressure, flow;
    while (input >> time >> pressure >> flow) {
        if (!std::isfinite(time) || !std::isfinite(pressure) || !std::isfinite(flow)
            || (!t.empty() && t.back()>=time) || t.size()>=10000)
            throw std::invalid_argument("invalid RC observations");
        t.push_back(time); p.push_back(pressure); q.push_back(flow);
    }
    if (!input.eof() || t.size()<5) throw std::invalid_argument("incomplete input");
    auto predict = [&](const Vector& par) {
        const double r=par[0], c=par[1];
        Vector y{p.front()};
        for (size_t i=1; i<t.size(); ++i)
            y.push_back(y.back()+(r*q[i-1]-y.back())*(-std::expm1(-(t[i]-t[i-1])/(r*c))));
        return y;
    };
    ParameterSpace space({{"R",0.2,3,Scale::logarithmic},{"C",0.3,5,Scale::logarithmic}});
    auto loss = [&](const Vector& par) {
        const auto y=predict(par);
        double sum=0;
        for (size_t i=1; i<p.size(); ++i) sum+=(y[i]-p[i])*(y[i]-p[i]);
        return sum/(p.size()-1);
    };
    const auto fit=pattern_search(space,loss,{1,1},{6000,0.25,1e-9});
    if (fit.stop!=StopReason::converged) throw std::runtime_error(to_string(fit.stop));
    const auto& a=fit.parameters;
    const auto y=predict(a);
    // Reject effectively collinear log sensitivities, e.g. pure free decay.
    double rr=0,cc=0,rc=0;
    const auto yr=predict({a[0]*1.00001,a[1]}), yc=predict({a[0],a[1]*1.00001});
    for(size_t i=1; i<p.size(); ++i) {
        const double dr=yr[i]-y[i], dc=yc[i]-y[i];
        rr+=dr*dr; cc+=dc*dc; rc+=dr*dc;
    }
    if (!(rr*cc-rc*rc>1e-8*rr*cc)) throw std::runtime_error("R and C not separately identifiable");
    std::ofstream out("fit.csv");
    out << std::setprecision(17) << "time_s,observed_mmhg,fitted_mmhg,residual_mmhg\n";
    for(size_t i=0; i<p.size(); ++i)
        out << t[i] << ',' << p[i] << ',' << y[i] << ',' << y[i]-p[i] << '\n';
    out.close();
    if (!out) throw std::runtime_error("failed to write fit.csv");
    std::cout << std::setprecision(15) << a[0] << ' ' << a[1] << ' ' << std::sqrt(fit.objective)
              << ' ' << fit.evaluations << '\n';
} catch (const std::exception& error) {
    std::cerr << error.what() << '\n';
    return 1;
}
