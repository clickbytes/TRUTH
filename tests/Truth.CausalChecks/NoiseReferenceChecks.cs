using System.Diagnostics;
using System.Text.Json;

internal static class NoiseReferenceChecks
{
    public static void Run(string cli, string root)
    {
        string path = Path.Combine(Path.GetTempPath(), $"truth-noise-{Guid.NewGuid():N}.json");
        try
        {
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, UseShellExecute = false };
            foreach (string arg in new[] { cli, "noise", "--workers", "2", "--out", path }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start) ?? throw new IOException("Unable to start noise control.");
            if (!child.WaitForExit(60000)) { child.Kill(true); throw new TimeoutException("Noise control timed out."); }
            if (child.ExitCode != 0) throw new InvalidDataException("Noise control failed.");
            using var actual = JsonDocument.Parse(File.ReadAllBytes(path));
            using var archive = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "results/P-0012/noisy-receiver.json")));
            using var reference = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "sources/P-0012-normal-reference.json")));
            var archived = archive.RootElement.GetProperty("conditions").EnumerateArray().ToDictionary(r => Key(r, "thresholdRule") + r.GetProperty("arm").GetString());
            var oracle = reference.RootElement.GetProperty("conditions").EnumerateArray().ToDictionary(r => Key(r, "rule"));
            int seen = 0;
            foreach (var row in actual.RootElement.GetProperty("conditions").EnumerateArray())
            {
                string key = Key(row, "thresholdRule");
                if (!archived.Remove(key + row.GetProperty("arm").GetString(), out var expected))
                    throw new InvalidDataException("Unknown or duplicate condition.");
                var check = oracle[key];
                if (!row.GetProperty("pass").GetBoolean() ||
                    row.GetProperty("decisionSha256").GetString() != expected.GetProperty("decisionSha256").GetString() ||
                    Math.Abs(row.GetProperty("analyticProbability").GetDouble() - check.GetProperty("early_probability").GetDouble()) > 1e-10 ||
                    Math.Abs(row.GetProperty("threshold").GetDouble() - check.GetProperty("threshold").GetDouble()) > 1e-9)
                    throw new InvalidDataException($"Frozen decision digest or probability mismatch for {key}.");
                var expectedEvents = check.GetProperty("first_64_early").EnumerateArray().Select(e =>
                    (e.GetProperty("history").GetInt32(), e.GetProperty("tick").GetInt32(), e.GetProperty("sign").GetInt32()));
                var actualEvents = row.GetProperty("first64Early").EnumerateArray().Select(e => (e[0].GetInt32(), e[1].GetInt32(), e[2].GetInt32()));
                if (!actualEvents.SequenceEqual(expectedEvents)) throw new InvalidDataException($"Independent early events changed for {key}.");
                seen++;
            }
            if (seen != 54 || archived.Count != 0 || oracle.Count != 18) throw new InvalidDataException("Condition coverage mismatch.");
            Console.WriteLine("PASS 54 noisy receiver conditions, independent probability and first-64 checks, complete decision digests.");
        }
        finally { File.Delete(path); }
    }

    private static string Key(JsonElement row, string rule) => FormattableString.Invariant(
        $"{row.GetProperty("delay").GetInt32()}/{row.GetProperty("sigma").GetDouble()}/{row.GetProperty(rule).GetString()}/");
}
