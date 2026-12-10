using System.Text.Json;

if (args.Length != 1)
    throw new ArgumentException("Supply an output JSON path.");

const int seeds = 512, exploration = 12, visits = 90, recipes = 3;
double[,] training = { { .70, .45, .25 }, { .35, .72, .44 }, { .45, .42, .71 } };
double[,] shifted = { { .30, .65, .45 }, { .62, .35, .30 }, { .55, .50, .30 } };
var stationaryResult = Evaluate(training);
var shiftedResult = Evaluate(shifted);
bool advance = stationaryResult.VersusPooled.Lower > 0 && shiftedResult.VersusPooled.Mean >= -.02;
using var output = File.Open(args[0], FileMode.CreateNew);
JsonSerializer.Serialize(output, new Report("P-0019", "synthetic", seeds, exploration, visits,
    stationaryResult, shiftedResult, advance), new ReportJson(new JsonSerializerOptions(ReportJson.Default.Options) { NewLine = "\n" }).Report);
output.WriteByte(10);

Scenario Evaluate(double[,] probabilities)
{
    var versusPooled = new double[seeds];
    var versusFixed = new double[seeds];
    var totals = new int[3];
    var picks = new int[recipes * recipes];
    for (int seed = 1; seed <= seeds; seed++)
    {
        ulong state = (ulong)seed;
        var counts = new int[recipes, recipes];
        var pooled = new int[recipes];
        for (int context = 0; context < recipes; context++)
            for (int recipe = 0; recipe < recipes; recipe++)
                for (int observation = 0; observation < exploration; observation++)
                    if (Draw(ref state) < training[context, recipe])
                    {
                        counts[context, recipe]++;
                        pooled[recipe]++;
                    }

        // Per-recipe denominators are equal, so Beta smoothing preserves this ordering.
        int pooledRecipe = Preferred(recipe => pooled[recipe]);
        var contextRecipes = new int[recipes];
        for (int context = 0; context < recipes; context++)
        {
            int current = context;
            contextRecipes[context] = Preferred(recipe => counts[current, recipe]);
            picks[context * recipes + contextRecipes[context]]++;
        }

        int fixedHits = 0, pooledHits = 0, contextHits = 0;
        for (int visit = 0; visit < visits; visit++)
        {
            int context = visit % recipes;
            double uniform = Draw(ref state);
            if (uniform < probabilities[context, 0]) fixedHits++;
            if (uniform < probabilities[context, pooledRecipe]) pooledHits++;
            if (uniform < probabilities[context, contextRecipes[context]]) contextHits++;
        }
        totals[0] += fixedHits;
        totals[1] += pooledHits;
        totals[2] += contextHits;
        versusPooled[seed - 1] = (contextHits - pooledHits) / (double)visits;
        versusFixed[seed - 1] = (contextHits - fixedHits) / (double)visits;
    }
    return new(totals, seeds * visits, picks, Summarize(versusPooled), Summarize(versusFixed));
}

int Preferred(Func<int, int> value) =>
    Enumerable.Range(0, recipes).MaxBy(value);

static Difference Summarize(double[] values)
{
    double mean = values.Average();
    double standardError = Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) /
        ((values.Length - 1.0) * values.Length));
    return new(mean, standardError, mean - 1.96 * standardError, mean + 1.96 * standardError);
}

static double Draw(ref ulong state)
{
    ulong value = unchecked(state += 0x9E3779B97F4A7C15UL);
    value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
    value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
    return ((value ^ (value >> 31)) >> 11) * (1.0 / (1UL << 53));
}

record Scenario(int[] HitsFixedPooledContextual, int EvaluationVisitsPerPolicy,
    int[] PicksByContextAndRecipe, Difference VersusPooled, Difference VersusFixed);
record Difference(double Mean, double StandardError, double Lower, double Upper);
record Report(string Protocol, string Evidence, int Seeds, int ExplorationPerCell, int VisitsPerSeed,
    Scenario Stationary, Scenario Shifted, bool Advance);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true,
    PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Report))]
partial class ReportJson : System.Text.Json.Serialization.JsonSerializerContext;
