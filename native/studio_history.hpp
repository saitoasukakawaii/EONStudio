#pragma once
#include <eoncardiocoupling/coupling.hpp>
#include <eoncardio1d/Microcirculation.hpp>
#include <memory>
#include <limits>

namespace eon::cardio::coupling {
namespace cq {
using namespace eon::cardio1d::micro;
using Weight=Y<double>;
enum class Transfer { paired, admittance, impedance };
inline Y<Complex> response(const Tree& tree,Complex s,Transfer kind){
    if(kind==Transfer::paired)return tree.paired(s);
    auto z=tree.impedance(s);
    return {kind==Transfer::impedance?z:1./z,0.,0.};
}
inline double norm(Weight y){return std::max({std::abs(y.aa),std::abs(y.av),std::abs(y.vv)});}

// Coefficients of Y((1-z)/(tau*(1+beta*z))). Real symmetry halves the
// number of tree evaluations. Reuse the even samples when doubling the grid.
inline std::vector<Weight> spectrum(const Tree& tree,double tau,double beta,
                                    std::vector<Y<Complex>>& samples,std::size_t n,
                                    Transfer kind=Transfer::paired){
    if(!samples.empty()){
        if(samples.size()!=n/4+1)throw std::logic_error("CQ refinement order");
        samples.resize(n/2+1);
        for(std::size_t j=n/4;j>0;--j)samples[2*j]=samples[j];
    }
    const bool refine=!samples.empty();
    samples.resize(n/2+1);
    for(std::size_t j=refine?1:0;j<=n/2;j+=refine?2:1){
        const auto z=std::polar(1.,2*pi*j/n);
        const auto s=(1.-z)/(tau*(1.+beta*z));
        samples[j]=response(tree,s,kind);
    }
    std::vector<Weight> coefficients(n);
    std::vector<Complex> x(n);
    auto transform=[&](Complex Y<Complex>::*member,double Weight::*out){
        for(std::size_t i=0;i<=n/2;++i){
            x[i]=samples[i].*member;
            if(i&&i<n/2)x[n-i]=std::conj(x[i]);
        }
        for(std::size_t i=1,j=0;i<n;++i){
            std::size_t bit=n/2;
            for(;j&bit;bit>>=1)j^=bit;
            if(i<(j^=bit))std::swap(x[i],x[j]);
        }
        for(std::size_t len=2;len<=n;len*=2)for(std::size_t j=0;j<len/2;++j){
            const auto w=std::polar(1.,-2*pi*j/len);
            for(std::size_t k=j;k<n;k+=len){
                const auto t=w*x[k+len/2];
                x[k+len/2]=x[k]-t;x[k]+=t;
            }
        }
        for(std::size_t j=0;j<n;++j){
            if(!std::isfinite(x[j].real()))throw std::runtime_error("Nonfinite microvascular admittance");
            coefficients[j].*out=x[j].real()/n;
        }
    };
    transform(&Y<Complex>::aa,&Weight::aa);
    transform(&Y<Complex>::av,&Weight::av);
    transform(&Y<Complex>::vv,&Weight::vv);
    return coefficients;
}

// Evaluate the same backward-Euler transfer Y(D) using a rational change
// of variable z=(1-tau D)/(1+beta*tau D). D is the lower bidiagonal
// derivative with the actual accepted step on each row. No history is
// interpolated when the next step changes.
struct Kernel {
    double tau,beta,floor,dc;
    Transfer kind;
    std::vector<Weight> weights;
    Kernel(const Tree& tree,double nominal,Transfer form=Transfer::paired):kind(form){
        floor=nominal/16.;
        tau=std::max(floor,std::sqrt(.005*nominal));
        beta=1.-floor/tau;
        dc=kind==Transfer::paired?tree.paired(0.).aa.real():1./tree.impedance(0.).real();
        if(!positive(dc))throw std::invalid_argument("Invalid tree conductance");
        std::vector<Y<Complex>> samples;
        // Empirical tail check plus independent evaluations of the
        // zeroth CQ coefficient on the admissible range of step sizes.
        for(std::size_t n=256;n<=32768;n*=2){
            auto w=spectrum(tree,tau,beta,samples,n,kind);
            double total=0,tail=0;
            for(auto y:w)total+=norm(y);
            if(!positive(total))throw std::invalid_argument("Invalid structured tree response");
            std::size_t k=n;
            while(k>1&&tail+norm(w[k-1])<=1e-11*total)tail+=norm(w[--k]);
            if(k>3*n/4)continue;
            weights.assign(w.begin(),w.begin()+k);
            bool good=true;
            for(double d:{0.,1./nominal,2./nominal,4./nominal,8./nominal,16./nominal}){
                const auto exact=response(tree,d,kind);
                const auto approx=evaluate((1.-tau*d)/(1.+beta*tau*d));
                const auto err=norm({approx.aa-exact.aa.real(),approx.av-exact.av.real(),approx.vv-exact.vv.real()});
                good=good&&err<5e-10*total;
            }
            if(good)return;
        }
        throw std::invalid_argument("Structured tree history did not resolve. Check geometry and macro step.");
    }
    Weight evaluate(double a)const{
        Weight y{};
        for(auto it=weights.rbegin();it!=weights.rend();++it){
            y={it->aa+a*y.aa,it->av+a*y.av,it->vv+a*y.vv};
        }
        return y;
    }
};

class History {
    std::shared_ptr<const Kernel> kernel;
    std::shared_ptr<const std::vector<Pair>> modes;
    Pair base;
public:
    History(const Tree& tree,Pair initial,double nominal,Transfer form=Transfer::paired):
        kernel(std::make_shared<Kernel>(tree,nominal,form)),
        modes(std::make_shared<std::vector<Pair>>(kernel->weights.size())),base(initial){}
    std::size_t size()const{return kernel->weights.size();}
    std::size_t bytes()const{return sizeof(Kernel)+kernel->weights.capacity()*sizeof(Weight)+modes->capacity()*sizeof(Pair);}
    Weight admittance(double h)const{
        auto y=kernel->evaluate((h-kernel->tau)/(h+kernel->beta*kernel->tau));
        if(kernel->kind==Transfer::impedance)y.aa=1./y.aa;
        return y;
    }
    // The rational basis depends on the step grid, not the geometry. A
    // pressure-driven history with enough modes survives a radius change
    // exactly. A larger basis or a flow-driven Z history needs causal replay.
    bool inherit(const History& old){
        if(kernel->kind==Transfer::impedance||old.kernel->kind!=kernel->kind||
           kernel->tau!=old.kernel->tau||kernel->beta!=old.kernel->beta||old.size()<size())return false;
        modes=old.modes;
        return true;
    }
    Pair advance(double h,Pair p){
        const auto& k=*kernel;
        if(!(h>=k.floor*(1.-1e-8)))throw TrialFailure("Structured bed step below history resolution");
        auto next=std::make_shared<std::vector<Pair>>(size());
        Pair u{p.a-base.a,p.v-base.v};
        const double steady=k.dc*(base.a-base.v);
        Pair q{steady,-steady};
        if(k.kind!=Transfer::paired)q.v=0.;
        if(k.kind==Transfer::impedance){u={};q.a=0.;}
        const double inv=1./(h+k.beta*k.tau),a=(h-k.tau)*inv,b=k.tau*inv,c=k.beta*b;
        for(std::size_t j=0;j<size();++j){
            if(j){
                const auto& old=(*modes)[j-1];const auto& here=(*modes)[j];
                u={a*u.a+b*old.a+c*here.a,a*u.v+b*old.v+c*here.v};
            }
            (*next)[j]=u;
            const auto& w=k.weights[j];
            q.a+=w.aa*u.a+w.av*u.v;
            q.v+=w.av*u.a+w.vv*u.v;
        }
        if(k.kind==Transfer::impedance){
            // First pass computed the pressure bias with zero new flow.
            // Solve for q' and restore each mode's current contribution.
            const double delta=(p.a-base.a-q.a)*admittance(h).aa;
            double value=delta;
            for(auto& mode:*next){mode.a+=value;value*=a;}
            q.a=steady+delta;
        }
        modes=std::move(next);
        return q;
    }
};
} // namespace cq
} // namespace eon::cardio::coupling
