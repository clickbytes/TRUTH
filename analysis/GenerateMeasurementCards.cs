using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 4)
    throw new ArgumentException("Supply the frozen seed, the P-0030 report, the P-0035 report and an unused card output path.");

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
     new("Close-transit reference break-even", Link("iterations/I-0036.md"), "synthetic analysis")], scenarioTable);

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

record Document(int SchemaVersion, string SeedSha256, string P0030Sha256, string P0035Sha256, Card[] Cards);
record Card(string TargetId, string Protocol, string Question, string Status, string Scope, string[] Explanations,
    Option[] Options, string? PreferredOptionId, string Decision, Reference[] References, ScenarioTable Scenarios);
record Option(string Id, string Label, double Cost, string CostUnit, string Summary, Metric[] Metrics);
record Metric(string Label, double Estimate, double Lower, double Upper, string Unit);
record Reference(string Label, string Url, string Evidence);
record ScenarioTable(string Label, string Unit, ScenarioRow[] Rows);
record ScenarioRow(string Label, Dictionary<string, double> ByOption);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Document))]
partial class CardsJson : JsonSerializerContext;
