#!/usr/bin/env python3
"""Deterministic analytic spherical-geometry controls for HWR-GIZA C1."""

import argparse
import json
import math
import platform
from pathlib import Path

TOL_DEG = 1e-8


def unit_vector(lon_deg: float, lat_deg: float) -> tuple[float, float, float]:
    lon = math.radians(lon_deg)
    lat = math.radians(lat_deg)
    return (math.cos(lat) * math.cos(lon), math.cos(lat) * math.sin(lon), math.sin(lat))


def dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def cross(a, b):
    return (
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    )


def norm(v):
    return math.sqrt(dot(v, v))


def separation_deg(a, b):
    return math.degrees(math.atan2(norm(cross(a, b)), dot(a, b)))


def interior_angle_deg(vertex, first, second):
    # Project each endpoint direction onto the tangent plane at vertex.
    t1 = tuple(first[i] - dot(first, vertex) * vertex[i] for i in range(3))
    t2 = tuple(second[i] - dot(second, vertex) * vertex[i] for i in range(3))
    return math.degrees(math.atan2(norm(cross(t1, t2)), dot(t1, t2)))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()

    cases = [
        ("equatorial_quarter_turn", (0, 0), (90, 0), None, {"AB": 90.0}, {}),
        ("antimeridian_short_arc", (179, 0), (-179, 0), None, {"AB": 2.0}, {}),
        ("pole_to_equator", (0, 90), (0, 0), None, {"AB": 90.0}, {}),
        (
            "octant_right_spherical_triangle",
            (0, 0),
            (90, 0),
            (0, 90),
            {"AB": 90.0, "AC": 90.0, "BC": 90.0},
            {"A": 90.0, "B": 90.0, "C": 90.0},
        ),
    ]

    output_cases = []
    passed = True
    for name, a_ll, b_ll, c_ll, expected_sides, expected_angles in cases:
        points = {"A": unit_vector(*a_ll), "B": unit_vector(*b_ll)}
        if c_ll is not None:
            points["C"] = unit_vector(*c_ll)
        side_pairs = {"AB": ("A", "B"), "AC": ("A", "C"), "BC": ("B", "C")}
        sides = {}
        for side, expected in expected_sides.items():
            left, right = side_pairs[side]
            actual = separation_deg(points[left], points[right])
            error = abs(actual - expected)
            sides[side] = {"expected_deg": expected, "actual_deg": actual, "abs_error_deg": error}
            passed = passed and error <= TOL_DEG

        angle_triples = {"A": ("A", "B", "C"), "B": ("B", "A", "C"), "C": ("C", "A", "B")}
        angles = {}
        for vertex, expected in expected_angles.items():
            v, p, q = angle_triples[vertex]
            actual = interior_angle_deg(points[v], points[p], points[q])
            error = abs(actual - expected)
            angles[vertex] = {"expected_deg": expected, "actual_deg": actual, "abs_error_deg": error}
            passed = passed and error <= TOL_DEG

        output_cases.append({"case": name, "sides": sides, "interior_angles": angles})

    result = {
        "protocol": "P-0048",
        "scope": "analytic geometry controls only; no GIZA site outcomes",
        "coordinate_convention": "longitude positive east, latitude positive north, degrees on a unit sphere",
        "method": "atan2(norm(cross(u,v)), dot(u,v)); tangent-plane interior angles",
        "tolerance_deg": TOL_DEG,
        "python": platform.python_version(),
        "cases": output_cases,
        "passed": passed,
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps({"passed": passed, "cases": len(output_cases), "output": str(args.output)}, sort_keys=True))
    raise SystemExit(0 if passed else 1)


if __name__ == "__main__":
    main()
