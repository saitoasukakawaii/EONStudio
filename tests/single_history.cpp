#include "../native/single_history.hpp"
#include <iostream>

using eon::cardio1d::micro::SingleHistory;
using eon::cardio1d::micro::SingleKernel;

int main() {
    double worst=0.;
    for (std::size_t n: {1, 63, 64, 65, 127, 128, 129, 191, 257, 513, 1025, 4097}) {
      for (std::size_t limit: {1, 2, 63, 64, 65, 66, 128, 129, 258, 4097}) {
        auto workspace=std::make_shared<SingleHistory::Workspace>(n);
        auto ka=std::make_shared<SingleKernel>(), kb=std::make_shared<SingleKernel>();
        auto& w=ka->weights; auto& z=kb->weights;
        w.resize(n); z.resize(n);
        std::vector<double> p(n), q(n);
        for (std::size_t i=0; i<n; ++i) {
            w[i]=std::cos(.17*i)/(1+i);
            z[i]=std::sin(.37*i)/std::sqrt(i+1.);
            p[i]=std::cos(.3*i)+.5;
            q[i]=i==0 || i==63 || i==64 || i==128 ? 1. : 0.;
        }
        w[0]=z[0]=1e8; // Implicit weight must never enter the bias.
        w.resize(std::min(limit,n));
        SingleHistory a(ka,workspace), b(kb,workspace);
        for (std::size_t i=0; i<n; ++i) {
            double x=0., y=0.;
            for (std::size_t j=1; j<=i; ++j) {
                if(j<w.size()) x+=w[j]*p[i-j];
                y+=z[j]*q[i-j];
            }
            const double first=a.bias();
            a.record(p[i]);
            const double second=b.bias();
            if (!std::isfinite(first+second) || second!=b.bias()) return 1;
            worst=std::max({worst,std::abs(first-x),std::abs(second-y)});
            b.record(q[i]);
        }
        try { (void)a.bias(); return 2; } catch (const std::out_of_range&) {}
        try { b.record(1.); return 3; } catch (const std::out_of_range&) {}
      }
    }
    SingleKernel tail{true,{1.,.4,-.04,.003,-.002}};
    tail.shorten(.006,1.);
    if (tail.weights.size()!=3 || std::abs(tail.omitted-.005)>1e-14) return 4;
    std::cout<<"Maximum absolute bias error "<<worst<<'\n';
    return worst>1e-11;
}
