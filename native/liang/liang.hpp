#pragma once
#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <stdexcept>

namespace eon::cuff {
// Liang et al. 2013, Table 2, (8)-(9). Volumes in mL at PA, pressure in mmHg.
// Vt is constant. Use the actual blood volume change *inside* the physical cuff.
struct LiangBladder {
    static constexpr double pa=760., v0=131.1, e0=1337.7, modulus=2.121e8;
    static double expansion(double p) {
        const double x=std::sqrt(std::sqrt(p/modulus));
        return e0*x*(4.+x*(6.+x*(4.+x)));
    }
    static double pump(double nominal) {
        return expansion(nominal)*(1.+nominal/pa)+v0*nominal/pa;
    }
    static double solve(double injected,double displacement) {
        if (!std::isfinite(injected) || injected<0 || !std::isfinite(displacement))
            throw std::domain_error("Invalid Liang bladder volume");
        if (injected+displacement<=0) return 0.; // slack sheath
        // Solve in fourth-root pressure to regularize zero. Strictly increasing
        // residual, equivalent to (8)-(9) even when the gas initially compresses.
        const double gas=pa*(v0+injected);
        auto residual=[&](double x){
            const double p=modulus*x*x*x*x;
            const double delta=e0*x*(4.+x*(6.+x*(4.+x)));
            return delta-displacement+(v0*p-pa*injected)/(pa+p);
        };
        double lo=0., hi=.05;
        while (residual(hi)<0 && hi<1) hi*=2;
        double x=.5*hi;
        for(int k=0;k<60;++k) {
            const double f=residual(x), p=modulus*x*x*x*x;
            if (std::abs(f)<1e-11 && std::isfinite(p)) return p;
            (f>0 ? hi:lo)=x;
            const double d=4*e0*(1+x)*(1+x)*(1+x)+4*modulus*x*x*x*gas/((pa+p)*(pa+p));
            const double next=x-f/d;
            x=(next>lo && next<hi)?next:.5*(lo+hi);
        }
        throw std::runtime_error("Liang bladder did not converge");
    }
};

// Table 1 and Eq. (5), normalized by Ab. Pb = 0 for all six rows, Ac = Ab.
// An optional upper square-root branch is an engineering extension. Both its
// value and tangent match the rescaled low-pressure branch at the join.
struct LiangWall {
    int level=-1;
    bool relax=false;
    double join=0., scale=1.;
    static constexpr double stress=.010, strain=.017, Es=13.51;
    static constexpr double ls[6]={.5,1,2,3,4,5};
    static constexpr double ec[6]={.39,1.54,6.17,13.89,24.69,38.58};
    static constexpr double lc[6]={1.36,.90,.55,.39,.29,.22};
    bool active() const {return level>=0;}
    double gain() const {return relax ? strain/stress : 1.;}
    double friction(double r) const {return active() && r<1 ? 1./r : 1.;}
    void validate() const {
        if(level<0 || level>5 || !std::isfinite(scale) || scale<=0 ||
           !std::isfinite(join) || (join!=0 && (join<=1 || relax)) ||
           (join==0 && scale!=1)) throw std::invalid_argument("Invalid Liang wall configuration");
    }
    double raw(double r) const {
        return Es*std::expm1(ls[level]*(r-1))-ec[level]*std::expm1(-lc[level]*std::log(r));
    }
    double slope(double r) const {
        return Es*ls[level]*std::exp(ls[level]*(r-1))+
               ec[level]*lc[level]*std::pow(r,-lc[level]-1.);
    }
    double pressure(double r) const {
        if(join && r>join)return scale*(raw(join)+2*join*slope(join)*(std::sqrt(r/join)-1));
        return scale*raw(r);
    }
    double derivative(double r) const {
        if(join && r>join)return scale*slope(join)*std::sqrt(join/r);
        return scale*slope(r);
    }
    double ratio(double p) const {
        p/=scale;
        if(!std::isfinite(p)) throw std::domain_error("Invalid Liang transmural pressure");
        if(join && p>=raw(join)){
            const double t=1+(p-raw(join))/(2*join*slope(join));
            return join*t*t;
        }
        if(p==0)return 1.;
        // Each summand has the sign of r-1. Invert individual terms to bracket.
        double lo=0,hi=1,x;
        if(p>0) {
            lo=1;
            hi=1+std::log1p(p/Es)/ls[level];
            x=hi;
        } else {
            lo=std::pow(1-p/ec[level],-1./lc[level]);
            const double pc=std::min(0.,p-Es*std::expm1(-ls[level]));
            x=std::pow(1-pc/ec[level],-1./lc[level]);
        }
        for(int k=0;k<60;++k){
            const double f=raw(x)-p;
            if(std::abs(f)<=2e-12*(1+std::abs(p))) return x;
            (f>0 ? hi:lo)=x;
            const double next=x-f/slope(x);
            x=next>lo && next<hi ? next : .5*(lo+hi);
        }
        throw std::runtime_error("Liang inverse failed");
    }
    double potential(double r) const {
        const double u=join ? std::min(join,r):r;
        const double l=ls[level], b=lc[level];
        double y=Es*((u-1/l)*std::expm1(l*(u-1))+u-1)
                +ec[level]*b*std::expm1((1-b)*std::log(u))/(1-b);
        if(u<r)y+=2./3.*slope(u)*u*u*(std::pow(r/u,1.5)-1);
        return scale*y;
    }
    double curvature(double r) const {
        if(join && r>join)return -.5*derivative(r)/r;
        const double l=ls[level], b=lc[level];
        return scale*(Es*l*l*std::exp(l*(r-1))-ec[level]*b*(1+b)*std::pow(r,-2-b));
    }
    // Integral of sqrt(r dP/dr) in log(r). Simpson primitives, cubic Hermite
    // interpolation, analytically continued on the optional arterial branch.
    double primitive(double r) const {
        constexpr int n=128, origin=32*n, count=36*n+1;
        struct Table {
            std::array<double,count> v{},d{};
            explicit Table(int k){
                const LiangWall w{k};
                auto fn=[&](double i){double x=std::exp((i-origin)/n);return std::sqrt(x*w.slope(x))/n;};
                for(int i=0;i<count;i++)d[i]=fn(i);
                for(int i=origin+1;i<count;i++)v[i]=v[i-1]+(d[i-1]+4*fn(i-.5)+d[i])/6;
                for(int i=origin-1;i>=0;i--)v[i]=v[i+1]-(d[i+1]+4*fn(i+.5)+d[i])/6;
            }
        };
        static const Table tables[]={Table(0),Table(1),Table(2),Table(3),Table(4),Table(5)};
        const double u=join?std::min(join,r):r;
        const double x=origin+n*std::log(u);
        if(!(x>=0 && x<count-1))throw std::domain_error("Liang characteristic outside supported area");
        const auto& t=tables[level];
        const int i=int(x);
        const double f=x-i,g=1-f;
        double y=g*g*((1+2*f)*t.v[i]+f*t.d[i])+f*f*((1+2*g)*t.v[i+1]-g*t.d[i+1]);
        if(u<r)y+=4*std::sqrt(u*slope(u))*(std::pow(r/u,.25)-1);
        return std::sqrt(scale)*y;
    }
};
} // namespace eon::cuff
