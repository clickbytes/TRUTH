"""Controlled host astrometry propagation and observer/emission calculations."""

from __future__ import annotations

import math
from typing import Any

import erfa
import numpy as np


MAS_TO_RAD = math.pi / (180.0 * 3600.0 * 1000.0)
ARCSEC_TO_RAD = math.pi / (180.0 * 3600.0)
AU_KM = 149_597_870.7
PC_KM = 3.0856775814913673e13
C_KM_S = 299_792.458
C_AU_DAY = C_KM_S * 86400.0 / AU_KM
J2000_JD = 2451545.0
J2016_JD_TCB = 2457389.0
RECEPTION_JD_TDB = 2461041.5
JULIAN_YEAR_DAYS = 365.25
LIGHTTIME_TOLERANCE_DAYS = 1.0e-6 / 86400.0
MAS_TO_DEG = 1.0 / 3_600_000.0
TCB_PER_TDB = 1.00000001550519768


def tcb_to_tdb(jd_tcb: float) -> float:
    parts = erfa.tcbtdb(J2000_JD, jd_tcb - J2000_JD)
    return float(parts[0] + parts[1])


def tdb_to_tcb(jd_tdb: float) -> float:
    parts = erfa.tdbtcb(J2000_JD, jd_tdb - J2000_JD)
    return float(parts[0] + parts[1])


RECEPTION_JD_TCB = tdb_to_tcb(RECEPTION_JD_TDB)


SYNTHETIC_CASES = [
    dict(name="stationary", ra_deg=45.0, dec_deg=20.0, pmra_star_mas_yr=0.0,
         pmdec_mas_yr=0.0, parallax_mas=100.0, rv_km_s=0.0),
    dict(name="high-motion", ra_deg=120.0, dec_deg=-30.0, pmra_star_mas_yr=1000.0,
         pmdec_mas_yr=-500.0, parallax_mas=100.0, rv_km_s=50.0),
    dict(name="RA-wrap", ra_deg=359.999, dec_deg=0.2, pmra_star_mas_yr=900.0,
         pmdec_mas_yr=0.0, parallax_mas=100.0, rv_km_s=-20.0),
    dict(name="near-pole", ra_deg=10.0, dec_deg=89.999, pmra_star_mas_yr=500.0,
         pmdec_mas_yr=100.0, parallax_mas=100.0, rv_km_s=30.0),
    dict(name="1000-pc", ra_deg=250.0, dec_deg=10.0, pmra_star_mas_yr=25.0,
         pmdec_mas_yr=-12.0, parallax_mas=1.0, rv_km_s=15.0),
    dict(name="missing-RV", ra_deg=15.0, dec_deg=-60.0, pmra_star_mas_yr=50.0,
         pmdec_mas_yr=20.0, parallax_mas=20.0, rv_km_s=None),
    dict(name="invalid-parallax", ra_deg=210.0, dec_deg=40.0, pmra_star_mas_yr=80.0,
         pmdec_mas_yr=-30.0, parallax_mas=0.0, rv_km_s=10.0),
]


def unit_direction(ra_rad: float, dec_rad: float) -> np.ndarray:
    cd = math.cos(dec_rad)
    return np.array([cd * math.cos(ra_rad), cd * math.sin(ra_rad), math.sin(dec_rad)])


def direction_angles(vector: np.ndarray) -> tuple[float, float]:
    v = np.asarray(vector, dtype=float)
    v = v / np.linalg.norm(v, axis=-1, keepdims=True)
    ra = np.mod(np.arctan2(v[..., 1], v[..., 0]), 2.0 * math.pi)
    dec = np.arctan2(v[..., 2], np.hypot(v[..., 0], v[..., 1]))
    if np.ndim(ra) == 0:
        return float(ra), float(dec)
    return ra, dec  # type: ignore[return-value]


