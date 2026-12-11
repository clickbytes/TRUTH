import math
import unittest

import numpy as np

from analysis.hwr.astro.propagation import (
    MAS_TO_RAD,
    SYNTHETIC_CASES,
    angular_separation_rad,
    b0_direction,
    b1_direction,
    case_models,
    solve_emission,
    tcb_to_tdb,
    tdb_to_tcb,
    _b2_state,
)


class AstrometryPropagationChecks(unittest.TestCase):
    def test_stationary_b0_b1_and_b2(self):
        case = SYNTHETIC_CASES[0]
        result = case_models(case)
        self.assertEqual(result["b2_status"], "admitted")
        self.assertLess(result["b0_to_b1_separation_mas"], 1e-12)
        self.assertLess(result["b2_apparent_vs_erfa_pmsafe_mas"], 1.0)
        self.assertLessEqual(result["observer_emission"]["residual_s"], 1.0)

    def test_equatorial_b1_small_angle_and_ra_wrap(self):
        start = b0_direction(0.0, 0.0)
        moved = b1_direction(0.0, 0.0, 1000.0, 0.0, 2457389.0 + 365.25)
        self.assertAlmostEqual(angular_separation_rad(start, moved) / MAS_TO_RAD, 1000.0, places=5)
        wrap = b1_direction(359.999, 0.2, 900.0, 0.0)
        self.assertTrue(np.all(np.isfinite(wrap)))
        self.assertAlmostEqual(float(np.linalg.norm(wrap)), 1.0, places=14)

    def test_high_motion_reference_compatibility_and_emission(self):
        result = case_models(SYNTHETIC_CASES[1])
        self.assertEqual(result["b2_status"], "admitted")
        self.assertLessEqual(result["b2_apparent_vs_erfa_pmsafe_mas"], 1.0)
        self.assertLessEqual(result["observer_emission"]["residual_s"], 1.0)

    def test_near_pole_is_finite(self):
        result = case_models(SYNTHETIC_CASES[3])
        self.assertEqual(result["b2_status"], "admitted")
        self.assertTrue(math.isfinite(result["b2_apparent"]["ra_deg"]))
        self.assertTrue(math.isfinite(result["b2_apparent"]["dec_deg"]))

    def test_missing_rv_and_invalid_parallax_are_explicit(self):
        for case, reason in ((SYNTHETIC_CASES[5], "missing radial velocity"),
                             (SYNTHETIC_CASES[6], "nonpositive parallax")):
            result = case_models(case)
            self.assertEqual(result["b2_status"], "excluded")
            self.assertIn(reason, result["b2_exclusion_reason"])

    def test_light_time_fixed_point_residual(self):
        state = _b2_state(SYNTHETIC_CASES[4])
        solved = solve_emission(state)
        self.assertLessEqual(solved["residual_s"], 1.0)
        self.assertLess(solved["emission_jd_tdb"], 2461041.5)

    def test_all_frozen_cases_retained_and_reference_gate(self):
        rows = [case_models(case) for case in SYNTHETIC_CASES]
        self.assertEqual(len(rows), 7)
        admitted = [row for row in rows if row["b2_status"] == "admitted"]
        excluded = [row for row in rows if row["b2_status"] == "excluded"]
        self.assertEqual(len(admitted), 5)
        self.assertEqual(len(excluded), 2)
        for row in admitted:
            self.assertLessEqual(row["b2_apparent_vs_erfa_pmsafe_mas"], 1.0)
            self.assertIn("b0_vs_erfa_pmsafe_mas", row)
            self.assertIn("b1_vs_erfa_pmsafe_mas", row)
        for row in excluded:
            self.assertIn("b2_exclusion_reason", row)
            self.assertIn("b0", row)
            self.assertIn("b1", row)

    def test_tcb_tdb_conversion_roundtrip(self):
        jd_tcb = 2457389.0
        self.assertLess(abs(tdb_to_tcb(tcb_to_tdb(jd_tcb)) - jd_tcb), 1e-9)


if __name__ == "__main__":
    unittest.main()
