using System.Text.Json;
using Truth.Catalogue;

var options = WebApplication.CreateBuilder(args);
options.WebHost.UseUrls(Environment.GetEnvironmentVariable("TRUTH_CATALOGUE_URL") ?? "http://127.0.0.1:5080");
options.WebHost.UseWebRoot(ResolveWebRoot());
var app = options.Build();
var seedPath = ReadArgument(args, "--seed") ?? Environment.GetEnvironmentVariable("TRUTH_CATALOGUE_SEED");
if (string.IsNullOrWhiteSpace(seedPath))
{
    Console.Error.WriteLine("Provide a frozen 100-object JSON array with --seed <path> (or TRUTH_CATALOGUE_SEED).");
    return 2;
}
if (!File.Exists(seedPath)) { Console.Error.WriteLine($"Seed file not found: {seedPath}"); return 2; }
var dbPath = ReadArgument(args, "--db") ?? Path.Combine(Environment.CurrentDirectory, "catalogue.db");
var store = new CatalogueStore(dbPath);
var seedOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
var seed = JsonSerializer.Deserialize<List<CatalogueObject>>(await File.ReadAllTextAsync(seedPath), seedOptions)
    ?? throw new InvalidDataException("Seed JSON must be an array of catalogue objects.");
await store.EnsureInitializedAsync(seed);

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", currentRevision = store.Current().Revision }));
app.MapGet("/api/catalogue", () => Results.Ok(store.Current()));
app.MapGet("/api/revisions", () => Results.Ok(store.Revisions()));
app.MapGet("/api/revisions/{revision:int}", (int revision) => store.Revision(revision) is { } snapshot ? Results.Ok(snapshot) : Results.NotFound(new { error = "revision_not_found" }));
app.MapGet("/api/proposals", () => Results.Ok(store.Proposals()));
app.MapGet("/api/reserve", () => Results.Ok(store.Reserve()));
app.MapGet("/api/audit", (int? take) => Results.Ok(store.Audit(take ?? 200)));
app.MapTaskRoutes(new CatalogueTaskStore(dbPath));
app.MapGet("/api/catalogue/export", (HttpContext context) => Export(store.Current().Revision, context));
app.MapGet("/api/revisions/{revision:int}/export", (int revision, HttpContext context) => Export(revision, context));
app.MapPost("/api/proposals", async (SubmitProposal? request) =>
{
    try { var proposal = await store.SubmitAsync(request); return Results.Created($"/api/proposals/{proposal.Id}", proposal); }
    catch (CatalogueConflictException ex) { return Results.Conflict(new { error = "conflict", message = ex.Message, current = store.Current() }); }
    catch (CatalogueNotFoundException ex) { return Results.NotFound(new { error = "object_not_found", message = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = "invalid_request", message = ex.Message }); }
});
app.MapPost("/api/proposals/{id}/decision", async (string id, DecideProposal? request) =>
{
    try { var result = await store.DecideAsync(id, request); return Results.Ok(new { proposal = result.Proposal, catalogue = result.Snapshot ?? store.Current() }); }
    catch (CatalogueConflictException ex) { return Results.Conflict(new { error = "conflict", message = ex.Message, current = store.Current() }); }
    catch (CatalogueNotFoundException ex) { return Results.NotFound(new { error = "proposal_not_found", message = ex.Message }); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = "invalid_request", message = ex.Message }); }
});
app.MapFallbackToFile("index.html");
await app.RunAsync();
return 0;

static string? ReadArgument(string[] args, string name)
{
    for (var i = 0; i < args.Length; i++) if (args[i] == name && i + 1 < args.Length) return args[i + 1];
    return null;
}

static string ResolveWebRoot()
{
    var candidates = new[]
    {
        Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot")),
        Path.Combine(Environment.CurrentDirectory, "src", "Truth.Catalogue", "wwwroot")
    };
    return candidates.FirstOrDefault(Directory.Exists) ?? candidates[^1];
}

IResult Export(int revision, HttpContext context)
{
    try
    {
        var export = store.CanonicalExport(revision);
        context.Response.Headers["X-Catalogue-Revision"] = revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers["X-Catalogue-SHA256"] = export.Sha256;
        return Results.Bytes(export.Bytes, "application/json", $"catalogue-r{revision}-{export.Sha256[..12]}.json");
    }
    catch (CatalogueNotFoundException ex) { return Results.NotFound(new { error = "revision_not_found", message = ex.Message }); }
}
