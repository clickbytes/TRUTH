#!/usr/bin/env dotnet
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length is < 2 or > 3)
    throw new ArgumentException("Supply P-0002 observed input JSON and P-0013 canonical mass input JSON.");

byte[] obsBytes = File.ReadAllBytes(args[0]);
string obsHash = Convert.ToHexString(SHA256.HashData(obsBytes)).ToLowerInvariant();
if (obsHash != "138e3e8c10721ab3b4ca9e55be9e138774b34d7ac1bade6b9c5ebd60447ef85b")
    throw new InvalidDataException("Observed input does not match the P-0013 locked P-0002 SHA-256.");
using var obsDoc = JsonDocument.Parse(obsBytes);
var obs = obsDoc.RootElement;
if (obs.GetProperty("schema").GetString() != "truth-p0002-observed-v1" || obs.GetProperty("unit").GetString() != "MHz" ||
    obs.GetProperty("transition").GetString() != "neutral CO X 1Sigma+, v=0, J=1<-0")
    throw new InvalidDataException("Unexpected observation schema, unit, or transition.");

byte[] massBytes = File.ReadAllBytes(args[1]);
string massHash = Convert.ToHexString(SHA256.HashData(massBytes)).ToLowerInvariant();
using var massDoc = JsonDocument.Parse(massBytes);
var massInput = massDoc.RootElement;
if (massInput.GetProperty("schema").GetString() != "truth-p0013-mass-inputs-v1")
    throw new InvalidDataException("Unexpected mass input schema.");
var sourceDir = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
var database = massInput.GetProperty("database");
foreach (string prefix in new[] { "response", "columnNotes" })
{
    string fileKey = prefix + "File";
    string bytesKey = prefix + "Bytes";
    string hashKey = prefix + "Sha256";
    string sourcePath = Path.Combine(sourceDir, database.GetProperty(fileKey).GetString()!);
    byte[] sourceBytes = File.ReadAllBytes(sourcePath);
    string sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();
    if (sourceBytes.LongLength != database.GetProperty(bytesKey).GetInt64() || sourceHash != database.GetProperty(hashKey).GetString())
        throw new InvalidDataException($"Archived NIST source response failed byte-count/SHA-256 check: {Path.GetFileName(sourcePath)}.");
}

var masses = massInput.GetProperty("isotopes").EnumerateArray().ToDictionary(
    e => e.GetProperty("symbol").GetString()!,
    e => (Value: decimal.Parse(e.GetProperty("relativeAtomicMassInU").GetString()!, CultureInfo.InvariantCulture),
          Uncertainty: decimal.Parse(e.GetProperty("displayedUncertaintyInU").GetString()!, CultureInfo.InvariantCulture),
          Reported: e.GetProperty("reportedRelativeAtomicMass").GetString()!));
var c12 = masses["12C"];
var c13 = masses["13C"];
var o16 = masses["16O"];
foreach (var entry in masses)
{
    (decimal parsedValue, decimal parsedUncertainty) = ParseParenthetical(entry.Value.Reported);
    if (parsedValue != entry.Value.Value || parsedUncertainty != entry.Value.Uncertainty)
        throw new InvalidDataException($"Canonical decimal fields disagree with reported notation for {entry.Key}.");
}

static (decimal Value, decimal Uncertainty) ParseParenthetical(string text)
{
    int start = text.LastIndexOf('('), dot = text.IndexOf('.');
    if (start < 0 || !text.EndsWith(')')) throw new FormatException($"Invalid parenthetical mass '{text}'.");
    decimal value = decimal.Parse(text[..start], CultureInfo.InvariantCulture);
    int decimals = start - dot - 1;
    string digits = text[(start + 1)..^1];
    decimal uncertainty = digits == "" ? 0 : decimal.Parse(digits, CultureInfo.InvariantCulture) / Pow10(decimals);
    return (value, uncertainty);
}

static decimal Pow10(int n)
{
    decimal result = 1;
    for (int i = 0; i < n; i++) result *= 10;
    return result;
}

static decimal Reduced(decimal a, decimal b) => a * b / (a + b);
static decimal Ratio(decimal c12, decimal c13, decimal o16) => Reduced(c12, o16) / Reduced(c13, o16);

var components = obs.GetProperty("c13o16_components").EnumerateArray().ToArray();
if (components.Length != 2) throw new InvalidDataException("P-0013 requires the two locked 13CO hyperfine components.");
decimal strengthSum = 0, weightedFrequency = 0;
foreach (var component in components)
{
    decimal strength = component.GetProperty("relativeStrength").GetDecimal();
    decimal frequency = component.GetProperty("frequency").GetDecimal();
    if (!(strength > 0) || !(frequency > 0)) throw new InvalidDataException("Invalid component strength or frequency.");
    strengthSum += strength;
    weightedFrequency += strength * frequency;
}
if (strengthSum != 6) throw new InvalidDataException("Locked relative strengths changed.");
decimal centroidMHz = weightedFrequency / strengthSum;
decimal c12FrequencyMHz = obs.GetProperty("c12o16_observed").GetDecimal();
decimal observedRatio = centroidMHz / c12FrequencyMHz;

