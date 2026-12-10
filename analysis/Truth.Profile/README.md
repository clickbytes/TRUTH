# Instrumented Truth.Core profile source

This temporary profile runner uses an isolated source copy of the frozen `Truth.Core/Spectrograph.cs`. The only instrumentation is Stopwatch timestamps around `GenerateTruth`, `Observe`, `Fit`, and `Score` plus thread-safe tick counters; no main-project file or public API is changed.

Run from the repository root with .NET 10:

```powershell
dotnet run --project analysis/Truth.Profile/Profile.csproj -c Release
```

The runner constructs 414 deterministic configurations from a permutation of the declared 972-cell discrete parameter grid, assigns one arm per configuration in a balanced 138/arm cycle, warms up 10 calls, then runs four serial repeats per configuration (1,656 timed `Run` calls). The stopwatch total surrounds only the timed loop; internal per-stage timers are instrumented in the source copy. It prints wall time, per-stage totals, and a checksum.

Measured on 2026-12-10, .NET 10 Release: wall 152.610 ms; generation 0.361 ms, observation 65.917 ms, fit 85.600 ms, scoring 0.432 ms. This is a local microprofile on one workstation; it does not represent instrument runtime or scientific performance.
