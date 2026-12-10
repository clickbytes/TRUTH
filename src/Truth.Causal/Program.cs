using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Truth.Causal;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    static Program() => JsonOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            Help();
            return 0;
        }

        try
        {
            if (args[0] == "noise") return NoisyReceiver.Run(args[1..]);
            if (args[0] == "correlated-noise") return CorrelatedNoise.Run(args[1..]);
            if (args[0] == "audit") return await AuditAsync(Parse(args[1..], "--input"));
            if (args[0] != "run") throw new ArgumentException("Expected command 'run', 'audit', 'noise' or 'correlated-noise'.");
            var options = Parse(args[1..], "--out");
            var outputDirectory = Path.GetFullPath(options["--out"]);
            Directory.CreateDirectory(outputDirectory);
            using var runGuard = new FileStream(Path.Combine(outputDirectory, ".runner.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var outputPath = Path.Combine(outputDirectory, "causal-results.json");
            var runLockPath = Path.Combine(outputDirectory, "run.json");
            if (File.Exists(outputPath) || File.Exists(runLockPath))
                throw new IOException("Output directory already contains a run; choose a fresh per-run directory.");

            var protocolPath = Path.GetFullPath("protocols/P-0003.md");
            var protocolHash = await ProtocolHash(protocolPath);
            var cliHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Assembly.GetExecutingAssembly().Location))).ToLowerInvariant();
            var runtime = new RuntimeInfo("dotnet run --project src/Truth.Causal -- run --out <new-output-directory>", RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(), Environment.Version.ToString());
            var lockData = new RunLock("p0003-run-v1", protocolHash, cliHash, runtime);
            await AtomicWriteAsync(runLockPath, JsonSerializer.SerializeToUtf8Bytes(lockData, JsonOptions));

            var executions = Experiment.RunAll();
            var paired = Experiment.RunPairChecks();
            var reportRows = executions.Select(x => x.Row).ToArray();
            var counts = Experiment.ConditionalCounts(reportRows);
            var audit = ExternalAudit.Run(reportRows, counts, paired);

            var report = new RunReport("p0003-results-v1", "completed-software-control", false,
                "Deterministic software simulation with synthetic signed source choices; no physical fresh bits or hardware timing.",
                protocolHash, cliHash, reportRows, counts, paired, audit);
            await AtomicWriteAsync(outputPath, JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions));
            Console.WriteLine($"completed trials={report.Trials.Length} conditions=18 pairChecks={paired.SameBitContinuationChecks.Length} output={outputPath}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static async Task<int> AuditAsync(Dictionary<string, string> options)
    {
        var inputPath = Path.GetFullPath(options["--input"]);
        var report = JsonSerializer.Deserialize<RunReport>(await File.ReadAllBytesAsync(inputPath), JsonOptions)
            ?? throw new InvalidDataException("Invalid or empty causal results JSON.");
        if (report.Schema != "p0003-results-v1" || report.EvidenceClass != "completed-software-control" || report.PhysicalFreshBits || report.PairChecks is null || report.Audit is null ||
            report.Trials is null || report.ConditionalBitCounts is null)
            throw new InvalidDataException("Unsupported or incomplete results report.");
        var lockPath = Path.Combine(Path.GetDirectoryName(inputPath)!, "run.json");
        if (!File.Exists(lockPath))
            lockPath = Path.Combine(Path.GetDirectoryName(inputPath)!, "run-public.json");
        var lockData = JsonSerializer.Deserialize<RunLock>(await File.ReadAllBytesAsync(lockPath), JsonOptions)
            ?? throw new InvalidDataException("Missing or invalid run lock next to the input JSON.");
        if (lockData.Schema != "p0003-run-v1" || lockData.ProtocolHash != report.ProtocolHash || lockData.CliHash != report.CliHash)
            throw new InvalidDataException("Results provenance does not match the adjacent run lock.");
        var currentProtocolHash = await ProtocolHash(Path.GetFullPath("protocols/P-0003.md"));
        if (currentProtocolHash != report.ProtocolHash) throw new InvalidDataException("Current P-0003 differs from the frozen input used for this run.");
        var audit = ExternalAudit.Run(report.Trials, report.ConditionalBitCounts, report.PairChecks);
        if (audit != report.Audit) throw new InvalidDataException("Saved audit does not match independent recomputation.");
        Console.WriteLine(JsonSerializer.Serialize(audit, JsonOptions));
        return 0;
    }

    private static async Task<string> ProtocolHash(string path)
    {
        var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static Dictionary<string, string> Parse(string[] args, string requiredOption)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != requiredOption || i + 1 >= args.Length || !result.TryAdd(args[i], args[++i]))
                throw new ArgumentException($"Usage: {requiredOption switch { "--out" => "run --out <new-run-directory>", _ => "audit --input <causal-results.json>" }}");
        }
        if (!result.ContainsKey(requiredOption)) throw new ArgumentException($"Required option: {requiredOption}");
        return result;
    }

    private static async Task AtomicWriteAsync(string path, byte[] bytes)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: false);
    }

    private static void Help() => Console.WriteLine("""
Truth.Causal — deterministic P-0003 software control (.NET 10)

  dotnet run --project src/Truth.Causal -- run --out results/P-0003-causal-dev-001
  dotnet run --project src/Truth.Causal -- audit --input results/P-0003-causal-dev-001/causal-results.json
  dotnet run --project src/Truth.Causal -- noise --workers 16 --out runs/noisy-receiver.json
  dotnet run --project src/Truth.Causal -- correlated-noise --workers 16 --out results/P-0015/ar1.json

Requires a new output directory. Writes `run.json` (protocol/CLI hashes and runtime)
and `causal-results.json` (36 trials, receiver traces, pair checks and independent audit).
This command runs only a deterministic software model; it does not generate fresh bits
or make a hardware signal-speed measurement.
""");
}

