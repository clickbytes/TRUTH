"""Reproduce the two P-0030 ablations, then retain both windows in one visit."""

import argparse
import hashlib
import json
from pathlib import Path

import numpy as np


BANDS = ((3.15, 3.55), (2.20, 2.50))
CHOICES = {
    "repeat_3.15_3.55": (0,),
    "add_2.20_2.50": (1,),
    "joint_windows": (0, 1),
}


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def data(folder, audit_path):
    audit = json.loads(audit_path.read_bytes())
    if audit["protocol"] != "P-0020" or [v["number"] for v in audit["visits"]] != [1, 2, 3, 4]:
        raise ValueError("Expected the archived audit for visits 1–4.")
    records = []
    for visit in audit["visits"]:
        path = folder / f"visit{visit['number']}.txt"
        if sha256(path) != visit["sha256"]:
            raise ValueError(f"{path.name} checksum differs from P-0020.")
        rows = np.loadtxt(path, usecols=(0, 4))
        if len(rows) != 67 or not np.isfinite(rows).all() or not (rows[:, 1] > 0).all():
            raise ValueError(f"Invalid visit table {path.name}.")
        records.append([rows[(rows[:, 0] >= lo) & (rows[:, 0] <= hi)] for lo, hi in BANDS])
    return records


def information(visit, chosen_bands, rho):
    """Whiten both target amplitudes and the independent affine continua per band."""
    groups = [visit[band] for band in chosen_bands]
    sizes = [len(rows) for rows in groups]
    n = sum(sizes)
    amplitudes = np.zeros((n, 2))
    nuisance = np.zeros((n, 2 * len(groups)))
    per_band_factor = np.zeros((n, n))
    weights = []
    offset = 0
    for group, (band, rows) in enumerate(zip(chosen_bands, groups)):
        lam, err = rows.T
        extent = slice(offset, offset + len(lam))
        shared = np.exp(-0.5 * ((lam - 3.30) / 0.12) ** 2)
        amplitude_gap = np.exp(-0.5 * ((lam - 2.35) / 0.08) ** 2) if band == 1 else np.zeros(len(lam))
        amplitudes[extent, 0] = shared + 0.35 * amplitude_gap
        amplitudes[extent, 1] = shared + 0.90 * amplitude_gap
        nuisance[extent, 2 * group] = 1
        nuisance[extent, 2 * group + 1] = lam - lam.mean()
        lags = np.abs(np.subtract.outer(np.arange(len(lam)), np.arange(len(lam))))
        per_band_factor[extent, extent] = err[:, None] * np.linalg.cholesky(rho ** lags)
        weights.append(np.ones(len(lam)) / np.sqrt(len(lam)))
        offset += len(lam)
    latent_covariance = np.eye(n)
    if len(groups) == 2:
        cross = 0.30 * np.outer(*weights)
        cut = sizes[0]
        latent_covariance[:cut, cut:] = cross
        latent_covariance[cut:, :cut] = cross.T

    factor = per_band_factor @ np.linalg.cholesky(latent_covariance)
    whitened = np.linalg.solve(factor, np.column_stack((amplitudes, nuisance)))
    shared, local = whitened[:, :2], whitened[:, 2:]
    q, _ = np.linalg.qr(local)
    residual = shared - q @ (q.T @ shared)
    return residual.T @ residual


def compare(visits, source):
    if source["protocol"] != "P-0030" or source["cross_band_rho"] != 0.30 or source["matched_visit_equivalents"] != 1:
        raise ValueError("Unexpected P-0030 result or cost.")
    if source["within_band_rho"] != [0, 0.4, 0.8] or source["atmosphere_stellar_prior_correlations"] != [-0.5, 0, 0.5]:
        raise ValueError("Unexpected P-0030 nuisance scenarios.")
    comparison = []
    followup = []
    for band in range(2):
        waves = visits[0][band][:, 0]
        if any(not np.array_equal(item[band][:, 0], waves) for item in visits):
            raise ValueError("The RMS model requires a common visit grid.")
        errors = np.sqrt(np.mean([item[band][:, 1] ** 2 for item in visits], axis=0))
        followup.append(np.column_stack((waves, errors)))

    reference = {
        (row["within_band_rho"], row["atmospheric_stellar_prior_correlation"], row["followup_choice"]):
        row["equal_visit_pooled"]["atmospheric_sd_ppm"]
        for row in source["scenarios"]
    }
    if len(reference) != len(source["scenarios"]) or len(reference) != 18:
        raise ValueError("Expected 18 distinct P-0030 reference outcomes.")
    for rho in source["within_band_rho"]:
        baseline = sum(information(visit, (0, 1), rho) for visit in visits)
        additions = {name: information(followup, bands, rho) for name, bands in CHOICES.items()}
        for prior_rho in source["atmosphere_stellar_prior_correlations"]:
            prior = np.array([[1, -prior_rho], [-prior_rho, 1]]) / (100**2 * (1 - prior_rho**2))
            sd = {name: float(np.sqrt(np.linalg.inv(prior + baseline + added)[0, 0]))
                  for name, added in additions.items()}
            for arm in ("repeat_3.15_3.55", "add_2.20_2.50"):
                if abs(sd[arm] - reference[rho, prior_rho, arm]) > 1e-8:
                    raise ValueError(f"Reference posterior SD mismatch for {rho}, {prior_rho}, {arm}.")
            delta = min(sd["repeat_3.15_3.55"], sd["add_2.20_2.50"]) - sd["joint_windows"]
            if delta < -1e-8:
                raise ValueError("Joint result lost information versus a marginal ablation.")
            comparison.append({"rho": rho, "priorCorrelation": prior_rho, "posteriorSdPpm": sd,
                               "improvementOverBestAblationPpm": delta})
    return comparison


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("visit_directory", type=Path)
    parser.add_argument("audit", type=Path)
    parser.add_argument("p0030", type=Path)
    parser.add_argument("expected_p0030_sha256")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    if sha256(args.p0030) != args.expected_p0030_sha256:
        raise ValueError("P-0030 report differs from the frozen source.")
    source = json.loads(args.p0030.read_bytes())
    scenarios = compare(data(args.visit_directory, args.audit), source)
    differences = [scenario["improvementOverBestAblationPpm"] for scenario in scenarios]
    result = {
        "protocol": "P-0035", "numpyVersion": np.__version__, "p0030Sha256": args.expected_p0030_sha256,
        "p0020AuditSha256": sha256(args.audit), "matchedVisitEquivalents": 1,
        "singleBandReferenceDecision": source["recommendation_status"], "scenarios": scenarios,
        "minimumImprovementPpm": min(differences), "maximumImprovementPpm": max(differences),
        "exceedsOnePpmInEveryCase": min(differences) > 1,
    }
    with args.output.open("x", encoding="utf-8", newline="\n") as file:
        json.dump(result, file, indent=2, allow_nan=False)
        file.write("\n")


if __name__ == "__main__":
    main()