def angular_separation_rad(a: np.ndarray, b: np.ndarray) -> float:
    ua = np.asarray(a, dtype=float)
    ub = np.asarray(b, dtype=float)
    ua = ua / np.linalg.norm(ua, axis=-1, keepdims=True)
    ub = ub / np.linalg.norm(ub, axis=-1, keepdims=True)
    cross = np.linalg.norm(np.cross(ua, ub), axis=-1)
    dot = np.sum(ua * ub, axis=-1)
    values = np.arctan2(cross, dot)
    return float(values) if np.ndim(values) == 0 else values  # type: ignore[return-value]


def _basis(ra_rad: float, dec_rad: float) -> tuple[np.ndarray, np.ndarray]:
    east = np.array([-math.sin(ra_rad), math.cos(ra_rad), 0.0])
    north = np.array([-math.sin(dec_rad) * math.cos(ra_rad),
                      -math.sin(dec_rad) * math.sin(ra_rad), math.cos(dec_rad)])
    return east, north


def b0_direction(ra_deg: float, dec_deg: float) -> np.ndarray:
    return unit_direction(math.radians(ra_deg), math.radians(dec_deg))


def b1_direction(ra_deg: float, dec_deg: float, pmra_star_mas_yr: float,
                  pmdec_mas_yr: float, epoch_jd_tcb: float = RECEPTION_JD_TCB) -> np.ndarray:
    """Constant angular tangent motion integrated as a great circle."""
    ra0, dec0 = math.radians(ra_deg), math.radians(dec_deg)
    u = unit_direction(ra0, dec0)
    east, north = _basis(ra0, dec0)
    tangent = (pmra_star_mas_yr * MAS_TO_RAD * east
               + pmdec_mas_yr * MAS_TO_RAD * north)
    speed = float(np.linalg.norm(tangent))
    years = (epoch_jd_tcb - J2016_JD_TCB) / JULIAN_YEAR_DAYS
    if speed == 0.0 or years == 0.0:
        return u
    return math.cos(speed * years) * u + math.sin(speed * years) * tangent / speed


def _erfa_pmra_coordinate_rad_yr(ra_rad: float, dec_rad: float,
                                 pmra_star_mas_yr: float) -> float:
    cosine = math.cos(dec_rad)
    if abs(cosine) < 1e-14 and pmra_star_mas_yr != 0.0:
        raise ValueError("pmra_star cannot be represented at an exact celestial pole")
    return pmra_star_mas_yr * MAS_TO_RAD / cosine


def _starpv(ra_deg: float, dec_deg: float, pmra_star_mas_yr: float,
            pmdec_mas_yr: float, parallax_mas: float, rv_km_s: float) -> tuple[np.ndarray, int]:
    ra, dec = math.radians(ra_deg), math.radians(dec_deg)
    pmra = _erfa_pmra_coordinate_rad_yr(ra, dec, pmra_star_mas_yr)
    result = erfa.starpv(ra, dec, pmra, pmdec_mas_yr * MAS_TO_RAD,
                         parallax_mas / 1000.0, rv_km_s)
    # pyerfa exposes the SOFA pv-vector as a structured scalar with `p` and `v`.
    pv = np.stack((np.asarray(result["p"], dtype=float), np.asarray(result["v"], dtype=float)))
    return pv, 0


def _b2_state(case: dict[str, Any]) -> dict[str, Any]:
    if case.get("parallax_mas") is None or not math.isfinite(float(case["parallax_mas"])):
        raise ValueError("missing or nonfinite parallax")
    if float(case["parallax_mas"]) <= 0.0:
        raise ValueError("nonpositive parallax")
    if case.get("rv_km_s") is None or not math.isfinite(float(case["rv_km_s"])):
        raise ValueError("missing radial velocity")

    pv, status = _starpv(float(case["ra_deg"]), float(case["dec_deg"]),
                         float(case["pmra_star_mas_yr"]), float(case["pmdec_mas_yr"]),
                         float(case["parallax_mas"]), float(case["rv_km_s"]))
    if status != 0:
        raise ValueError(f"ERFA starpv status {status}")
    p_emission_au = pv[0]
    v_au_day = pv[1]
    reference_lighttime_days = float(np.linalg.norm(p_emission_au) / C_AU_DAY)
    # ERFA starpv returns the barycentric position at source emission.  Advancing
    # by the catalog light-time reconstructs the simultaneous position at J2016.0.
    r_ref_au = p_emission_au + v_au_day * reference_lighttime_days
    return {"r_ref_au": r_ref_au, "v_au_day": v_au_day,
            "reference_lighttime_days": reference_lighttime_days,
            "starpv_status": status}