internal static class Experiment
{
    private static readonly int[] Delays = [8, 16, 32];
    private static readonly int[] ClockOffsets = [0, 3];
    private static readonly double[] Waveform = [0.20, 0.80, 1.00, 0.95, 0.10];
    private static readonly double[] AlternateSuffixWaveform = [0.20, 0.80, 1.00, 0.05, 1.00];
    private const double PreviousTap = -0.5;
    private const double Threshold = 0.50;

    public static Execution[] RunAll()
    {
        var rows = new List<Execution>(36);
        foreach (var delay in Delays)
        foreach (var channel in Enum.GetValues<Channel>())
        foreach (var offset in ClockOffsets)
        foreach (var bit in new[] { 0, 1 })
        {
            var id = $"d{delay}-{channel.ToString().ToLowerInvariant()}-c{offset}-b{bit}";
            rows.Add(Execute(id, delay, channel, offset, bit, Waveform));
        }

        if (rows.Count != 36) throw new InvalidOperationException($"Expected 36 rows; got {rows.Count}.");
        foreach (var execution in rows) CheckFrozenExpectations(execution.Row);
        return rows.ToArray();
    }

    public static PairChecks RunPairChecks()
    {
        var opposite = new List<OppositeBitPrefixCheck>();
        var sameBit = new List<ContinuationCheck>();
        foreach (var delay in Delays)
        foreach (var channel in Enum.GetValues<Channel>())
        foreach (var offset in ClockOffsets)
        {
            var bitZero = Execute("pair-opposite-b0", delay, channel, offset, 0, Waveform).Trace;
            var bitOne = Execute("pair-opposite-b1", delay, channel, offset, 1, Waveform).Trace;
            var before = bitZero.Where(x => x.TimestampCorrectedTicks < delay).ToArray();
            var otherBefore = bitOne.Where(x => x.TimestampCorrectedTicks < delay).ToArray();
            var equal = before.SequenceEqual(otherBefore);
            var noEarlyDecision = before.All(x => x.DecoderDecision is null) && otherBefore.All(x => x.DecoderDecision is null);
            if (!equal || !noEarlyDecision) throw new InvalidDataException("Opposite source bits affected receiver history before arrival.");
            opposite.Add(new OppositeBitPrefixCheck(delay, channel, offset, before.Length, equal, noEarlyDecision));

            foreach (var bit in new[] { 0, 1 })
            {
                var baseTrace = Execute("pair-common", delay, channel, offset, bit, Waveform).Trace;
                var alternateTrace = Execute("pair-alternate", delay, channel, offset, bit, AlternateSuffixWaveform).Trace;
                var through = delay + 2;
                var first = baseTrace.Where(x => x.TimestampCorrectedTicks <= through).ToArray();
                var second = alternateTrace.Where(x => x.TimestampCorrectedTicks <= through).ToArray();
                var prefixEqual = first.SequenceEqual(second);
                var suffixDiffers = !Waveform.Skip(3).SequenceEqual(AlternateSuffixWaveform.Skip(3));
                if (!prefixEqual || !suffixDiffers)
                    throw new InvalidDataException("Same-bit alternative continuation failed its common-prefix check.");
                sameBit.Add(new ContinuationCheck(delay, channel, offset, bit, through, first.Length, prefixEqual, suffixDiffers, alternateTrace));
            }
        }
        return new PairChecks(opposite.ToArray(), sameBit.ToArray());
    }

