using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length is < 4 or > 6)
    throw new ArgumentException("Supply the frozen seed, P-0030, P-0035 and an unused output path, optionally followed by P-0039 and P-0040.");

byte[] seedBytes = File.ReadAllBytes(args[0]);
string seedHash = Sha256(seedBytes);
if (seedHash != "42da5d3129ad4771519b40d71c302811963dabd24112872126434bb22823d6cf")
    throw new InvalidDataException("This comparison is registered against the P-0022 seed.");
const string target = "nasa-exoplanet-archive:TRAPPIST-1 e";
using var seed = JsonDocument.Parse(seedBytes);
if (seed.RootElement.EnumerateArray().Count(row => row.GetProperty("id").GetString() == target) != 1)
    throw new InvalidDataException("The locked target does not occur exactly once.");

byte[] modelBytes = File.ReadAllBytes(args[1]);
byte[] jointBytes = File.ReadAllBytes(args[2]);
using var modelDocument = JsonDocument.Parse(modelBytes);
using var jointDocument = JsonDocument.Parse(jointBytes);
JsonElement model = modelDocument.RootElement, joint = jointDocument.RootElement;
string modelHash = Sha256(modelBytes);
if (model.GetProperty("protocol").GetString() != "P-0030" ||
    joint.GetProperty("protocol").GetString() != "P-0035" ||
    joint.GetProperty("p0030Sha256").GetString() != modelHash)
    throw new InvalidDataException("The comparison result is detached from its P-0030 reference.");
int visits = joint.GetProperty("matchedVisitEquivalents").GetInt32();
if (visits != 1 || model.GetProperty("matched_visit_equivalents").GetInt32() != visits)
    throw new InvalidDataException("The registered visit budgets disagree.");
var scenarios = joint.GetProperty("scenarios").EnumerateArray().ToArray();
if (scenarios.Length != 9)
    throw new InvalidDataException("The card expects all nine registered covariance and prior scenarios.");
var middle = scenarios.Single(row => row.GetProperty("rho").GetDouble() == .4 &&
    row.GetProperty("priorCorrelation").GetDouble() == 0);

var options = new[]
{
    Option("repeat_3.15_3.55", "Retain only 3.15–3.55 µm", "Repeat-band information ablation."),
    Option("add_2.20_2.50", "Retain only 2.20–2.50 µm", "Second-band information ablation."),
    Option("joint_windows", "Retain both PRISM windows", "Both windows come from the same additional PRISM visit."),
};
var scenarioTable = new ScenarioTable("Posterior SD of planetary amplitude", "ppm", scenarios.Select(row =>
    new ScenarioRow(FormattableString.Invariant(
        $"Within-band ρ {row.GetProperty("rho").GetDouble():0.0}, amplitude prior r {row.GetProperty("priorCorrelation").GetDouble():0.0}"),
        options.ToDictionary(option => option.Id, option => Math.Round(MetricValue(row, option.Id), 6), StringComparer.Ordinal))).ToArray());
bool controlsPassed = model.GetProperty("all_registered_control_coverages_in_93_97_percent").GetBoolean();
bool meaningfulJointGain = joint.GetProperty("exceedsOnePpmInEveryCase").GetBoolean();
bool preferred = controlsPassed && meaningfulJointGain;
string decision = preferred
    ? "For the registered synthetic model, keep both windows from a PRISM visit. The calibration and planning thresholds passed."
    : "Keep both windows when processing a PRISM visit. There is no robust new observing recommendation: " +
      (!controlsPassed ? "the fixed-input calibration gate failed." : "the joint precision gain did not reach 1 ppm in every case.");
if (!controlsPassed && !meaningfulJointGain)
    decision += " The joint precision gain also did not reach 1 ppm in every case.";
decision += " Before a scheduling decision, measure cross-band covariance and validate a stellar reference from close b/e transits.";

ArchiveReadiness? readiness = args.Length >= 5 ? ReadArchiveReadiness(args[4]) : null;
SyntheticVisitPlanning? planning = args.Length == 6 ? ReadSyntheticPlanning(args[5], readiness!) : null;
if (readiness is not null && preferred)
    throw new InvalidDataException("This readiness record belongs to an unresolved comparison.");