def _source_position(state: dict[str, Any], jd_tcb: float) -> np.ndarray:
    return state["r_ref_au"] + state["v_au_day"] * (jd_tcb - J2016_JD_TCB)


def solve_emission(state: dict[str, Any], observation_jd_tcb: float = RECEPTION_JD_TCB,
                   observer_au: np.ndarray | None = None) -> dict[str, Any]:
    observer = np.zeros(3) if observer_au is None else np.asarray(observer_au, dtype=float)
    reception_position = _source_position(state, observation_jd_tcb)
    initial_distance_au = float(np.linalg.norm(reception_position - observer))
    # Iterate the small delay relative to reception instead of subtracting two
    # large Julian dates; this preserves the frozen sub-microsecond tolerance.
    delay_days = -initial_distance_au / C_AU_DAY
    iterations = 0
    for iterations in range(1, 101):
        position = state["r_ref_au"] + state["v_au_day"] * (observation_jd_tcb - J2016_JD_TCB + delay_days)
        updated = -float(np.linalg.norm(position - observer)) / C_AU_DAY
        if abs(updated - delay_days) <= LIGHTTIME_TOLERANCE_DAYS:
            delay_days = updated
            break
        delay_days = updated
    else:
        raise RuntimeError("emission-time fixed point did not converge within 100 iterations")
    emission_position = state["r_ref_au"] + state["v_au_day"] * (observation_jd_tcb - J2016_JD_TCB + delay_days)
    distance_au = float(np.linalg.norm(emission_position - observer))
    residual_s = abs((delay_days + distance_au / C_AU_DAY) * 86400.0)
    if residual_s > 1.0:
        raise RuntimeError(f"light-time residual {residual_s:g} s exceeds 1 s")
    emission_jd_tcb = observation_jd_tcb + delay_days
    return {"emission_jd_tcb": emission_jd_tcb, "emission_jd_tdb": tcb_to_tdb(emission_jd_tcb), "delay_days": delay_days, "iterations": iterations,
            "residual_s": residual_s, "distance_au": distance_au,
            "apparent_direction": (emission_position - observer) / distance_au,
            "simultaneous_direction": reception_position / np.linalg.norm(reception_position)}


def erfa_pmsafe_direction(case: dict[str, Any], epoch_jd_tdb: float = RECEPTION_JD_TDB) -> np.ndarray:
    ra, dec = math.radians(float(case["ra_deg"])), math.radians(float(case["dec_deg"]))
    pmra = _erfa_pmra_coordinate_rad_yr(ra, dec, float(case["pmra_star_mas_yr"]))
    result = erfa.pmsafe(ra, dec, pmra * TCB_PER_TDB,
                         float(case["pmdec_mas_yr"]) * MAS_TO_RAD * TCB_PER_TDB,
                         float(case["parallax_mas"]) / 1000.0, float(case["rv_km_s"]),
                         J2000_JD, tcb_to_tdb(J2016_JD_TCB) - J2000_JD,
                         J2000_JD, epoch_jd_tdb - J2000_JD)
    if isinstance(result, tuple) and len(result) >= 2:
        ra2, dec2 = float(result[0]), float(result[1])
    else:
        raise RuntimeError("unexpected ERFA pmsafe return value")
    return unit_direction(ra2, dec2)


