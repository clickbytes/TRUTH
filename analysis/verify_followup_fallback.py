"""Reproduce the registered P-0031 visit counts independently."""

import json
import sys
from collections import Counter


TRAINING = ((0.70, 0.45, 0.25), (0.35, 0.72, 0.44), (0.45, 0.42, 0.71))
SHIFTED = ((0.30, 0.65, 0.45), (0.62, 0.35, 0.30), (0.55, 0.50, 0.30))
MASK = (1 << 64) - 1


def draws(seed):
    while True:
        seed = (seed + 0x9E3779B97F4A7C15) & MASK
        value = ((seed ^ (seed >> 30)) * 0xBF58476D1CE4E5B9) & MASK
        value = ((value ^ (value >> 27)) * 0x94D049BB133111EB) & MASK
        yield ((value ^ (value >> 31)) >> 11) / (1 << 53)


def count(matrix):
    total = [0, 0, 0]
    recipes = [Counter() for _ in total]
    fallback = 0
    contexts = [0, 1, 2] * 40
    probes = [True, True, True, False, False, False] * 4
    assert Counter(zip(contexts[:24], probes)) == {
        (context, use_context): 4 for context in range(3) for use_context in (False, True)
    }

    for seed in range(1001, 2025):
        rng = draws(seed)
        grid = [[sum(next(rng) < p for _ in range(12)) for p in row] for row in TRAINING]
        base = max(range(3), key=lambda recipe: sum(row[recipe] for row in grid))
        contextual = [max(range(3), key=row.__getitem__) for row in grid]
        evaluation = list(zip(contexts, (next(rng) for _ in contexts)))
        pooled_choices = [base] * len(contexts)
        contextual_choices = [contextual[context] for context in contexts]

        def hits(choices):
            return [u < matrix[context][recipe] for (context, u), recipe in zip(evaluation, choices)]

        guarded_choices = [recipe if test else base for recipe, test in zip(contextual_choices, probes)]
        probe_hits = hits(guarded_choices)
        difference = sum((1 if test else -1) * reward for test, reward in zip(probes, probe_hits))
        continuation = contextual_choices if difference >= 2 else pooled_choices
        fallback += difference < 2
        guarded_choices.extend(continuation[24:])
        for policy, choices in enumerate((pooled_choices, contextual_choices, guarded_choices)):
            total[policy] += sum(hits(choices))
            recipes[policy].update(choices)

    return total, [[counts[recipe] for recipe in range(3)] for counts in recipes], fallback


with open(sys.argv[1], encoding="utf-8") as handle:
    report = json.load(handle)
for label, matrix in (("stationary", TRAINING), ("shifted", SHIFTED)):
    scenario = report[label]
    verify = count(matrix)
    expected = scenario["hitsPooledContextualGuarded"], scenario["recipeCountsByPolicy"], scenario["fallbacks"]
    if verify != expected:
        raise SystemExit(f"{label} visit counts differ: {verify} versus {expected}")
print("PASS: probe schedule, all policy rewards and recipe counts, and fallback totals.")
