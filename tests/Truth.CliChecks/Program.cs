using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Invoke from repository root after building the CLI. This test never uses final holdouts.
var root = Directory.GetCurrentDirectory();
var cli = Path.Combine(root, "src", "Truth.Cli", "bin", "Release", "net10.0", "Truth.Cli.dll");
if (!File.Exists(cli)) throw new Exception("Build src/Truth.Cli in Release first and run this check from the repository root.");
var temp = Path.Combine(Path.GetTempPath(), "truth-cli-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
var failures = new List<string>();
void Check(bool ok, string description) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {description}"); if (!ok) failures.Add(description); }
(int Code, string Out, string Err) Invoke(params string[] args)
{
    var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    psi.ArgumentList.Add(cli);
    foreach (var arg in args) psi.ArgumentList.Add(arg);
    using var p = Process.Start(psi) ?? throw new Exception("Could not start CLI");
    var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
    if (!p.WaitForExit(120000)) { p.Kill(true); throw new Exception("CLI timed out"); }
    return (p.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
}
string Records(string dir) => Path.Combine(temp, dir, "trials.jsonl");
string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
var manifest = Path.Combine(temp, "manifest.json");
File.WriteAllText(manifest, """
{"version":"pilot-v1","seeds":[17],"repetitions":1,"grids":{"photons":[1000,10000,100000],"driftFwhm":[0,0.25,1],"separationFwhm":[0,1,2],"heterogeneous":[false,true],"referenceFraction":[0.05,0.15],"driftCorrelation":[0,0.9]}}
""");
string[] RunArgs(string dir, string workers = "1", string? input = null) => ["run", "--manifest", input ?? manifest, "--out", Path.Combine(temp, dir), "--workers", workers];
try
{
    foreach (var workers in new[] { "1", "4", "16" })
    {
        var result = Invoke(RunArgs(workers, workers));
        Check(result.Code == 0, $"run with {workers} workers: {result.Err}");
    }
    var original = File.ReadAllBytes(Records("1"));
    Check(Hash(Records("1")) == Hash(Records("4")) && Hash(Records("1")) == Hash(Records("16")), "scientific records identical at 1/4/16 workers");
    var lines = File.ReadAllLines(Records("1"));
    Check(lines.Length == 414 && lines.All(line => { try { using var doc = JsonDocument.Parse(line); return doc.RootElement.GetProperty("schema").GetString() == "trial-v1"; } catch { return false; } }), "414 JSON trial records with no diagnostics mixed in");
    var seeds = lines.Select(line => JsonNode.Parse(line)!["seed"]!.GetValue<ulong>()).Distinct().ToArray();
    Check(seeds.Length == 1, "all configurations in the same source repetition share a paired seed");
    var id = JsonNode.Parse(lines[0])!["id"]!.GetValue<string>();
    var replay = Invoke("replay", "--run", Path.Combine(temp, "1"), "--id", id);
    Check(replay.Code == 0 && JsonNode.DeepEquals(JsonNode.Parse(replay.Out), JsonNode.Parse(lines[0])), "replay exactly matches recorded trial");
    // Simulate a process killed mid-append, retaining a valid complete prefix.
    File.WriteAllText(Records("4"), string.Join('\n', lines.Take(145)) + "\n" + lines[145][..20], new UTF8Encoding(false));
    var resumed = Invoke(RunArgs("4", "4"));
    Check(resumed.Code == 0 && File.ReadAllBytes(Records("4")).SequenceEqual(original), "partial final write resumes to identical records");
    var complete = Invoke(RunArgs("4", "16"));
    Check(complete.Code == 0 && File.ReadAllBytes(Records("4")).SequenceEqual(original), "completed run resumes without changing records");
    var altered = JsonNode.Parse(lines[0])!;
    altered["result"]!["detectedSciencePhotons"] = 42;
    var changed = (string[])lines.Clone(); changed[0] = altered.ToJsonString();
    File.WriteAllText(Records("4"), string.Join('\n', changed) + "\n", new UTF8Encoding(false));
    Check(Invoke(RunArgs("4")).Code != 0, "altered complete trial is rejected");
    changed[0] = "{invalid}";
    File.WriteAllText(Records("4"), string.Join('\n', changed) + "\n", new UTF8Encoding(false));
    Check(Invoke(RunArgs("4")).Code != 0, "malformed complete trial is rejected");
    File.WriteAllBytes(Records("4"), original);
    var otherManifest = Path.Combine(temp, "other.json");
    File.WriteAllText(otherManifest, File.ReadAllText(manifest).Replace("[17]", "[18]"));
    Check(Invoke(RunArgs("4", input: otherManifest)).Code != 0, "changed manifest is rejected on resume");
    var lockPath = Path.Combine(temp, "4", "run.json"); var savedLock = File.ReadAllBytes(lockPath);
    File.WriteAllText(lockPath, "{broken");
    Check(Invoke(RunArgs("4")).Code != 0, "corrupt run lock is rejected");
    File.WriteAllBytes(lockPath, savedLock);
    using (var guard = new FileStream(Path.Combine(temp, "4", ".runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        Check(Invoke(RunArgs("4")).Code != 0, "simultaneous output ownership is rejected");
    var bad = Invoke(RunArgs("bad", "0"));
    Check(bad.Code != 0 && !File.Exists(Records("bad")) && bad.Err.Length > 0, "failed run reports error and does not create trial records");
    var invalidReplay = Invoke("replay", "--run", Path.Combine(temp, "1"), "--id", "invalid");
    Check(invalidReplay.Code != 0, "invalid replay ID is rejected");
}
finally { try { Directory.Delete(temp, true); } catch { Console.Error.WriteLine($"Temporary test data retained at {temp}"); } }
Console.WriteLine($"Failures: {failures.Count}");
return failures.Count == 0 ? 0 : 1;