def case_models(case: dict[str, Any]) -> dict[str, Any]:
    base = dict(case)
    b0 = b0_direction(float(case["ra_deg"]), float(case["dec_deg"]))
    b1 = b1_direction(float(case["ra_deg"]), float(case["dec_deg"]),
                      float(case["pmra_star_mas_yr"]), float(case["pmdec_mas_yr"]))
    result: dict[str, Any] = {
        "case": case["name"],
        "b0": _direction_record(b0),
        "b1": _direction_record(b1),
        "b0_to_b1_separation_mas": angular_separation_rad(b0, b1) / MAS_TO_RAD,
    }
    try:
        state = _b2_state(case)
        solved = solve_emission(state)
        b2_app = solved["apparent_direction"]
        erfa_direction = erfa_pmsafe_direction(case)
        result["b2_status"] = "admitted"
        result["b2_simultaneous"] = _direction_record(solved["simultaneous_direction"])
        result["b2_apparent"] = _direction_record(b2_app)
        result["b0_vs_erfa_pmsafe_mas"] = angular_separation_rad(b0, erfa_direction) / MAS_TO_RAD
        result["b1_vs_erfa_pmsafe_mas"] = angular_separation_rad(b1, erfa_direction) / MAS_TO_RAD
        result["b2_apparent_vs_erfa_pmsafe_mas"] = angular_separation_rad(b2_app, erfa_direction) / MAS_TO_RAD
        result["observer_emission"] = _emission_record(solved)
    except (ValueError, RuntimeError) as exc:
        result["b2_status"] = "excluded"
        result["b2_exclusion_reason"] = str(exc)
        result["erfa_reference_status"] = "excluded"
        result["erfa_reference_exclusion_reason"] = str(exc)
    return result


def _direction_record(direction: np.ndarray) -> dict[str, float]:
    ra, dec = direction_angles(direction)
    return {"ra_deg": math.degrees(ra), "dec_deg": math.degrees(dec), "frame": "ICRS"}


def _emission_record(solved: dict[str, Any]) -> dict[str, Any]:
    record = {k: v for k, v in solved.items() if k not in ("apparent_direction", "simultaneous_direction")}
    record["apparent_direction"] = _direction_record(solved["apparent_direction"])
    record["simultaneous_direction"] = _direction_record(solved["simultaneous_direction"])
    record["observer_origin"] = "Solar System barycentre, fixed ICRS origin"
    record["observation_jd_tdb"] = RECEPTION_JD_TDB
    record["observation_jd_tcb"] = RECEPTION_JD_TCB
    return record


def _perturb_case(case: dict[str, Any], draws: np.ndarray) -> list[dict[str, Any]]:
    rows = []
    ra0, dec0 = math.radians(case["ra_deg"]), math.radians(case["dec_deg"])
    cosine = math.cos(dec0)
    for d in draws:
        ra = ra0 + d[0] * MAS_TO_RAD / cosine
        dec = dec0 + d[1] * MAS_TO_RAD
        rows.append({**case,
                     "ra_deg": math.degrees(ra) % 360.0,
                     "dec_deg": math.degrees(dec),
                     "pmra_star_mas_yr": case["pmra_star_mas_yr"] + d[2],
                     "pmdec_mas_yr": case["pmdec_mas_yr"] + d[3],
                     "parallax_mas": case["parallax_mas"] + d[4],
                     "rv_km_s": case["rv_km_s"] + d[5]})
    return rows


