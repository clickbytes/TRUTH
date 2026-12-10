#!/usr/bin/env python3
"""Reproduce the registered P-0021 endpoint and held-out H I audit."""

from __future__ import annotations

import csv
import hashlib
import json
import math
import platform
from pathlib import Path

import numpy as np
from astropy.table import Table


ROOT = Path(__file__).resolve().parents[1]
INPUT = ROOT / "sources" / "P-0021-TargetTable.ecsv"
OUT = ROOT / "results" / "P-0021"
EXPECTED_GIT_BLOB = "919c6cc4b045702d09b74380dbe967f4f9778a80"
EXPECTED_SHA256 = "06b22de81205b06a02669ec9c9750e7fd1a84b5ddd8b21c5ea8342647753803c"
LIGHTYEARS_PER_PC = 3.261563777
TARGET_COLUMNS = [
    "Latex Name", "l", "b", "distance (pc)", "N(HI)",
    "N(HI) uncertainty", "N(HI) uncertainty adjusted", "nhi",
    "nhi uncertainty", "nhi uncertainty adjusted", "Instrument/Grating",
    "N(HI) source numbers",
]


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def git_blob_sha1(data: bytes) -> str:
    return hashlib.sha1(b"blob " + str(len(data)).encode("ascii") + b"\0" + data).hexdigest()


def as_float(value: object) -> float | None:
    if np.ma.is_masked(value):
        return None
    result = float(value)
    return result if math.isfinite(result) else None


