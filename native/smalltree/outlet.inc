// Included by the Studio build of Artery.cpp. The public YAML fields retain
// their historical units. All geometry and tube calculations are in SI.
void Artery::initialSST(const YAML::Node& node, int steps, double period)
{
    using namespace eon::cardio1d::micro;
    Geometry geom;
    geom.root = Rd;
    geom.cutoff = node["rmin"].as<double>(0.0003);
    geom.rho = rho;
    geom.mu = mu;
    geom.k1 = node["fa1"].as<double>(geom.k1);
    geom.k2 = node["fa2"].as<double>(geom.k2);
    geom.k3 = node["fa3"].as<double>(geom.k3);
    geom.leafR = node["trmrst"].as<double>(0.) * periodic::resistanceSI;
    geom.exponent = node["expo"].as<double>(2.7);
    geom.asymmetry = node["asym"].as<double>(0.4048);
    if (geom.cutoff >= geom.root || steps < 1)
        throw std::invalid_argument("SST needs a positive sample count and rmin < Rd");
    if (bool(node["expo"]) != bool(node["asym"]) || bool(node["alpha"]) != bool(node["beta"]))
        throw std::invalid_argument("SST needs both expo/asym or both alpha/beta");

    std::optional<Tree::Daughters> ratios;
    if (!node["asym"] && node["alpha"])
        ratios = Tree::Daughters{node["alpha"].as<double>(), node["beta"].as<double>()};
    const Tree bed(geom, ratios);
    const double pressureScale = (rho / 1000.) * g_cgs * Lr_cgs / q_cgs;
    const double scaledPeriod = period * q_cgs / Lr3_cgs;
    auto response = periodic::solve(bed, steps, period, pressureScale / scaledPeriod);
    periodic::write(response, geom.root, geom.cutoff, period);
    tree = std::make_unique<StructureTreeState>();
    tree->yy = std::move(response.kernel);
    tree->pL.assign(steps, 0.);
    Pout = node["Pout"].as<double>(0.);
}