def uncertainty_coverage(seed: int = 48, n_draws: int = 10_000) -> list[dict[str, Any]]:
    """Held-out pseudo-observation coverage with a split-sample spherical cap."""
    rng = np.random.Generator(np.random.PCG64(seed))
    sigmas = np.array([0.1, 0.1, 0.1, 0.1, 0.1, 1.0])
    cov = np.diag(sigmas**2)
    output = []
    for case in SYNTHETIC_CASES:
        try:
            truth = case_models(case)
            if truth["b2_status"] != "admitted":
                output.append({"case": case["name"], "status": "excluded",
                               "reason": truth["b2_exclusion_reason"], "seed": seed,
                               "rng": "NumPy PCG64", "draws_total": 0,
                               "calibration_draws": 0, "evaluation_draws": 0})
                continue
            true_direction = np.array([
                math.cos(math.radians(truth["b2_apparent"]["dec_deg"])) * math.cos(math.radians(truth["b2_apparent"]["ra_deg"])),
                math.cos(math.radians(truth["b2_apparent"]["dec_deg"])) * math.sin(math.radians(truth["b2_apparent"]["ra_deg"])),
                math.sin(math.radians(truth["b2_apparent"]["dec_deg"]))])
            draws = rng.multivariate_normal(np.zeros(6), cov, size=n_draws)
            perturbed = _perturb_case(case, draws)
            propagated = []
            valid = 0
            failure_reasons: dict[str, int] = {}
            for row in perturbed:
                try:
                    state = _b2_state(row)
                    propagated.append(solve_emission(state)["apparent_direction"])
                    valid += 1
                except (ValueError, RuntimeError) as exc:
                    propagated.append(np.full(3, np.nan))
                    reason = str(exc)
                    failure_reasons[reason] = failure_reasons.get(reason, 0) + 1
            vectors = np.asarray(propagated)
            calibration = vectors[:n_draws // 2]
            evaluation = vectors[n_draws // 2:]
            calibration = calibration[np.all(np.isfinite(calibration), axis=1)]
            evaluation = evaluation[np.all(np.isfinite(evaluation), axis=1)]
            calibration_dist = np.asarray([angular_separation_rad(v, true_direction) for v in calibration]) / MAS_TO_RAD
            cap_mas = float(np.quantile(calibration_dist, 0.95, method="linear"))
            evaluation_dist = np.asarray([angular_separation_rad(v, true_direction) for v in evaluation]) / MAS_TO_RAD
            covered = int(np.count_nonzero(evaluation_dist <= cap_mas))
            n_eval = int(evaluation_dist.size)
            coverage = covered / n_eval if n_eval else math.nan
            output.append({"case": case["name"], "seed": seed, "rng": "NumPy PCG64",
                           "status": "computed", "draws_total": n_draws,
                           "calibration_draws": int(len(calibration)),
                           "evaluation_draws": n_eval, "excluded_draws": n_draws - valid,
                           "excluded_draw_reasons": failure_reasons,
                           "cap_95_mas": cap_mas, "coverage": coverage,
                           "coverage_binomial_se": math.sqrt(coverage * (1.0 - coverage) / n_eval) if n_eval else None})
        except (ValueError, RuntimeError) as exc:
            output.append({"case": case["name"], "status": "error", "reason": str(exc),
                           "seed": seed, "rng": "NumPy PCG64", "draws_total": 0,
                           "calibration_draws": 0, "evaluation_draws": 0})
    return output


def pilot_case_from_row(row: dict[str, Any]) -> tuple[dict[str, Any] | None, str | None]:
    """Map the A1 schema to the normalized astrometry used by this adapter."""
    if row.get("identity_status") != "accepted":
        return None, row.get("missing_reason") or f"identity status: {row.get('identity_status')}"
    ast = row.get("astrometry")
    if not isinstance(ast, dict):
        return None, row.get("missing_reason") or "accepted identity has no astrometry object"
    release = row.get("gaia_release") or ast.get("gaia_release")
    if release is not None and str(release).lower() not in ("gaia dr3", "gaiadr3", "dr3"):
        return None, f"unsupported Gaia release: {release}"
    frame = ast.get("frame")
    if frame is not None and str(frame).upper() != "ICRS":
        return None, f"unsupported astrometric frame: {frame}"
    reference_epoch = ast.get("ref_epoch_jyear")
    if reference_epoch is not None and abs(float(reference_epoch) - 2016.0) > 1e-12:
        return None, f"unsupported astrometric reference epoch: {reference_epoch}"
    required = ("ra_deg", "dec_deg", "pmra_cosdec_mas_per_yr", "pmdec_mas_per_yr", "parallax_mas")
    missing = [key for key in required if ast.get(key) is None]
    if missing:
        return None, "missing astrometry field(s): " + ", ".join(missing)
    return {
        "name": str(row.get("planet", "unknown")),
        "ra_deg": float(ast["ra_deg"]),
        "dec_deg": float(ast["dec_deg"]),
        "pmra_star_mas_yr": float(ast["pmra_cosdec_mas_per_yr"]),
        "pmdec_mas_yr": float(ast["pmdec_mas_per_yr"]),
        "parallax_mas": float(ast["parallax_mas"]),
        "rv_km_s": ast.get("radial_velocity_km_per_s"),
    }, None