    public static ConditionalBitCount[] ConditionalCounts(IEnumerable<TrialRow> rows) => rows
        .GroupBy(x => new { x.Channel, x.ClockOffsetTicks, x.SourceBit })
        .OrderBy(x => x.Key.Channel).ThenBy(x => x.Key.ClockOffsetTicks).ThenBy(x => x.Key.SourceBit)
        .Select(group => new ConditionalBitCount(group.Key.Channel, group.Key.ClockOffsetTicks, group.Key.SourceBit,
            group.Count(), group.Count(x => x.SignedDecision is not null), group.Count(x => x.SignedDecision is null)))
        .ToArray();

    private static Execution Execute(string id, int delay, Channel channel, int clockOffset, int bit, double[] waveform)
    {
        var chain = new StreamingChannel(channel);
        var decoder = new StreamingDecoder(Threshold);
        var traces = new List<ReceiverSample>();
        var firstNonzero = (int?)null;
        var peakMagnitude = (double?)null;
        var peakTick = (int?)null;
        var stopTick = delay + waveform.Length;
        for (var tick = 0; tick <= stopTick; tick++)
        {
            var current = channel == Channel.Sham ? 0.0 : Source.CurrentSample(tick, delay, bit, waveform);
            var shaped = chain.Accept(current);
            var decision = decoder.Accept(shaped);
            var corrected = tick;
            var raw = checked(corrected + clockOffset);
            traces.Add(new ReceiverSample(raw, corrected, current, shaped, decision));

            if (shaped != 0 && firstNonzero is null) firstNonzero = tick;
            var magnitude = Math.Abs(shaped);
            if (magnitude > 0 && (peakMagnitude is null || magnitude > peakMagnitude.Value))
            {
                peakMagnitude = magnitude;
                peakTick = tick;
            }
        }

        var finalDecision = decoder.Decision;
        var decisionTick = decoder.DecisionTick;
        var firstEligible = delay;
        var row = new TrialRow(id, delay, channel, clockOffset, bit, firstEligible,
            firstEligible + clockOffset, firstNonzero, firstNonzero is null ? null : firstNonzero + clockOffset,
            finalDecision, decisionTick, decisionTick is null ? null : decisionTick + clockOffset,
            peakMagnitude, peakTick, peakTick is null ? null : peakTick + clockOffset, traces.ToArray());
        return new Execution(row, traces.ToArray());
    }

    private static void CheckFrozenExpectations(TrialRow row)
    {
        if (row.Channel == Channel.Sham)
        {
            if (row.FirstNonzeroCorrectedTick is not null || row.PeakMagnitude is not null || row.PeakCorrectedTick is not null || row.SignedDecision is not null)
                throw new InvalidDataException("Sham channel must abstain with null peak fields.");
            return;
        }

        if (row.FirstNonzeroCorrectedTick != row.DelayTicks || row.DecisionCorrectedTick != row.DelayTicks + 1)
            throw new InvalidDataException("A real channel changed earliest arrival or the frozen threshold decision tick.");
        var expectedPeak = row.DelayTicks + (row.Channel == Channel.Ordinary ? 2 : 1);
        if (row.PeakCorrectedTick != expectedPeak)
            throw new InvalidDataException("Peak tick differs from the frozen ordinary/reshaped expectation.");
        var expectedDecision = row.SourceBit;
        if (row.SignedDecision != expectedDecision)
            throw new InvalidDataException("Decoder signed decision does not match the injected deterministic bit.");
    }

}

internal static class Source
{
    public static double CurrentSample(int receiverTick, int delay, int bit, double[] waveform)
    {
        var sourceIndex = receiverTick - delay;
        if (sourceIndex < 0 || sourceIndex >= waveform.Length) return 0;
        var sign = bit == 1 ? 1.0 : -1.0;
        return sign * waveform[sourceIndex];
    }
}

