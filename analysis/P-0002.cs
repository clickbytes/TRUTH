#!/usr/bin/env dotnet
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length != 1) throw new ArgumentException("Usage: dotnet run analysis/P-0002.cs -- sources/P-0002-klapper-2003-table6-v1.json");
var bytes = File.ReadAllBytes(args[0]);
using var doc = JsonDocument.Parse(bytes);
var data = doc.RootElement;
if (data.GetProperty("schema").GetString() != "truth-p0002-input-v1" || data.GetProperty("unit").GetString() != "MHz") throw new InvalidDataException("Unexpected source schema or unit");
double a = data.GetProperty("c12o16").GetDouble(), b = data.GetProperty("c13o16").GetDouble();
double upper = data.GetProperty("each_standard_uncertainty_less_than_mhz").GetDouble();
if (!(a > 0 && b > 0 && upper > 0)) throw new InvalidDataException("Inputs must be positive");
double mu12 = 12.0 * 16.0 / (12.0 + 16.0), mu13 = 13.0 * 16.0 / (13.0 + 16.0);
double predicted = mu12 / mu13, ratio = b / a;
double bound = upper / a + b * upper / (a * a);
if (Math.Abs(predicted - 87.0 / 91.0) > 1e-12 || Math.Abs(ratio - 0.9560180868071454655) > 1e-12) throw new Exception("Independent arithmetic acceptance check failed");
var output = new JsonObject {
    ["schema"] = "truth-p0002-result-v1", ["inputSha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
    ["model"] = "fixed bond rigid rotor, nominal isotope masses", ["sourceClass"] = "fit-derived prediction; not direct observation",
    ["modelRatio"] = predicted, ["sourceRatio"] = ratio, ["signedModelMinusSource"] = predicted - ratio,
    ["fractionalModelErrorPpm"] = 1e6 * (predicted / ratio - 1),
    ["standardUncertaintyLowerBoundInclusive"] = 0, ["standardUncertaintyUpperBoundExclusive"] = bound,
    ["uncertaintyNote"] = "First-order bound for arbitrary correlation, using only each quoted strict 1-sigma upper bound; covariance and exact uncertainties unavailable."
};
Console.WriteLine(output.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