decimal neutralAtomRatio = Ratio(c12.Value, c13.Value, o16.Value);
decimal integerMassRatio = Ratio(12m, 13m, 16m);
decimal independentNeutralRatio = c12.Value * (c13.Value + o16.Value) / (c13.Value * (c12.Value + o16.Value));
decimal independentIntegerRatio = 87m / 91m;
decimal neutralAlgebraDelta = Math.Abs(neutralAtomRatio - independentNeutralRatio);
decimal integerAlgebraDelta = Math.Abs(integerMassRatio - independentIntegerRatio);
const decimal AlgebraTolerance = 0.000000000001m;
if (neutralAlgebraDelta > AlgebraTolerance || integerAlgebraDelta > AlgebraTolerance)
    throw new Exception("Independent reduced-mass and simplified-algebra evaluations disagree beyond 1e-12.");

decimal integerSignedRatioDifference = integerMassRatio - observedRatio;
decimal neutralSignedRatioDifference = neutralAtomRatio - observedRatio;
decimal integerPpm = 1_000_000m * (integerMassRatio / observedRatio - 1m);
decimal neutralPpm = 1_000_000m * (neutralAtomRatio / observedRatio - 1m);
decimal deltaPpmNeutralMinusInteger = neutralPpm - integerPpm;

decimal lowRatio = Ratio(c12.Value - c12.Uncertainty, c13.Value + c13.Uncertainty, o16.Value + o16.Uncertainty);
decimal highRatio = Ratio(c12.Value + c12.Uncertainty, c13.Value - c13.Uncertainty, o16.Value - o16.Uncertainty);
if (!(lowRatio <= neutralAtomRatio && neutralAtomRatio <= highRatio))
    throw new Exception("Rectangular endpoint ordering failed the mass-ratio monotonicity check.");

var result = new JsonObject
{
    ["schema"] = "truth-p0013-mass-sensitivity-result-v1",
    ["observedInputSha256"] = obsHash,
    ["massCanonicalInputSha256"] = massHash,
    ["nistDatasetVersion"] = database.GetProperty("version").GetString(),
    ["nistResponseSha256"] = database.GetProperty("responseSha256").GetString(),
    ["observedInputFile"] = Path.GetFileName(args[0]),
    ["massInputFile"] = Path.GetFileName(args[1]),
    ["units"] = new JsonObject { ["mass"] = "u (relative atomic mass on 12C/12 scale)", ["frequency"] = "MHz", ["ratio"] = "dimensionless", ["ppm"] = "10^-6 relative to R_obs" },
    ["centroidMHz"] = centroidMHz,
    ["observedRatio"] = observedRatio,
    ["integerMassRatio"] = integerMassRatio,
    ["neutralAtomMassRatio"] = neutralAtomRatio,
    ["integerMassSignedRatioDifference"] = integerSignedRatioDifference,
    ["neutralAtomMassSignedRatioDifference"] = neutralSignedRatioDifference,
    ["integerMassSignedDiscrepancyPpm"] = integerPpm,
    ["neutralAtomMassSignedDiscrepancyPpm"] = neutralPpm,
    ["neutralMinusIntegerDiscrepancyPpm"] = deltaPpmNeutralMinusInteger,
    ["absoluteDiscrepancyMagnitudeChangePpm"] = Math.Abs(neutralPpm) - Math.Abs(integerPpm),
    ["massInputs"] = new JsonArray(masses.Select(kv => (JsonNode?)new JsonObject
    {
        ["isotope"] = kv.Key,
        ["reported"] = kv.Value.Reported,
        ["massU"] = kv.Value.Value,
        ["displayedUncertaintyMagnitudeU"] = kv.Value.Uncertainty
    }).ToArray()),
    ["rectangularPerturbation"] = new JsonObject
    {
        ["minimumRatio"] = lowRatio,
        ["maximumRatio"] = highRatio,
        ["minimumInputs"] = "12C lower, 13C upper, 16O upper",
        ["maximumInputs"] = "12C upper, 13C lower, 16O lower",
        ["uncertaintyMeaning"] = "Deterministic independent endpoint perturbation by displayed parenthetical magnitudes; no statistical coverage assigned."
    },
    ["independentAlgebraCheck"] = new JsonObject
    {
        ["neutralAtomSimplifiedRatio"] = independentNeutralRatio,
        ["integerMassExactRatio"] = independentIntegerRatio,
        ["neutralAtomAbsoluteDifference"] = neutralAlgebraDelta,
        ["integerMassAbsoluteDifference"] = integerAlgebraDelta,
        ["tolerance"] = AlgebraTolerance,
        ["formulas"] = "R=[a b/(a+b)]/[c b/(c+b)]=a(c+b)/[c(a+b)]; for integer masses R=87/91."
    },
    ["interpretationLimits"] = "One fixed CO transition and fixed measured inputs. The NIST parenthetical mass-uncertainty coverage factor is not specified in the retrieved NIST data/notes; this is a rectangular sensitivity only. The 12CO quoted uncertainty type remains unknown and measurement covariance is unavailable. No significance claim or fitted mass correction. Vibrational averaging, centrifugal distortion, electron-mass convention, isotope-dependent effective bond properties, and Born-Oppenheimer corrections are outside the fixed-bond rigid-rotor model."
};
string resultText = result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n");
if (args.Length == 3) File.WriteAllText(args[2], resultText + "\n");
Console.WriteLine(resultText);