internal sealed class StreamingChannel(Channel channel)
{
    private double _previousInput;

    public double Accept(double currentInput)
    {
        var output = channel switch
        {
            Channel.Sham => 0.0,
            Channel.Ordinary => currentInput,
            Channel.Reshaped => currentInput - 0.5 * _previousInput,
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        };
        _previousInput = currentInput;
        return output;
    }
}

internal sealed class StreamingDecoder(double threshold)
{
    public int? Decision { get; private set; }
    public int? DecisionTick { get; private set; }
    private int _tick;

    public int? Accept(double currentOutput)
    {
        if (Decision is null && Math.Abs(currentOutput) >= threshold)
        {
            Decision = currentOutput > 0 ? 1 : 0;
            DecisionTick = _tick;
        }
        _tick++;
        return Decision;
    }
}

internal static class ExternalAudit
{
    public static AuditReport Run(TrialRow[] rows, ConditionalBitCount[] counts, PairChecks paired)
    {
        if (rows.Length != 36 || paired.OppositeBitPrefixChecks.Length != 18 || paired.SameBitContinuationChecks.Length != 36)
            throw new InvalidDataException("External audit received incomplete trial or pairing data.");
        var expectedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var delay in new[] { 8, 16, 32 })
        foreach (var channel in Enum.GetValues<Channel>())
        foreach (var offset in new[] { 0, 3 })
        foreach (var bit in new[] { 0, 1 })
            expectedIds.Add($"d{delay}-{channel.ToString().ToLowerInvariant()}-c{offset}-b{bit}");
        if (!rows.Select(x => x.TrialId).ToHashSet(StringComparer.Ordinal).SetEquals(expectedIds))
            throw new InvalidDataException("Trial IDs do not cover the frozen 3x3x2 grid and both bits exactly once.");
        if (!counts.SequenceEqual(Experiment.ConditionalCounts(rows)))
            throw new InvalidDataException("Conditional bit/abstention counts do not match trial rows.");
        foreach (var row in rows) CheckRow(row);
        foreach (var delay in new[] { 8, 16, 32 })
        foreach (var channel in Enum.GetValues<Channel>())
        foreach (var offset in new[] { 0, 3 })
        {
            var zero = rows.Single(x => x.DelayTicks == delay && x.Channel == channel && x.ClockOffsetTicks == offset && x.SourceBit == 0);
            var one = rows.Single(x => x.DelayTicks == delay && x.Channel == channel && x.ClockOffsetTicks == offset && x.SourceBit == 1);
            var opposite = paired.OppositeBitPrefixChecks.Single(x => x.DelayTicks == delay && x.Channel == channel && x.ClockOffsetTicks == offset);
            if (opposite.SamplesCompared != delay || !opposite.PrefixEqual || !opposite.NoDecisionBeforeArrival ||
                !zero.ReceiverHistory.Take(delay).SequenceEqual(one.ReceiverHistory.Take(delay)))
                throw new InvalidDataException("Recorded opposite-bit receiver histories disagree.");
            foreach (var row in new[] { zero, one })
            {
                var c = paired.SameBitContinuationChecks.Single(x => x.DelayTicks == delay && x.Channel == channel && x.ClockOffsetTicks == offset && x.SourceBit == row.SourceBit);
                if (c.AlternateHistory is null || c.ComparedThroughCorrectedTick != delay + 2 || c.SamplesCompared != delay + 3 || !c.PrefixEqual || !c.SuffixActuallyDiffers)
                    throw new InvalidDataException("Missing or inconsistent continuation evidence.");
                CheckHistory(row, c.AlternateHistory, true);
                if (!row.ReceiverHistory.Take(delay + 3).SequenceEqual(c.AlternateHistory.Take(delay + 3)))
                    throw new InvalidDataException("Recorded alternative continuation prefix disagrees.");
            }
        }

        var victim = rows.Single(x => x.Channel == Channel.Ordinary && x.ClockOffsetTicks == 0 && x.SourceBit == 1 && x.DelayTicks == 8);
        var fault = victim with
        {
            DecisionCorrectedTick = victim.FirstEligibleArrivalCorrectedTick - 1,
            DecisionRawTick = victim.FirstEligibleArrivalRawTick - 1
        };
        var caught = false;
        try { CheckNoPrearrivalDecision(fault); }
        catch (InvalidDataException) { caught = true; }
        if (!caught) throw new InvalidDataException("Independent audit failed to catch the injected early-label fault.");

