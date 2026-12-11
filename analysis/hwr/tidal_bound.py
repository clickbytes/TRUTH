"""P-0050 deterministic bound for a spherical logarithmic Galactic potential."""
import json
import math

PC_KM = 149597870.7 * 648000 / math.pi
SECONDS = 10 * 365.25 * 86400
MIN_RADIUS_KM = (8000 - 4) * PC_KM
TIDAL_NORM = (220 / MIN_RADIUS_KM) ** 2
ACCELERATION = TIDAL_NORM * 4 * PC_KM
DISPLACEMENT = 0.5 * ACCELERATION * SECONDS ** 2
ANGLE_MAS = math.degrees(math.asin(DISPLACEMENT / PC_KM)) * 3600000

if __name__ == "__main__":
    print(json.dumps({
        "protocol": "P-0050",
        "evidence": "analytic model bound on simultaneous relative direction",
        "tidalJacobianBoundPerSecondSquared": TIDAL_NORM,
        "relativeAccelerationBoundKmPerSecondSquared": ACCELERATION,
        "relativeDisplacementBoundKm": DISPLACEMENT,
        "angularBoundMas": ANGLE_MAS,
        "belowOneMas": ANGLE_MAS < 1,
        "empiricalImprovement": None
    }, indent=2))
