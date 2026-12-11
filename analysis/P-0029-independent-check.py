"""Independent standard-library arithmetic check for the P-0029 C# output."""
import json
import math
from pathlib import Path

result_path = Path("results/P-0029-solar-cube.json")
result = json.loads(result_path.read_text(encoding="utf-8"))
intrinsic = [1.00, 0.80, 0.60, 0.40, 0.20]
low_tau = [0.02] * 5
high_tau = [0.02, 0.02, 0.02, 0.02, 2.00]
channels = result["absorption_model"]["channels"]
flux_checks = []
for index, channel in enumerate(channels):
    expected_low = intrinsic[index] * math.exp(-low_tau[index])
    expected_high = intrinsic[index] * math.exp(-high_tau[index])
    expected_difference = abs(expected_low - expected_high)
    flux_checks.append(
        abs(expected_low - channel["low_absorption_flux"]) <= 1e-12
        and abs(expected_high - channel["high_absorption_flux"]) <= 1e-12
        and abs(expected_difference - channel["absolute_alternative_difference"]) <= 1e-12
        and abs(channel["high_tau_corrected_flux"] - intrinsic[index]) <= 1e-12
    )

au_m = 149_597_870_700.0
ly_m = 9_460_730_472_580_800.0
half_width = 0.5
earth_x = au_m / ly_m
titan_y = 9.5 * au_m / ly_m
earth_path = min(half_width, earth_x) - (-half_width)
titan_path = min(half_width, 0.0) - (-half_width)
earth_impact = 0.0
titan_impact = abs(titan_y)
geometry = result["observer_geometry_controls"]["controls"]
geometry_ok = (
    abs(geometry[0]["path_inside_cube_ly"] - earth_path) <= 1e-12
    and abs(geometry[1]["path_inside_cube_ly"] - titan_path) <= 1e-12
    and abs(geometry[0]["impact_parameter_ly"] - earth_impact) <= 1e-12
    and abs(geometry[1]["impact_parameter_ly"] - titan_impact) <= 1e-12
)

check = {
    "method": "independent Python 3 standard-library evaluation of exp(-tau) and analytic slab intersections",
    "outcome_read_from": str(result_path),
    "beer_lambert_and_recovery_checks_each_within_1e-12": flux_checks,
    "earth_expected_path_ly": earth_path,
    "titan_expected_path_ly": titan_path,
    "earth_expected_impact_parameter_ly": earth_impact,
    "titan_expected_impact_parameter_ly": titan_impact,
    "geometry_matches_within_1e-12": geometry_ok,
    "all_checks_pass": all(flux_checks) and geometry_ok,
}
Path("results/P-0029-independent-check.json").write_text(
    json.dumps(check, indent=2) + "\n", encoding="utf-8"
)
print(json.dumps(check, indent=2))