        return new AuditReport("passed", rows.Length, 0, true, true, true,
            "An intentional decision timestamp at arrival-1 was rejected by the external no-early-decision check.");
    }

    private static void CheckNoPrearrivalDecision(TrialRow row)
    {
        if (row.SignedDecision is null) return;
        if (row.DecisionCorrectedTick is null || row.DecisionCorrectedTick < row.FirstEligibleArrivalCorrectedTick)
            throw new InvalidDataException($"Early decision found in {row.TrialId}.");
        if (row.DecisionRawTick - row.ClockOffsetTicks != row.DecisionCorrectedTick)
            throw new InvalidDataException($"Clock correction mismatch in {row.TrialId}.");
    }

    private static void CheckRow(TrialRow row)
    {
        var expectedId = $"d{row.DelayTicks}-{row.Channel.ToString().ToLowerInvariant()}-c{row.ClockOffsetTicks}-b{row.SourceBit}";
        if (row.TrialId != expectedId || row.FirstEligibleArrivalCorrectedTick != row.DelayTicks || row.FirstEligibleArrivalRawTick != row.DelayTicks + row.ClockOffsetTicks)
            throw new InvalidDataException("Trial identity or eligible arrival mismatch.");
        CheckHistory(row, row.ReceiverHistory, false);
        CheckNoPrearrivalDecision(row);
        if (row.ReceiverHistory.Length != row.DelayTicks + 6)
            throw new InvalidDataException($"Unexpected receiver history length in {row.TrialId}.");
        foreach (var sample in row.ReceiverHistory)
        {
            if (sample.TimestampRawTicks - row.ClockOffsetTicks != sample.TimestampCorrectedTicks)
                throw new InvalidDataException($"Raw/corrected timestamp mismatch in {row.TrialId}.");
            if (sample.TimestampCorrectedTicks < row.FirstEligibleArrivalCorrectedTick &&
                (sample.CurrentSample != 0 || sample.ChannelOutput != 0 || sample.DecoderDecision is not null))
                throw new InvalidDataException($"Receiver output changed before eligible arrival in {row.TrialId}.");
        }

        var firstNonzero = row.ReceiverHistory.FirstOrDefault(x => x.ChannelOutput != 0)?.TimestampCorrectedTicks;
        if (firstNonzero != row.FirstNonzeroCorrectedTick || row.FirstNonzeroRawTick != (firstNonzero is null ? null : firstNonzero + row.ClockOffsetTicks))
            throw new InvalidDataException($"First nonzero sample field mismatch in {row.TrialId}.");
        var actualDecision = row.ReceiverHistory.FirstOrDefault(x => x.DecoderDecision is not null);
        if (row.SignedDecision != actualDecision?.DecoderDecision || row.DecisionCorrectedTick != actualDecision?.TimestampCorrectedTicks ||
            row.DecisionRawTick != (actualDecision is null ? null : actualDecision.TimestampRawTicks))
            throw new InvalidDataException($"Decision fields do not match trace in {row.TrialId}.");
        if (row.SignedDecision is not null)
        {
            var decisionSample = row.ReceiverHistory.FirstOrDefault(x => x.DecoderDecision is not null);
            if (decisionSample is null || decisionSample.DecoderDecision != row.SignedDecision ||
                decisionSample.TimestampCorrectedTicks != row.DecisionCorrectedTick)
                throw new InvalidDataException($"Decision does not match the streaming receiver history in {row.TrialId}.");
            if (row.Channel != Channel.Sham && row.SignedDecision != row.SourceBit)
                throw new InvalidDataException($"Scored bit mismatch in {row.TrialId}.");
        }

        if (row.Channel == Channel.Sham)
        {
            if (row.PeakMagnitude is not null || row.PeakCorrectedTick is not null || row.PeakRawTick is not null || row.FirstNonzeroCorrectedTick is not null)
                throw new InvalidDataException($"Sham null peak/first-sample fields were not preserved in {row.TrialId}.");
            return;
        }
        var max = row.ReceiverHistory.Select(x => Math.Abs(x.ChannelOutput)).Max();
        var maxTick = row.ReceiverHistory.First(x => Math.Abs(x.ChannelOutput) == max).TimestampCorrectedTicks;
        if (row.PeakMagnitude != max || row.PeakCorrectedTick != maxTick || row.PeakRawTick != maxTick + row.ClockOffsetTicks)
            throw new InvalidDataException($"Peak fields do not match receiver history in {row.TrialId}.");
    }

    // Independent frozen-equation replay: no production generator, channel, decoder or pair checker.
    private static void CheckHistory(TrialRow row, ReceiverSample[] history, bool alternate)
    {
        double[] waveform = alternate ? [0.2, 0.8, 1.0, 0.05, 1.0] : [0.2, 0.8, 1.0, 0.95, 0.1];
        if (history.Length != row.DelayTicks + 6) throw new InvalidDataException("Incomplete trace.");
        double previous = 0;
        int? latched = null;
        for (int tick = 0; tick < history.Length; tick++)
        {
            var sample = history[tick];
            int i = tick - row.DelayTicks;
            double current = row.Channel == Channel.Sham || i < 0 || i >= waveform.Length ? 0 : (row.SourceBit == 1 ? 1 : -1) * waveform[i];
            double expected = row.Channel == Channel.Sham ? 0 : row.Channel == Channel.Ordinary ? current : current - 0.5 * previous;
            if (latched is null && Math.Abs(expected) >= 0.5) latched = expected > 0 ? 1 : 0;
            if (sample.TimestampCorrectedTicks != tick || sample.TimestampRawTicks != tick + row.ClockOffsetTicks ||
                Math.Abs(sample.CurrentSample - current) > 1e-12 || Math.Abs(sample.ChannelOutput - expected) > 1e-12 || sample.DecoderDecision != latched)
                throw new InvalidDataException($"Independent receiver replay mismatch in {row.TrialId} at tick {tick}.");
            previous = current;
        }
    }
}

