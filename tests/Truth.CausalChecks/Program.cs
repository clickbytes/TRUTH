using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

if (args.Length > 1 || (args.Length == 1 && args[0] != "--bin-debug")) throw new ArgumentException("Optional argument: --bin-debug");
var root = Directory.GetCurrentDirectory();
var source = Path.Combine(root, "results", "P-0003-causal-development-003");
var cli = Path.Combine(root, "src", "Truth.Causal", "bin", args.Length == 1 ? "Debug" : "Release", "net10.0", "Truth.Causal.dll");
if (!File.Exists(cli)) throw new FileNotFoundException("Build Truth.Causal in the selected configuration first", cli);
var reportText = File.ReadAllText(Path.Combine(source, "causal-results.json"));
var report = JsonNode.Parse(reportText)!;
var rows = report["trials"]!.AsArray();
int Int(JsonNode? n) => n!.GetValue<int>();
double Double(JsonNode? n) => n!.GetValue<double>();
string String(JsonNode? n) => n!.GetValue<string>();
void Check(bool ok, string description) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {description}"); if (!ok) throw new Exception(description); }
JsonNode Find(JsonNode x, string channel) => x["trials"]!.AsArray().First(r => String(r!["channel"]) == channel)!;
var grouped = new Dictionary<string, int>();
double[] wave = [0.2, 0.8, 1, 0.95, 0.1, 0];
Check(rows.Count == 36, "36 retained trials");
foreach (var value in rows)
{
    var row = value!; string channel = String(row["channel"]); int delay = Int(row["delayTicks"]), offset = Int(row["clockOffsetTicks"]), bit = Int(row["sourceBit"]);
    var trace = row["receiverHistory"]!.AsArray();
    Check(trace.Count == delay + 6, $"{String(row["trialId"])} complete history");
    double previous = 0; int? decision = null;
    for (int tick = 0; tick < trace.Count; tick++)
    {
        var s = trace[tick]!; int i = tick - delay;
        double input = channel == "sham" || i < 0 || i >= wave.Length ? 0 : (bit == 1 ? 1 : -1) * wave[i];
        double output = channel == "sham" ? 0 : channel == "ordinary" ? input : input - 0.5 * previous;
        if (decision is null && Math.Abs(output) >= 0.5) decision = output > 0 ? 1 : 0;
        if (Int(s["timestampCorrectedTicks"]) != tick || Int(s["timestampRawTicks"]) != tick + offset ||
            Math.Abs(Double(s["currentSample"]) - input) > 1e-12 || Math.Abs(Double(s["channelOutput"]) - output) > 1e-12 ||
            (s["decoderDecision"] is null ? (int?)null : Int(s["decoderDecision"])) != decision)
            throw new Exception($"Independent receiver mismatch {String(row["trialId"])} tick {tick}");
        previous = input;
    }
    int? decisionDelay = row["decisionCorrectedTick"] is null ? null : Int(row["decisionCorrectedTick"]) - delay;
    int? peakDelay = row["peakCorrectedTick"] is null ? null : Int(row["peakCorrectedTick"]) - delay;
    Check(channel switch { "sham" => decision is null && peakDelay is null, "ordinary" => decision == bit && decisionDelay == 1 && peakDelay == 2, "reshaped" => decision == bit && decisionDelay == 1 && peakDelay == 1, _ => false }, $"{String(row["trialId"])} decision and peak");
    var key = $"{channel}:{bit}"; grouped[key] = grouped.GetValueOrDefault(key) + 1;
}
foreach (var channel in new[] { "sham", "ordinary", "reshaped" }) foreach (var bit in new[] { 0, 1 }) Check(grouped.GetValueOrDefault($"{channel}:{bit}") == 6, $"{channel} bit {bit}: six trials");

