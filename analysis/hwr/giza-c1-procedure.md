# C1 fallback geometry procedure

Protocol: [P-0048](../../protocols/P-0048.md), frozen at `fd136de73c56f5c652c0d8c9f3189bf4a91003b5`.

Question: does a standard unit-sphere implementation reproduce simple analytic angular separations and a right spherical triangle to `1e-8 degree`? This control checks code geometry only. It uses no GIZA coordinates, survey records, chronologies, visibility results, catalogue scan, or site outcomes.

## Frozen cases and decision rule (before execution)

Coordinates are longitude/latitude in degrees on a unit sphere, longitude positive east, latitude positive north. Central separation is `atan2(norm(cross(u,v)), dot(u,v))`, converted to degrees. Triangle interior angles are computed from the tangent directions at each vertex; expected values are exact for the declared cases.

| Case | A (lon, lat) | B (lon, lat) | C (lon, lat) | Expected |
|---|---|---|---|---|
| Equatorial quarter turn | (0, 0) | (90, 0) | — | separation AB = 90° |
| Antimeridian short arc | (179, 0) | (-179, 0) | — | separation AB = 2° |
| Pole to equator | (0, 90) | (0, 0) | — | separation AB = 90° |
| Octant right spherical triangle | (0, 0) | (90, 0) | (0, 90) | AB = AC = BC = 90°; angles A = B = C = 90° |

Pass if every reported separation and interior angle differs from its analytic expectation by at most `1e-8 degree`. These are exact constructed controls; no statistical uncertainty interval is applicable. Floating-point residuals will be retained. No tuning is permitted after viewing outputs.

## Environment and command

The script uses Python standard-library `math` only; no external packages, GPU, or parallel workers. Record the actual Python version and command in the result manifest. Run exactly:

```powershell
python analysis/hwr/giza-c1-geometry.py --output results/hwr/giza/c1-geometry.json
```

The replay remains blocked independently of this control until both R02 inputs, their expected digests and rights, `run.py`, pinned environment, and separate crossmatch are supplied.