var card = new Card(target, "P-0030 / P-0035", "Which windows in a follow-up visit help separate planetary and stellar signals?",
    preferred ? "conditional" : "unresolved",
    "Forecast uses wavelength grids and reported errors from four archived TRAPPIST-1 e visits. Signal shapes are synthetic. " +
    "The metric shows the registered middle scenario and the range across all nine covariance/prior scenarios. " +
    "These ranges describe sensitivity, not confidence intervals. The matched visit cost is a model assumption.",
    ["A planetary spectral contrast contributes to the overlapping feature.",
      "Stellar contamination contributes to the same feature with a different signature in the second window."],
    options, preferred ? "joint_windows" : null, decision,
    [new("Published transit spectra and reductions", "https://doi.org/10.3847/2041-8213/adf42e", "archival observation"),
     new("Observation audit for the four visits", Link("iterations/I-0020.md"), "archival observation"),
     new("Single-band comparison and calibration controls", Link("iterations/I-0030.md"), "synthetic analysis"),
     new("Joint-window calculation", Link("iterations/I-0035.md"), "synthetic analysis"),
     new("Measured repeatability audit", Link("iterations/I-0033.md"), "archival observation"),
     new("Close-transit reference break-even", Link("iterations/I-0036.md"), "synthetic analysis")], scenarioTable, readiness, planning);

using var output = File.Open(args[3], FileMode.CreateNew);
var format = new CardsJson(new JsonSerializerOptions(CardsJson.Default.Options) { NewLine = "\n" });
JsonSerializer.Serialize(output, new Document(1, seedHash, modelHash, Sha256(jointBytes), [card]), format.Document);
output.WriteByte(10);

Option Option(string id, string label, string summary)
{
    double[] values = scenarios.Select(row => MetricValue(row, id)).ToArray();
    return new(id, label, visits, "modeled visit-equivalent", summary,
        [new("Posterior SD of planetary amplitude", Math.Round(MetricValue(middle, id), 6),
            Math.Round(values.Min(), 6), Math.Round(values.Max(), 6), "ppm")]);
}

static double MetricValue(JsonElement row, string option) => row.GetProperty("posteriorSdPpm").GetProperty(option).GetDouble();
static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static string Link(string path) => "https://github.com/clickbytes/TRUTH/blob/main/" + path;

static ArchiveReadiness ReadArchiveReadiness(string path)
{
    const string expected = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed";
    byte[] bytes = File.ReadAllBytes(path);
    if (Sha256(bytes) != expected)
        throw new InvalidDataException("The archive readiness result does not match the frozen P-0039 digest.");
    using var document = JsonDocument.Parse(bytes);
    JsonElement source = document.RootElement, cost = source.GetProperty("cost"), design = source.GetProperty("design");
    string? status = source.GetProperty("status").GetString();
    JsonElement gates = design.GetProperty("gates");
    if (source.GetProperty("protocol").GetString() != "P-0039" || status != "unresolved_metadata_or_design" ||
        gates.GetProperty("confirmed_charge_screen").GetString() != "APT only" ||
        gates.GetProperty("empirical_superiority").GetString() != "not tested" ||
        gates.GetProperty("science_payloads_opened").GetBoolean() ||
        gates.GetProperty("holdout_lhs_accessed").GetBoolean() ||
        design.GetProperty("eligible_heldout_blocks").ValueKind != JsonValueKind.Null)
        throw new InvalidDataException("Expected an unresolved archival-metadata-only P-0039 record.");

    decimal repeatHours = cost.GetProperty("repeat_pairs").EnumerateArray().Select(row =>
        decimal.Parse(row.GetProperty("apt_hours").GetString()!, CultureInfo.InvariantCulture)).Distinct().Single();
    string[] unresolved = design.GetProperty("why_unresolved").EnumerateArray().Select(value => value.GetString()!).ToArray();
    return new("P-0039", "archival metadata", expected, status,
        repeatHours, cost.GetProperty("frozen_relative_tolerance").GetDouble(),
        cost.GetProperty("cost_only_candidate_count").GetInt32(), design.GetProperty("joint_status_archived_count").GetInt32(),
        design.GetProperty("archived_reference_count").GetInt32(), design.GetProperty("optimistic_disjoint_block_ceiling").GetInt32(),
        design.GetProperty("required_block_floor").GetInt32(), unresolved, Link("iterations/I-0039.md"));
}

