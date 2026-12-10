using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

var temp = Directory.CreateTempSubdirectory("truth-archive-");
try
{
    const string archive = "results/P-0001-development";
    var trialPath = Path.Combine(temp.FullName, "trials.jsonl");
    using (var compressed = File.OpenRead(Path.Combine(archive, "trials.jsonl.gz")))
    using (var decompressor = new GZipStream(compressed, CompressionMode.Decompress))
    using (var output = File.Create(trialPath))
        decompressor.CopyTo(output);
    File.Copy(Path.Combine(archive, "run.json"), Path.Combine(temp.FullName, "run.json"));
    var stored = ReadJson(Path.Combine(archive, "summary.json"));
    CheckHash(trialPath, stored, "inputSha256");
    var generated = Path.Combine(temp.FullName, "report");
    const string reporter = "analysis/Truth.PilotReport/bin/Release/net10.0/Truth.PilotReport.dll";
    await Dotnet(reporter, trialPath, generated);
    foreach (string file in new[] { "by-condition.csv", "paired.csv", "status-counts.csv" })
    {
        if (!File.ReadAllBytes(Path.Combine(archive, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(generated, file))))
            throw new InvalidDataException("Archived analysis differs from the regenerated " + file);
    }
    if (!JsonNode.DeepEquals(stored, ReadJson(Path.Combine(generated, "summary.json"))))
        throw new InvalidDataException("Archived summary differs from its regeneration");
    Console.WriteLine($"PASS regenerated {stored["records"]} H records across {stored["conditions"]} conditions");

    foreach (var (manifestName, source, script, result) in new[]
    {
        ("P-0002-manifest.json", "sources/P-0002-klapper-2003-table6-v1.json", "analysis/P-0002.cs", "results/P-0002-result.json"),
        ("P-0002-observed-manifest.json", "sources/P-0002-observed-v1.json", "analysis/P-0002-observed.cs", "results/P-0002-observed-result.json")
    })
    {
        var metadata = ReadJson(Path.Combine("results", manifestName));
        CheckHash(source, metadata, "inputSha256");
        CheckHash(script, metadata, "scriptSha256");
        CheckHash(result, metadata, "resultSha256");
        if (metadata["nistCanonicalExtractSha256"] is not null)
            CheckHash("sources/P-0002-nist-canonical-v1.tsv", metadata, "nistCanonicalExtractSha256");
        var stdout = await Dotnet("run", "--file", script, "--", source);
        if (!JsonNode.DeepEquals(JsonNode.Parse(stdout), ReadJson(result)))
            throw new InvalidDataException("CO result differs from the archived calculation for " + source);
        Console.WriteLine("PASS reproduced " + result);
    }
}
finally
{
    temp.Delete(recursive: true);
}

static JsonNode ReadJson(string path) => JsonNode.Parse(File.ReadAllText(path)) ?? throw new InvalidDataException(path);

static void CheckHash(string path, JsonNode metadata, string key)
{
    using var stream = File.OpenRead(path);
    var digest = Convert.ToHexStringLower(SHA256.HashData(stream));
    if (digest != (string?)metadata[key]) throw new InvalidDataException($"Checksum mismatch for {path}");
}

static async Task<string> Dotnet(params string[] args)
{
    var info = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start dotnet");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new InvalidOperationException($"dotnet exited {process.ExitCode}. {await stderr}\n{await stdout}");
    return await stdout;
}
