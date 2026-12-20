"""Apply the standalone 1D stepping overlay to the staged Cardio1D sources."""
from pathlib import Path
import shutil

SOURCE = Path(__file__).resolve().parents[1] / "native" / "smalltree"


def install(one):
    def edit(name, changes):
        file = one / name
        text = file.read_text(encoding="utf-8")
        for before, after, count in changes:
            if text.count(before) != count:
                raise ValueError(f"Review updated {name} at {before}")
            text = text.replace(before, after)
        file.write_text(text, encoding="utf-8")

    for name in ("step_team.hpp", "advance.inc", "history.hpp", "outlet_batch.hpp"):
        shutil.copyfile(SOURCE / name, one / "include" / name)
    edit("include/VesselPlan.h", [
        ("    explicit VesselPlan(const YAML::Node& config);",
         """    explicit VesselPlan(const YAML::Node& config);
    VesselPlan(const YAML::Node& config, int workerCount);
    int workerCount() const { return groups; }
#include "advance.inc"
""", 1),
    ])
    edit("VesselPlan.cpp", [
        ("VesselPlan::VesselPlan(const YAML::Node& config) {",
         """VesselPlan::VesselPlan(const YAML::Node& config) : VesselPlan(config, 1) {}

VesselPlan::VesselPlan(const YAML::Node& config, int workerCount) {
    if (workerCount < 1 || (workerCount > 1 && std::size_t(workerCount) > config["network"].size()))
        throw std::invalid_argument("Invalid 1D partition count");
    groups = workerCount;""", 1),
        ("    for (const auto& node : net) meshes.push_back(Artery::readMesh(node));",
         """    long long cells = 0;
    for (const auto& node : net) {
        meshes.push_back(Artery::readMesh(node));
        cells += meshes.back().M;
    }
    // Three synchronization points per step dominate on coarse networks.
    groups = int(std::clamp(cells / 256, 1LL, static_cast<long long>(groups)));""", 1),
    ])
    # Reuse upstream's workload estimates without requiring libgomp.
    edit("NodePlan.cpp", [
        ("#if defined(HREATS_NODE_PLAN) && defined(_OPENMP)",
         "#if !defined(_OPENMP) || defined(HREATS_NODE_PLAN)", 2),
    ])
    edit("ArteryNode.cpp", [
        ('#include "ArteryNode.h"', '#include "ArteryNode.h"\n#include "outlet_batch.hpp"', 1),
        ("            for (auto id : bins[g]) solveOne(id);",
         "            eon::studio::solveNodeBatch(artery, NetNodeLists, timeInfo, bins[g], solveOne);", 1),
    ])
    signature = "void solveOutletSST(Artery &vessel, const TimeInfo &timeInfo, int nodeIndex)"
    prepared = signature.replace("SST(", "SSTPrepared(").replace("nodeIndex)", "nodeIndex, double history)")
    edit("include/boundaryConditions.h", [(signature + ";", signature + ";\n" + prepared + ";", 1)])
    boundary = (one / "boundaryConditions.cpp").read_text(encoding="utf-8")
    first = boundary.index("    double pterms = 0.0;", boundary.index(signature))
    last = boundary.index("    double W2M =", first)
    if "pterms *= k;" not in boundary[first:last]:
        raise ValueError("Review updated SST integration weights")
    edit("boundaryConditions.cpp", [
        ('#include<boundaryConditions.h>', '#include<boundaryConditions.h>\n#include "history.hpp"', 1),
        (signature + " {", signature + """ {
    const eon::studio::HistoryView input{vessel.tree->pL.data(), vessel.tree->yy.data()};
    const double history = timeInfo.step > static_cast<std::uint64_t>(timeInfo.tmstps)
        ? eon::studio::historyDot<1>(&input, timeInfo.tmstps, timeInfo.stSlot())[0] : 0.;
    solveOutletSSTPrepared(vessel, timeInfo, nodeIndex, history);
}

""" + prepared + " {", 1),
        (boundary[first:last], "    const double pterms = history * k;\n\n", 1),
    ])
    # For MC slopes the legacy ratios, limiter and asymmetric slopes are dead.
    artery = (one / "Artery.cpp").read_text(encoding="utf-8")
    start = artery.rindex("#if defined(_OPENMP)", 0, artery.index("        rA[i] = (fabs("))
    end = artery.index("    if(mcReconstruction) {", start)
    legacy = artery[start:end]
    if "phirQ[i] = superbee" not in legacy or "deltaAdeltaXr[i] =" not in legacy:
        raise ValueError("Review updated 1D limiter")
    edit("Artery.cpp", [
        ('const auto reconstruction=node["reconstruction"].as<std::string>("legacy");',
         """const auto defaultSlope = solverConfig && solverConfig["reconstruction"]
        ? solverConfig["reconstruction"].as<std::string>() : std::string("legacy");
    if (defaultSlope != "mc" && defaultSlope != "legacy") invalid("solver.reconstruction must be legacy or mc");
    const auto reconstruction=node["reconstruction"].as<std::string>(defaultSlope);""", 1),
        (legacy, "    if (!mcReconstruction) {\n" + legacy + "    }\n", 1),
    ])
    edit("CMakeLists.txt", [
        ("target_compile_features(eoncardio1d PUBLIC cxx_std_20)",
         """target_compile_features(eoncardio1d PUBLIC cxx_std_20)
find_package(Threads REQUIRED)
target_link_libraries(${PROJECT_NAME} PRIVATE Threads::Threads)
if(CMAKE_CXX_COMPILER_ID MATCHES "GNU|Clang")
    set_property(SOURCE Artery.cpp ArteryNode.cpp boundaryConditions.cpp APPEND PROPERTY
        COMPILE_OPTIONS $<$<CONFIG:Release>:-O3> -fno-fast-math -ffp-contract=off -fno-math-errno)
endif()""", 1),
    ])
    edit("main.cpp", [
        ('#include "VesselPlan.h"', '#include "VesselPlan.h"\n#include "step_team.hpp"', 1),
        ("    VesselPlan plan(config);",
         """    using eon::studio::StepTeam;
    const auto workers = !option.parameterModel && !option.tuneWK && testCase == "default"
        ? StepTeam::count(network.size()) : 1;
    VesselPlan plan(config, workers);""", 1),
        ("    std::size_t cuffRetries=0;",
         """    StepTeam team(ordinary && !junctions.enabled() && !cuff.enabled()
        ? std::min(workers, plan.workerCount()) : 1);
    std::cout << "1D step workers: " << team.size() << "\\n";
    std::size_t cuffRetries=0;""", 1),
        ("            plan.advanceOneStep(timeInfo, NetNodeLists);",
         "            plan.advanceStudio(team, timeInfo, NetNodeLists);", 1),
    ])
