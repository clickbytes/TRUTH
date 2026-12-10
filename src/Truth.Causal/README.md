# Truth.Causal

This .NET 10 BCL-only command implements P-0003 as a deterministic software
control. It does not generate independent random bits, access any pilot holdout,
or make a hardware timing measurement.

## Run

From the repository root, use a fresh, dedicated output directory:

```powershell
dotnet run --project src/Truth.Causal -c Release -- help
dotnet run --project src/Truth.Causal -c Release -- run --out <new-output-directory>
dotnet run --project src/Truth.Causal -c Release -- audit --input <new-output-directory>/causal-results.json
dotnet run --project tests/Truth.CausalChecks -c Release
```

The command writes `run.json` (protocol and CLI hashes, portable command template and
runtime) and atomically saves `causal-results.json`. It refuses to overwrite a
prior run directory. Each row retains raw and corrected timestamps and the
receiver's tick-by-tick current sample, channel output, and online decision.
`sourceBit` is recorded for post-run scoring; it is never passed to the streaming
receiver or decoder. Abstentions are explicit null decisions. Sham first-sample
and peak fields are null when no nonzero signal exists.

The JSON contains 36 trials: all 18 delay/channel/clock conditions for both
source signs, conditional decision/abstention counts, 18 opposite-bit prearrival
checks, 36 same-bit alternate-suffix checks, and an external audit. The audit
includes a deliberate decision-time mutation at `arrival-1` and reports that its
independent timing check rejected the fault. Run `audit --input` in a separate
process to verify the result file against its adjacent run lock, the frozen
protocol hash, all trial IDs and rows, recomputed pair checks, and conditional
counts. The regression command uses the Release CLI built above. To test a previously built Debug CLI instead, use `dotnet run --project tests/Truth.CausalChecks -c Release -- --bin-debug`. The filter uses only the current
and previous sample. All timing values are discrete ticks; the +3 clock offset
is retained raw and removed for corrected comparisons.

The reported earlier peak is pulse reshaping in this fixed synthetic waveform.
It does not move the first nonzero sample, create fresh information, or measure
signal speed.

## Historical records and audit compatibility

Runs 001 and 002 remain unchanged. Their reports contain continuation summary
flags, but do not save the alternate receiver histories. Run 003 adds those
histories, enabling the current audit to check the actual alternate prefix and
independently replay both continuations. Consequently, the current full audit
rejects 001 and 002 with “Missing or inconsistent continuation evidence”; it
cannot establish the strengthened continuation check for those reports. This
is a known evidence limitation, not a finding that either historical result is
incorrect. Although the JSON schema identifier is unchanged, the enriched
continuation records are a mandatory input to the current audit; use 003 for
the full regression. The earlier saved audit results and iteration record
remain historical, and no data are rewritten to manufacture missing evidence.