def main() -> None:
    raw = INPUT.read_bytes()
    actual_blob = git_blob_sha1(raw)
    actual_sha256 = sha256(raw)
    if actual_blob != EXPECTED_GIT_BLOB or actual_sha256 != EXPECTED_SHA256:
        raise SystemExit(
            f"Input checksum mismatch: git blob {actual_blob}, SHA-256 {actual_sha256}"
        )

    table = Table.read(INPUT, format="ascii.ecsv")
    if table.colnames != TARGET_COLUMNS:
        raise SystemExit(f"Unexpected ECSV schema: {table.colnames!r}")
    if len(table) != 164:
        raise SystemExit(f"Unexpected row count: {len(table)}")

    names = [str(x) for x in table["Latex Name"]]
    if len(set(names)) != len(names):
        raise SystemExit("Target identifiers are not unique; frozen name-based split is ambiguous")

    # Source-level audit keeps all published fields. The ECSV has no bound/limit
    # status column; retain its literal numeric values and report this limitation.
    rows = []
    for row_i, row in enumerate(table):
        rows.append(
            {
                "source_row_1based": row_i + 1,
                "target_id": str(row["Latex Name"]),
                "galactic_l_deg": as_float(row["l"]),
                "galactic_b_deg": as_float(row["b"]),
                "distance_pc": as_float(row["distance (pc)"]),
                "log10_N_HI_cm-2": as_float(row["N(HI)"]),
                "reported_N_HI_uncertainty_dex": as_float(row["N(HI) uncertainty"]),
                "adjusted_N_HI_uncertainty_dex": as_float(row["N(HI) uncertainty adjusted"]),
                "source_nhi_average_cm-3": as_float(row["nhi"]),
                "source_nhi_uncertainty_cm-3": as_float(row["nhi uncertainty"]),
                "source_nhi_adjusted_uncertainty_cm-3": as_float(row["nhi uncertainty adjusted"]),
                "instrument_grating": str(row["Instrument/Grating"]),
                "source_numbers": int(row["N(HI) source numbers"]),
            }
        )

    # Explicit row eligibility and split use the prespecified stable identifier.
    holdout_cutoff = (1 << 64) // 4
    for row in rows:
        reason = []
        if row["distance_pc"] is None or row["distance_pc"] <= 0:
            reason.append("invalid_distance")
        if row["galactic_l_deg"] is None or row["galactic_b_deg"] is None:
            reason.append("invalid_direction")
        if row["log10_N_HI_cm-2"] is None:
            reason.append("missing_or_nonfinite_log_column")
        row["eligibility_reason"] = ";".join(reason)
        row["eligible_numeric_reported_value_used_as_point_assumption"] = not reason
        key = f"P-0021|20261211|{row['target_id']}".encode("utf-8")
        row["split_sha256"] = hashlib.sha256(key).hexdigest()
        row["split"] = "holdout" if int(row["split_sha256"][:16], 16) < holdout_cutoff else "train"
        # The source provides numeric values only and no censoring qualifier.
        row["explicit_limit_flag_in_source"] = False

    OUT.mkdir(parents=True, exist_ok=True)
    audit_fields = list(rows[0].keys())
    with (OUT / "row-audit.csv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=audit_fields)
        writer.writeheader()
        writer.writerows(rows)

    valid_distances = [r for r in rows if r["distance_pc"] is not None and r["distance_pc"] > 0]
    valid_directions = [
        r for r in valid_distances
        if r["galactic_l_deg"] is not None and r["galactic_b_deg"] is not None
    ]
    endpoint_rows = []
    coverage = []
    golden_ratio = (1 + math.sqrt(5)) / 2
    n_sky = 4096
    indices = np.arange(n_sky, dtype=np.float64)
    sky_z = 1.0 - 2.0 * (indices + 0.5) / n_sky
    sky_lon = 2.0 * math.pi * indices / golden_ratio
    sky_xy = np.sqrt(1.0 - sky_z * sky_z)
    sky = np.column_stack((sky_xy * np.cos(sky_lon), sky_xy * np.sin(sky_lon), sky_z))

    for radius_ly in (1, 4, 16):
        inside = [r for r in valid_directions if r["distance_pc"] * LIGHTYEARS_PER_PC <= radius_ly]
        inside.sort(key=lambda r: (r["distance_pc"], r["target_id"]))
        for r in inside:
            endpoint_rows.append(
                {
                    "radius_ly": radius_ly,
                    "target_id": r["target_id"],
                    "distance_pc": r["distance_pc"],
                    "distance_ly": r["distance_pc"] * LIGHTYEARS_PER_PC,
                    "galactic_l_deg": r["galactic_l_deg"],
                    "galactic_b_deg": r["galactic_b_deg"],
                }
            )
        if inside:
            l = np.radians([r["galactic_l_deg"] for r in inside])
            b = np.radians([r["galactic_b_deg"] for r in inside])
            endpoints = np.column_stack((np.cos(b) * np.cos(l), np.cos(b) * np.sin(l), np.sin(b)))
            dots = np.clip(sky @ endpoints.T, -1.0, 1.0)
            nearest_deg = np.degrees(np.arccos(np.max(dots, axis=1)))
            angular = {
                "nearest_endpoint_separation_median_deg": float(np.percentile(nearest_deg, 50)),
                "nearest_endpoint_separation_p95_deg": float(np.percentile(nearest_deg, 95)),
                "nearest_endpoint_separation_max_deg": float(np.max(nearest_deg)),
            }
        else:
            angular = {
                "nearest_endpoint_separation_median_deg": None,
                "nearest_endpoint_separation_p95_deg": None,
                "nearest_endpoint_separation_max_deg": None,
            }
        coverage.append(
            {
                "radius_ly": radius_ly,
                "endpoint_count": len(inside),
                "fraction_of_finite_positive_distance_rows": len(inside) / len(valid_distances),
                **angular,
            }
        )
    with (OUT / "endpoint-inclusions.csv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(endpoint_rows[0].keys()) if endpoint_rows else [
            "radius_ly", "target_id", "distance_pc", "distance_ly", "galactic_l_deg", "galactic_b_deg"
        ])
        writer.writeheader()
        writer.writerows(endpoint_rows)

    eligible = [r for r in rows if r["eligible_numeric_reported_value_used_as_point_assumption"]]
    train = [r for r in eligible if r["split"] == "train"]
    holdout = [r for r in eligible if r["split"] == "holdout"]
    scoring = {"status": "not_scored", "reason": None}
    if len(holdout) < 20:
        scoring["reason"] = "fewer than 20 eligible holdout rows"
    else:
        def features(selected: list[dict[str, object]], directional: bool) -> np.ndarray:
            d = np.log10(np.array([r["distance_pc"] for r in selected], dtype=np.float64))
            if not directional:
                return np.column_stack((np.ones(len(selected)), d))
            l = np.radians(np.array([r["galactic_l_deg"] for r in selected], dtype=np.float64))
            b = np.radians(np.array([r["galactic_b_deg"] for r in selected], dtype=np.float64))
            x = np.cos(b) * np.cos(l)
            y = np.cos(b) * np.sin(l)
            z = np.sin(b)
            return np.column_stack((np.ones(len(selected)), d, x, y, z))

        y_train = np.array([r["log10_N_HI_cm-2"] for r in train], dtype=np.float64)
        y_test = np.array([r["log10_N_HI_cm-2"] for r in holdout], dtype=np.float64)
        xa, xb = features(train, False), features(train, True)
        xat, xbt = features(holdout, False), features(holdout, True)
        beta_a, _, rank_a, singular_a = np.linalg.lstsq(xa, y_train, rcond=None)
        beta_b, _, rank_b, singular_b = np.linalg.lstsq(xb, y_train, rcond=None)
        pred_a, pred_b = xat @ beta_a, xbt @ beta_b
        residual_a, residual_b = pred_a - y_test, pred_b - y_test

        def metrics(residual: np.ndarray) -> dict[str, float]:
            return {
                "rmse_dex": float(np.sqrt(np.mean(residual * residual))),
                "mae_dex": float(np.mean(np.abs(residual))),
                "mean_signed_error_dex": float(np.mean(residual)),
            }

        squared_a, squared_b = residual_a**2, residual_b**2
        point_diff = float(metrics(residual_b)["rmse_dex"] - metrics(residual_a)["rmse_dex"])
        rng = np.random.Generator(np.random.PCG64(20261211))
        draws = rng.integers(0, len(holdout), size=(10_000, len(holdout)), dtype=np.int64)
        boot_rmse_a = np.sqrt(np.mean(squared_a[draws], axis=1))
        boot_rmse_b = np.sqrt(np.mean(squared_b[draws], axis=1))
        boot_diff = boot_rmse_b - boot_rmse_a
        ci = np.percentile(boot_diff, [2.5, 97.5])
        if np.all(ci < 0):
            decision = "direction+distance lower-error on this split"
        elif np.all(ci > 0):
            decision = "direction+distance higher-error on this split"
        else:
            decision = "no resolved difference on this split"
        scoring = {
            "status": "scored",
            "decision": decision,
            "split_rule": "sha256(P-0021|20261211|target_id), first 64 bits unsigned big-endian < 2^62 => holdout",
            "eligible_n": len(eligible),
            "train_n": len(train),
            "holdout_n": len(holdout),
            "train_design_rank_distance_only": int(rank_a),
            "train_design_rank_direction_distance": int(rank_b),
            "train_singular_values_distance_only": singular_a.tolist(),
            "train_singular_values_direction_distance": singular_b.tolist(),
            "distance_only_coefficients_intercept_logdistance": beta_a.tolist(),
            "direction_distance_coefficients_intercept_logdistance_xyz": beta_b.tolist(),
            "distance_only": metrics(residual_a),
            "direction_plus_distance": metrics(residual_b),
            "rmse_difference_direction_minus_distance_dex": point_diff,
            "bootstrap": {
                "rng": "NumPy Generator(PCG64(20261211))",
                "replicates": 10000,
                "interval_percentile": [2.5, 97.5],
                "rmse_difference_ci95_dex": [float(ci[0]), float(ci[1])],
            },
            "heldout_paired_squared_error_difference_direction_minus_distance_dex2":
                (squared_b - squared_a).tolist(),
        }

    uncertainty = np.array([r["reported_N_HI_uncertainty_dex"] for r in rows if r["reported_N_HI_uncertainty_dex"] is not None])
    adjusted_uncertainty = np.array([r["adjusted_N_HI_uncertainty_dex"] for r in rows if r["adjusted_N_HI_uncertainty_dex"] is not None])
    summary = {
        "protocol": "P-0021",
        "status": "completed empirical table audit; not independent validation of interpolated map",
        "source": {
            "paper_doi": "10.3847/1538-3881/ae0d88",
            "repository_commit": "ec5cf959ceb1bc7a30d9eb93228a107501b11845",
            "repository_commit_signature": "unsigned per GitHub API; commit/path/blob IDs verified over HTTPS",
            "table_path": "TargetTable.ecsv",
            "expected_and_observed_git_blob_sha1": actual_blob,
            "observed_sha256": actual_sha256,
            "byte_length": len(raw),
            "source_rows": len(rows),
            "columns": table.colnames,
            "directions": "Galactic longitude l and latitude b, degrees",
            "distance": "distance (pc), treated as published endpoint distance from Sun",
            "response": "N(HI), log10 column density in cm^-2 (dex scale)",
            "derived_average_density_column": "nhi (cm^-3), retained in row audit and excluded from endpoint and column-prediction outcomes",
            "limit_metadata": "No limit/censoring qualifier or mask column in the ECSV; raw numeric fields retained. This does not establish that every underlying literature fit was uncensored.",
        },
        "environment": {
            "python": platform.python_version(),
            "numpy": np.__version__,
            "astropy": __import__("astropy").__version__,
            "workers": 1,
        },
        "row_accounting": {
            "all_source_rows": len(rows),
            "unique_target_ids": len(set(names)),
            "finite_positive_distance_rows": len(valid_distances),
            "valid_distance_and_direction_rows": len(valid_directions),
            "eligible_numeric_reported_rows_used_as_points": len(eligible),
            "explicit_limit_rows_flagged_in_source": 0,
            "nonfinite_or_masked_log_column_rows": sum(r["log10_N_HI_cm-2"] is None for r in rows),
            "reported_column_uncertainty_rows": int(len(uncertainty)),
            "reported_column_uncertainty_zero_count": int(np.count_nonzero(uncertainty == 0)),
            "reported_column_uncertainty_min_dex": float(np.min(uncertainty)) if len(uncertainty) else None,
            "reported_column_uncertainty_max_dex": float(np.max(uncertainty)) if len(uncertainty) else None,
            "adjusted_column_uncertainty_zero_count": int(np.count_nonzero(adjusted_uncertainty == 0)),
            "adjusted_column_uncertainty_min_dex": float(np.min(adjusted_uncertainty)) if len(adjusted_uncertainty) else None,
            "adjusted_column_uncertainty_max_dex": float(np.max(adjusted_uncertainty)) if len(adjusted_uncertainty) else None,
        },
        "endpoint_definition": "Published star endpoint at d<=R from Sun; more distant path crossings excluded. Coverage is sampled angular endpoint coverage, not gas density.",
        "endpoint_coverage": coverage,
        "prediction_target_and_unit": "published log10 N(HI)/cm^-2, dex",
        "point_value_handling": "All finite numeric table entries are used as reported point values because the pinned paper/table calls them N(HI) measurements and has no censoring flag; the source does not prove that no underlying literature fit was censored. No values are converted from an identified limit.",
        "predictive_comparison": scoring,
        "limitations": [
            "Table values compile measurements from many sources and instruments; reported statistical uncertainties may omit systematics and medium-resolution fit uncertainties may be underestimated, as discussed in the paper.",
            "The endpoint audit measures only the locations of tabulated stellar endpoints, not volume filling, gas along the ray, or full-sky map accuracy.",
            "The predictor comparison uses one prespecified 25% holdout and unweighted OLS; metrics are conditional on numeric table points and are exploratory.",
            "The source table contains no row-level censoring metadata. Numeric entries are preserved exactly; no inferred limits are converted or reclassified.",
        ],
    }
    (OUT / "summary.json").write_text(json.dumps(summary, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(json.dumps({
        "row_count": len(rows),
        "endpoint_coverage": coverage,
        "row_accounting": summary["row_accounting"],
        "predictive_comparison": scoring,
        "summary": str(OUT / "summary.json"),
    }, indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
