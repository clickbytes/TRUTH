using Truth.Core;

namespace Truth.CentroidBaseline;

internal sealed record Manifest(string Protocol, int Photons, double SeparationFwhm, bool Heterogeneous,
    double[] DriftFwhm, string[] Arms, int TrainingDraws, int EvaluationDraws, int BootstrapDraws, int BootstrapSeed);
internal sealed record RuntimeInfo(string Command, string Framework, string OperatingSystem, string Architecture,
    string RuntimeVersion, string BuildConfiguration);
internal sealed record RunLock(string Schema, string ProtocolHash, string ModelHash, string CliHash,
    string ManifestHash, string TrainingDataHash, string FrozenCoefficientsHash, string? EvaluationReportHash,
    DateTimeOffset RunCreatedUtc, DateTimeOffset? EvaluationStartedUtc, Manifest Manifest, RuntimeInfo Runtime);
internal sealed record Observation(string Schema, string Split, int DrawIndex, ulong Seed, string Arm,
    double DriftFwhm, double? TrueShiftFwhm, double? MeasuredCentroidFwhm, string? CentroidStatus,
    string? Failure, TrialResult CoreResult);
internal sealed record Coefficient(string Arm, double DriftFwhm, int AttemptedPairs, int ValidTrainingPairs,
    double? Intercept, double? Slope, string Status, string? Reason);
internal sealed record FrozenCoefficients(string Schema, string ProtocolHash, string ModelHash, string ManifestHash,
    string TrainingDataHash, DateTimeOffset FrozenAtUtc, Coefficient[] Coefficients);
internal sealed record Prediction(string Name, double? EstimateFwhm, double? ResidualFwhm, string? Status);
internal sealed record EvaluationRow(string Schema, int DrawIndex, ulong Seed, string Arm, double DriftFwhm,
    double? TrueShiftFwhm, double? MeasuredCentroidFwhm, string? CentroidStatus, string? Failure,
    TrialResult CoreResult, Prediction[] Predictions);
internal sealed record MissingStatus(string Reason, int Count);
internal sealed record ConditionMetric(string Arm, double DriftFwhm, string Predictor, int Attempted,
    int Valid, int Missing, double? MeanResidualFwhm, double? RmseFwhm, MissingStatus[] MissingReasons);
internal sealed record PairedContrast(double DriftFwhm, string Predictor, int AttemptedPairs, int ValidPairs,
    double? RmseA, double? RmseB, double? RmseAMinusB, double? BootstrapLow, double? BootstrapHigh,
    int BootstrapDraws, int BootstrapSeed);
internal sealed record EvaluationReport(string Schema, string EvidenceClass, bool PhysicalData,
    string Scope, string ProtocolHash, string ModelHash, string CliHash, string ManifestHash,
    string TrainingDataHash, string FrozenCoefficientsHash, DateTimeOffset CoefficientsFrozenAtUtc,
    DateTimeOffset EvaluationStartedAtUtc, Observation[] TrainingRows, EvaluationRow[] EvaluationRows,
    Coefficient[] FrozenCoefficients, ConditionMetric[] ConditionMetrics, PairedContrast[] PairedContrasts,
    string Uncertainty, string DecisionRule);
internal sealed record AuditCheck(string Name, bool Passed, string Detail);
internal sealed record AuditReport(string Schema, string Status, int TrainingRows, int EvaluationRows,
    AuditCheck[] Checks);