internal enum Channel { Sham, Ordinary, Reshaped }
internal sealed record Execution(TrialRow Row, ReceiverSample[] Trace);
internal sealed record ReceiverSample(int TimestampRawTicks, int TimestampCorrectedTicks, double CurrentSample,
    double ChannelOutput, int? DecoderDecision);
internal sealed record TrialRow(string TrialId, int DelayTicks, Channel Channel, int ClockOffsetTicks, int SourceBit,
    int FirstEligibleArrivalCorrectedTick, int FirstEligibleArrivalRawTick, int? FirstNonzeroCorrectedTick,
    int? FirstNonzeroRawTick, int? SignedDecision, int? DecisionCorrectedTick, int? DecisionRawTick,
    double? PeakMagnitude, int? PeakCorrectedTick, int? PeakRawTick, ReceiverSample[] ReceiverHistory);
internal sealed record OppositeBitPrefixCheck(int DelayTicks, Channel Channel, int ClockOffsetTicks, int SamplesCompared,
    bool PrefixEqual, bool NoDecisionBeforeArrival);
internal sealed record ContinuationCheck(int DelayTicks, Channel Channel, int ClockOffsetTicks, int SourceBit,
    int ComparedThroughCorrectedTick, int SamplesCompared, bool PrefixEqual, bool SuffixActuallyDiffers, ReceiverSample[]? AlternateHistory = null);
internal sealed record PairChecks(OppositeBitPrefixCheck[] OppositeBitPrefixChecks, ContinuationCheck[] SameBitContinuationChecks);
internal sealed record ConditionalBitCount(Channel Channel, int ClockOffsetTicks, int SourceBit,
    int TrialCount, int DecisionCount, int AbstentionCount);
internal sealed record AuditReport(string Status, int RowsChecked, int EarlyDecisions, bool OppositeBitPrefixPassed,
    bool SameBitContinuationPassed, bool InjectedEarlyLabelCaught, string FaultControl);
internal sealed record RuntimeInfo(string Command, string Framework, string OperatingSystem, string Architecture, string RuntimeVersion);
internal sealed record RunLock(string Schema, string ProtocolHash, string CliHash, RuntimeInfo Runtime);
internal sealed record RunReport(string Schema, string EvidenceClass, bool PhysicalFreshBits,
    string Scope, string ProtocolHash, string CliHash, TrialRow[] Trials, ConditionalBitCount[] ConditionalBitCounts,
    PairChecks PairChecks, AuditReport Audit);
