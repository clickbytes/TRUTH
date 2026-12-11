using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 1)
    throw new ArgumentException("Supply an unused JSON output path.");

const int contexts = 3, recipes = 3, visits = 120, probeVisits = 24, firstSeed = 1001, seedCount = 1024;
double[,] training = { { .70, .45, .25 }, { .35, .72, .44 }, { .45, .42, .71 } };
double[,] shifted = { { .30, .65, .45 }, { .62, .35, .30 }, { .55, .50, .30 } };
var stationary = Evaluate("stationary", training);
var stress = Evaluate("shift-at-deployment", shifted);
bool advance = stationary.GuardedVersusPooled.Lower95 > 0 &&
    stress.GuardedVersusContextual.Lower95 > 0 && stress.GuardedVersusPooled.Mean >= -.02;
var result = new FallbackReport("P-0031", "synthetic", firstSeed, seedCount, visits, probeVisits, stationary, stress, advance);
using var output = File.Open(args[0], FileMode.CreateNew);
var formatting = new FallbackJson(new JsonSerializerOptions(FallbackJson.Default.Options) { NewLine = "\n" });
JsonSerializer.Serialize(output, result, formatting.FallbackReport);
output.WriteByte(10);

Scenario Evaluate(string name, double[,] evaluation)
{
    var versusPooled = new double[seedCount];
    var versusContextual = new double[seedCount];
    var totals = new int[3];
    var decisions = new int[3][];
    for (int policy = 0; policy < decisions.Length; policy++)
        decisions[policy] = new int[recipes];
    int fallbacks = 0;
    for (int i = 0; i < seedCount; i++)
    {
        ulong state = (ulong)(firstSeed + i);
        var trainingHits = new int[contexts, recipes];
        var overall = new int[recipes];
        for (int context = 0; context < contexts; context++)
            for (int recipe = 0; recipe < recipes; recipe++)
                for (int trial = 0; trial < 12; trial++)
                    if (Draw(ref state) < training[context, recipe])
                    {
                        trainingHits[context, recipe]++;
                        overall[recipe]++;
                    }

        int pooled = Enumerable.Range(0, recipes).MaxBy(recipe => overall[recipe]);
        int[] contextual = Enumerable.Range(0, contexts).Select(context =>
            Enumerable.Range(0, recipes).MaxBy(recipe => trainingHits[context, recipe])).ToArray();
        int pooledProbeWins = 0, contextualProbeWins = 0;
        var hits = new int[3];
        for (int visit = 0; visit < visits; visit++)
        {
            int context = visit % contexts;
            double uniform = Draw(ref state);
            bool probing = visit < probeVisits;
            bool useContextual = probing ? visit / contexts % 2 == 0 : contextualProbeWins - pooledProbeWins >= 2;
            if (visit == probeVisits && !useContextual) fallbacks++;
            int guarded = useContextual ? contextual[context] : pooled;
            int guardedReward = uniform < evaluation[context, guarded] ? 1 : 0;
            if (probing)
            {
                if (useContextual) contextualProbeWins += guardedReward;
                else pooledProbeWins += guardedReward;
            }
            hits[0] += uniform < evaluation[context, pooled] ? 1 : 0;
            hits[1] += uniform < evaluation[context, contextual[context]] ? 1 : 0;
            hits[2] += guardedReward;
            decisions[0][pooled]++;
            decisions[1][contextual[context]]++;
            decisions[2][guarded]++;
        }
        for (int policy = 0; policy < totals.Length; policy++)
            totals[policy] += hits[policy];
        versusPooled[i] = (hits[2] - hits[0]) / (double)visits;
        versusContextual[i] = (hits[2] - hits[1]) / (double)visits;
    }
    return new(name, totals, decisions, fallbacks, Summarize(versusPooled), Summarize(versusContextual));
}

static Difference Summarize(double[] values)
{
    double mean = values.Average();
    double margin = 1.96 * Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) /
        ((values.Length - 1.0) * values.Length));
    return new(mean, mean - margin, mean + margin);
}

static double Draw(ref ulong state)
{
    ulong value = unchecked(state += 0x9E3779B97F4A7C15UL);
    value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
    value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
    return ((value ^ (value >> 31)) >> 11) * (1.0 / (1UL << 53));
}

record FallbackReport(string Protocol, string Evidence, int FirstSeed, int Seeds, int VisitsPerSeed, int ProbesPerSeed,
    Scenario Stationary, Scenario Shifted, bool Advance);
record Scenario(string Name, int[] HitsPooledContextualGuarded, int[][] RecipeCountsByPolicy, int Fallbacks,
    Difference GuardedVersusPooled, Difference GuardedVersusContextual);
record Difference(double Mean, double Lower95, double Upper95);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(FallbackReport))]
partial class FallbackJson : JsonSerializerContext;