(int Code, string Error) Invoke(string input, string workingDirectory)
{
    var p = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in new[] { cli, "audit", "--input", input }) p.ArgumentList.Add(arg);
    using var process = Process.Start(p) ?? throw new Exception("Failed to start audit");
    var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) { process.Kill(true); throw new Exception("Audit timed out"); }
    _ = stdout.GetAwaiter().GetResult();
    return (process.ExitCode, stderr.GetAwaiter().GetResult());
}
void Case(string name, Action<JsonNode> mutate, bool pass = false)
{
    string temp = Path.Combine(Path.GetTempPath(), "truth-causal-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
    try
    {
        File.Copy(Path.Combine(source, "run.json"), Path.Combine(temp, "run.json"));
        var data = JsonNode.Parse(reportText)!; mutate(data);
        var file = Path.Combine(temp, "causal-results.json"); File.WriteAllText(file, data.ToJsonString(), new UTF8Encoding(false));
        var result = Invoke(file, root); Check((result.Code == 0) == pass, $"audit {name}: exit {result.Code} {result.Error.Trim()}");
    }
    finally { Directory.Delete(temp, true); }
}
Case("baseline", _ => { }, true);
Case("missing row", x => x["trials"]!.AsArray().RemoveAt(0));
Case("duplicate row", x => x["trials"]![0] = x["trials"]![1]!.DeepClone());
Case("empty evidence", x => x["trials"] = new JsonArray());
Case("arrival raw", x => x["trials"]![0]!["firstEligibleArrivalRawTick"] = 999);
Case("peak raw", x => Find(x, "ordinary")["peakRawTick"] = 999);
Case("first nonzero raw", x => Find(x, "ordinary")["firstNonzeroRawTick"] = 999);
Case("eligible corrected", x => { var r = Find(x, "ordinary"); r["firstEligibleArrivalCorrectedTick"] = 0; r["firstEligibleArrivalRawTick"] = Int(r["clockOffsetTicks"]); });
Case("inconsistent input", x => { var r = Find(x, "ordinary"); var s = r["receiverHistory"]![Int(r["delayTicks"])]!; s["currentSample"] = -Double(s["currentSample"]); });
Case("duplicate tick", x => { var r = Find(x, "sham"); var s = r["receiverHistory"]![2]!; s["timestampCorrectedTicks"] = 1; s["timestampRawTicks"] = 1 + Int(r["clockOffsetTicks"]); });
Case("hidden sham decision", x => { var r = Find(x, "sham"); r["receiverHistory"]![Int(r["delayTicks"])]!["decoderDecision"] = 1; });
Case("below threshold decision", x => { var r = Find(x, "ordinary"); r["receiverHistory"]![Int(r["delayTicks"]) + 1]!["channelOutput"] = 0.01; });
Case("wrong clock offset", x => { var r = x["trials"]![0]!; r["clockOffsetTicks"] = 3; foreach (var s in r["receiverHistory"]!.AsArray()) s!["timestampRawTicks"] = Int(s["timestampCorrectedTicks"]) + 3; });
Case("wrong evidence class", x => x["evidenceClass"] = "physical-measurement");
Case("wrong saved audit", x => x["audit"]!["rowsChecked"] = 0);
Case("missing alternate", x => x["pairChecks"]!["sameBitContinuationChecks"]![0]!["alternateHistory"] = new JsonArray());
Case("altered alternate", x => x["pairChecks"]!["sameBitContinuationChecks"]![0]!["alternateHistory"]![0]!["channelOutput"] = 1);
foreach (var old in new[] { "001", "002" })
{
    var file = Path.Combine(root, "results", "P-0003-causal-development-" + old, "causal-results.json");
    var result = Invoke(file, root);
    Check(result.Code != 0 && result.Error.Contains("continuation evidence", StringComparison.OrdinalIgnoreCase), $"run {old}: current full audit rejects absent alternate history explicitly");
}
var portable = Path.Combine(Path.GetTempPath(), "truth-causal-crlf-" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(Path.Combine(portable, "protocols"));
    var original = File.ReadAllText(Path.Combine(root, "protocols", "P-0003.md")).Replace("\r\n", "\n").Replace("\r", "\n");
    File.WriteAllText(Path.Combine(portable, "protocols", "P-0003.md"), original.Replace("\n", "\r\n"), new UTF8Encoding(false));
    var result = Invoke(Path.Combine(source, "causal-results.json"), portable); Check(result.Code == 0, "audit accepts equivalent CRLF protocol");
}
finally { Directory.Delete(portable, true); }
Console.WriteLine("All P-0003 independent checks passed.");
NoiseReferenceChecks.Run(cli, root);