static SyntheticVisitPlanning ReadSyntheticPlanning(string path, ArchiveReadiness readiness)
{
    const string expected = "9dc645d295898f9abaae12794a033d15a027186de88ac00f63b817b388a52434";
    byte[] bytes = File.ReadAllBytes(path);
    if (Sha256(bytes) != expected)
        throw new InvalidDataException("The synthetic visit planning result does not match the verified P-0040 digest.");
    using var document = JsonDocument.Parse(bytes);
    JsonElement source = document.RootElement;
    if (source.GetProperty("protocol").GetString() != "P-0040" ||
        source.GetProperty("readinessInputSha256").GetString() != readiness.SourceSha256 ||
        source.GetProperty("referenceVisitBlockCeiling").GetInt32() != readiness.OptimisticDisjointBlockCeiling)
        throw new InvalidDataException("P-0040 is detached from the P-0039 readiness record.");

    var central = source.GetProperty("rows").EnumerateArray().Where(IsCentral).ToArray();
    var largest = central.MaxBy(row => row.GetProperty("blocks").GetInt32());
    JsonElement firstAdequate = source.GetProperty("firstAdequateBlocks").EnumerateArray().Single(IsCentral)
        .GetProperty("firstAdequateGridBlocks");
    return new("P-0040", "synthetic analysis", expected, largest.GetProperty("gain").GetDouble(),
        largest.GetProperty("rho").GetDouble(), largest.GetProperty("referenceSdPpm").GetDouble(),
        largest.GetProperty("blocks").GetInt32(), largest.GetProperty("analyticPower").GetDouble(),
        source.GetProperty("targetPower").GetDouble(),
        firstAdequate.ValueKind == JsonValueKind.Null ? null : firstAdequate.GetInt32(),
        Link("iterations/I-0040.md"));

    static bool IsCentral(JsonElement row) => row.GetProperty("gain").GetDouble() == .10 &&
        row.GetProperty("rho").GetDouble() == .50 && row.GetProperty("referenceSdPpm").GetDouble() == 100 &&
        !row.GetProperty("heterogeneous").GetBoolean();
}

record Document(int SchemaVersion, string SeedSha256, string P0030Sha256, string P0035Sha256, Card[] Cards);
record Card(string TargetId, string Protocol, string Question, string Status, string Scope, string[] Explanations,
    Option[] Options, string? PreferredOptionId, string Decision, Reference[] References, ScenarioTable Scenarios,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ArchiveReadiness? ArchiveReadiness,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyntheticVisitPlanning? SyntheticVisitPlanning);
record Option(string Id, string Label, double Cost, string CostUnit, string Summary, Metric[] Metrics);
record Metric(string Label, double Estimate, double Lower, double Upper, string Unit);
record Reference(string Label, string Url, string Evidence);
record ScenarioTable(string Label, string Unit, ScenarioRow[] Rows);
record ScenarioRow(string Label, Dictionary<string, double> ByOption);
record ArchiveReadiness(string Protocol, string Evidence, string SourceSha256, string Status, decimal RepeatPairAptHours,
    double ChargeMatchTolerance, int CostMatchedJointVisits, int ArchivedJointVisits, int ArchivedRepeatVisits,
    int OptimisticDisjointBlockCeiling, int RequiredBlockFloor, string[] UnresolvedGaps, string SourceUrl);
record SyntheticVisitPlanning(string Protocol, string Evidence, string SourceSha256, double HypotheticalRmsGain,
    double ArmErrorCorrelation, double ValidatorSdPpm, int LargestTestedBlockCount, double ExactModelPowerAtLargestCount,
    double TargetPower, int? FirstAdequateBlockCount, string SourceUrl);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Document))]
partial class CardsJson : JsonSerializerContext;
