// Build host only. Reflect the public configuration contract, never object
// layout, private simulation state or fields supplied by an untrusted project.
#include <eoncardio0d/cardio.hpp>
#include <array>
#include <cmath>
#include <iostream>
#include <iomanip>
#include <string_view>
#include <type_traits>
#include <tuple>
#include "vessel_inputs.inc"

namespace eon::cardio::reflection {
using Key = std::string_view;
struct Field {
    Key name;
    bool accepted=false, numeric=false, optional=false, read=false;
};
struct Contract {
    std::array<Field,128> fields{};
    size_t count=0;
    constexpr Field& get(Key name) {
        for(size_t i=0;i<count;i++) if(fields[i].name==name)return fields[i];
        if(count==fields.size())throw "too many fields";
        fields[count].name=name;
        return fields[count++];
    }
};
// Execute the solver's actual expand() overload at compile time. Only fields
// BOTH declared for the selected branch and read by this parser are public.
struct Object {
    Contract& contract;
    Key type,activation;
    constexpr void fields(std::initializer_list<const char*> keys) const {
        for(auto key:keys)contract.get(key).accepted=true;
    }
    constexpr std::string text(Key key) const {
        contract.get(key).read=true;
        return std::string(key=="type"?type:key=="activation"?activation:"test");
    }
    constexpr double numeric(Key key,bool optional) const {
        auto& field=contract.get(key);
        field.read=field.numeric=true;
        field.optional=optional;
        return 1.0;
    }
    constexpr double number(Key k) const {return numeric(k,false);}
    constexpr double optional(Key k) const {return numeric(k,true);}
    [[noreturn]] void fail(const std::string& s) const {throw s;}
};
constexpr void record_layer(Config&,const CoronaryLayer&) {}
#include "expand.inc"
consteval Contract describe(Key type,Key activation) {
    Contract c;
    Config cfg;
    expand(cfg,Object{c,type,activation});
    for(size_t i=0;i<c.count;i++)
        if(c.fields[i].accepted&&!c.fields[i].read)throw "unclassified public input";
    return c;
}

// GCC's C++20 NTTP signature carries the declared name of each member.
// The generated instantiations pass member pointers, not a second string catalog.
template<auto Member> consteval Key member_name() {
    constexpr Key sig=__PRETTY_FUNCTION__;
    constexpr auto start=sig.find("::",sig.find("Member = ")+9);
    constexpr auto end=sig.find_first_of(");]",start);
    static_assert(start!=Key::npos&&end!=Key::npos,"unsupported reflection signature");
    return sig.substr(start+2,end-start-2);
}
inline constexpr VesselInputs vessel{};
template<auto Member> consteval auto scalar() {
    using Value=std::remove_cvref_t<decltype(vessel.*Member)>;
    static_assert(std::is_arithmetic_v<Value>);
    return std::tuple{member_name<Member>(),std::is_integral_v<Value>,double(vessel.*Member)};
}
void emit(Key type,Key activation,const Contract& c){
    for(size_t i=0;i<c.count;i++){
        const auto& f=c.fields[i];
        if(f.accepted)std::cout<<type<<'\t'<<activation<<'\t'<<f.name<<'\t'
            <<(f.numeric?"real":"text")<<'\t'<<(f.optional?"0":"")<<'\n';
    }
}
template<auto Member> consteval double initial_value() {
    Config config;
    static_assert(std::is_floating_point_v<std::remove_cvref_t<decltype(config.*Member)>>);
    return config.*Member;
}
template<auto Member> void global(Key key,bool optional){
    constexpr double initial=initial_value<Member>();
    std::cout<<"@global\t\t"<<key<<"\treal\t"<<(optional ? 0.0 : initial)<<'\n';
}
void blood(Key key,double initial){
    std::cout<<"@blood\t\t"<<key<<"\treal\t"<<initial<<'\n';
}
void reflect(){
#include "instantiate.inc"
}
}
int main(){
    std::cout<<std::setprecision(17);
    eon::cardio::reflection::reflect();
}
