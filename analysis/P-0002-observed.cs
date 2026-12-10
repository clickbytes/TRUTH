#!/usr/bin/env dotnet
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
if (args.Length != 1) throw new ArgumentException("Supply P-0002 observed input JSON");
var bytes = File.ReadAllBytes(args[0]);
using var data = JsonDocument.Parse(bytes);
var d = data.RootElement;
if (d.GetProperty("schema").GetString() != "truth-p0002-observed-v1" || d.GetProperty("unit").GetString() != "MHz") throw new InvalidDataException("Invalid input schema or unit");
var cs = d.GetProperty("c13o16_components");
double a = d.GetProperty("c12o16_observed").GetDouble(), ua = d.GetProperty("c12o16_quoted_uncertainty_type_unknown").GetDouble();
double f0 = cs[0].GetProperty("frequency").GetDouble(), f1 = cs[1].GetProperty("frequency").GetDouble();
double u0 = cs[0].GetProperty("standardUncertainty").GetDouble(), u1 = cs[1].GetProperty("standardUncertainty").GetDouble();
double w0 = cs[0].GetProperty("relativeStrength").GetDouble(), w1 = cs[1].GetProperty("relativeStrength").GetDouble();
if (!(a > 0 && ua > 0 && f0 > 0 && f1 > 0 && u0 > 0 && u1 > 0 && w0 == 2 && w1 == 4)) throw new InvalidDataException("Unexpected source data");
w0 /= 6; w1 /= 6;
double centroid = w0 * f0 + w1 * f1, r = centroid / a, model = (12.0 * 16 / 28) / (13.0 * 16 / 29);
// Linear uncertainty propagation. For arbitrary valid covariance, extrema of the
// norm of three signed error vectors are the triangle-inequality bounds.
double x = w0 * u0 / a, y = w1 * u1 / a, z = centroid * ua / (a * a);
double lower = Math.Max(0, 2 * Math.Max(x, Math.Max(y, z)) - (x + y + z)), upper = x + y + z;
if (Math.Abs(model - 87.0 / 91) > 1e-12 || Math.Abs(centroid - 110201.354193333333) > 1e-9) throw new Exception("Independent arithmetic check failed");
var result = new JsonObject {
 ["schema"] = "truth-p0002-observed-result-v1", ["inputSha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
 ["centroidMHz"] = centroid, ["sourceRatio"] = r, ["rigidRotorRatio"] = model, ["signedModelMinusSource"] = model-r,
 ["fractionalModelErrorPpm"] = 1e6 * (model/r-1), ["conditionalRatioStandardUncertaintyMin"] = lower,
 ["conditionalRatioStandardUncertaintyMax"] = upper,
 ["uncertaintyNote"] = "First-order range for arbitrary valid correlations, conditional on treating NIST 0.002 MHz as one standard uncertainty; NIST uncertainty type not established."
};
Console.WriteLine(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
