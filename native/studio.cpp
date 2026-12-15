#include "studio.h"
#include <nlohmann/json.hpp>
#include <algorithm>
#include <cmath>
#include <regex>
#include <set>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
using Json = nlohmann::json;
using Port = std::pair<std::string, std::string>;
void require(bool condition, const std::string& message) {
    if (!condition) throw std::invalid_argument(message);
}

Json parse(const char* input, size_t length) {
    require(input && length && length <= 1048576, "Expected 1 to 1048576 bytes");
    std::vector<std::set<std::string>> keys;
    return Json::parse(input, input + length, [&](int depth, Json::parse_event_t event, Json& value) {
        require(depth < 48, "JSON nesting limit exceeded");
        using Event = Json::parse_event_t;
        if (event == Event::object_start) keys.emplace_back();
        if (event == Event::key)
            require(keys.back().insert(value.get<std::string>()).second, "Duplicate JSON key");
        if (event == Event::object_end) keys.pop_back();
        return true;
    });
}

void fields(const Json& obj, const std::set<std::string>& allowed) {
    require(obj.is_object(), "Expected JSON object");
    for (const auto& kv : obj.items())
        require(allowed.count(kv.key()), "Unknown field: " + kv.key());
}

void check(const Json& doc, const Json& catalog, bool strict) {
    fields(doc, {"version","nodes","edges","settings"});
    require(doc.at("version").is_number_integer() && doc.at("version")==2, "Expected .eon version 2");
    const auto& nodes = doc.at("nodes");
    const auto& edges = doc.at("edges");
    require(nodes.is_array() && nodes.size()<=256 && (!strict || !nodes.empty()), "Invalid node count");
    require(edges.is_array() && edges.size()<=1024, "Invalid edge count");
    if (doc.contains("settings")) {
        fields(doc.at("settings"), {"hr","duration_s","macro_dt_s","max_0d_dt_s","rho","mu","cfl",
            "initial_pressure_pa","integrator","field_stride","periodic","coupling"});

        for (const auto& kv : doc.at("settings").items()) {
            const auto& key = kv.key();
            const auto& v = kv.value();
            bool valid = false;
            if (key=="periodic" || key=="coupling") valid = v.is_object();
            else if (key=="integrator") valid = v=="rk4" || v=="backward_euler";
            else if (key=="field_stride") valid = v.is_number_integer() && v>=1 && v<=100000;
            else if (key=="cfl") valid = v.is_number() && v>0 && v<=1;
            else valid = v.is_number() && (v>0 || key=="initial_pressure_pa");
            require(valid, "Invalid setting: "+key);
        }
    }
    static const std::regex idPattern("[A-Za-z][A-Za-z0-9_]{0,63}");
    std::set<std::string> ids;
    std::set<Port> ports, used;
    size_t cells = 0;
    for (const auto& n : nodes) {
        fields(n, {"id","type","params","x","y"});
        const auto id = n.at("id").get<std::string>();
        const auto kind = n.at("type").get<std::string>();
        require(std::regex_match(id,idPattern) && id.find("EON_")!=0 && ids.insert(id).second,
                "Invalid or duplicate node: " + id);
        require(catalog.contains(kind) && !catalog.at(kind).value("importOnly",false),
                "Unsupported module: " + kind);
        const auto& entry = catalog.at(kind);
        for (const auto& p : entry.at("ports")) ports.emplace(id,p.get<std::string>());
        for (auto key : {"x","y"})
            if (n.contains(key)) require(n.at(key).is_number() && std::abs(n.at(key).get<double>())<=1e7,
                                         "Invalid canvas position: "+id);
        const auto params = n.value("params",Json::object());
        require(params.is_object(), "Expected parameter object: "+id);
        const auto& defaults = entry.at("defaults");
        for (const auto& kv : params.items()) {
            const auto& key = kv.key();
            const auto& v = kv.value();
            bool valid = defaults.contains(key);
            if (key=="activation") valid &= v=="liang_ventricle" || v=="liang_atrium";
            else if (key=="M") valid &= v.is_number_integer() && v>=2 && v<=4000;
            else valid &= v.is_number() && (v>0 || key=="P" || key=="P_pa" || key=="Pd" || key=="V0");
            require(valid, "Invalid parameter: "+id+"."+key);
        }
        if (defaults.contains("M")) cells += params.value("M",defaults.at("M").get<int>());
    }
    require(cells<=20000, "1D cell budget exceeded");
    auto endpoint = [&](const Json& p) {
        fields(p, {"node","port"});
        Port q{p.at("node").get<std::string>(),p.at("port").get<std::string>()};
        require(ports.count(q), "Unknown endpoint: "+q.first+"."+q.second);
        used.insert(q);
        return q;
    };
    std::set<std::pair<Port,Port>> lines;
    for (const auto& e : edges) {
        fields(e, {"a","b"});
        auto a=endpoint(e.at("a")), b=endpoint(e.at("b"));
        if (b<a) std::swap(a,b);
        require(a.first!=b.first && lines.emplace(a,b).second, "Self or duplicate connection");
    }
    if (strict) for (const auto& p : ports)
        require(used.count(p), "Unconnected port: "+p.first+"."+p.second);
}
}

extern "C" const char* eon_validate_v2(const char* data, size_t size, const char* catalog, int strict) {
    static thread_local std::string error;
    try {
        require(catalog, "Missing catalog");
        check(parse(data,size), Json::parse(catalog), strict!=0);
        return nullptr;
    } catch (const std::exception& ex) {
        error=ex.what();
        return error.c_str();
    } catch (...) {
        return "Native validation failed";
    }
}
