#:property PublishAot=false
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// P-0009. Parent coordinates are FITS one-based pixel centers, inclusive.
const int nx = 1412, ny = 1426, nz = 3761;
const int x1 = 392, x2 = 426, y1 = 836, y2 = 870, z1 = 1481, z2 = 1537;
const int w = x2 - x1 + 1, h = y2 - y1 + 1, depth = z2 - z1 + 1;
const long parentSize = 68155401600;
const string publicUrl = "https://www.canfar.net/storage/vault/file/phangs/RELEASES/PHANGS-MUSE/DR1.0/DATACUBES/NGC0628_PHANGS_DATACUBE_native.fits";
if (args.Length is not (1 or 3) || (args.Length == 3 && args[1] != "--replay"))
    throw new ArgumentException("Supply an empty output directory, optionally followed by --replay and a saved range directory.");
string? replayDir = args.Length == 3 ? Path.GetFullPath(args[2]) : null;
string dir = Path.GetFullPath(args[0]);
Directory.CreateDirectory(dir);
if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new IOException("Output directory must be empty.");
using var http = new HttpClient(new HttpClientHandler { MaxAutomaticRedirections = 5, AutomaticDecompression = DecompressionMethods.None });
using var totalTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(9));
var chunks = new ConcurrentBag<Receipt>();
var headers = new List<ParentHeader>();
var json = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
var startUtc = DateTimeOffset.UtcNow;
Uri storage = new(publicUrl);
DateTimeOffset? validator = null;
int issued = 0;
long budget = 0;
string? cutoutSha256 = null, failure = null;
try
{
    long offset = 0;
    foreach (var (ext, bitpix) in new[] { ("PRIMARY", 8), ("DATA", -32), ("STAT", -32), ("DQ", 8) })
    {
        var cards = new List<string>();
        long startHeader = offset;
        bool ended = false;
        while (!ended)
        {
            if (offset - startHeader >= 2880 * 20) throw new InvalidDataException("Header block limit.");
            var block = await Range(offset, 2880, $"{ext}-header-{(offset - startHeader) / 2880}.bin");
            for (int i = 0; i < block.Length; i += 80)
            {
                string card = Encoding.ASCII.GetString(block, i, 80);
                cards.Add(card);
                if (Key(card) == "END") { ended = true; break; }
            }
            offset += 2880;
        }
        string Value(string key) => cards.Where(c => Key(c) == key).Select(CardValue).Single();
        int Int(string key) => int.Parse(Value(key), CultureInfo.InvariantCulture);
        if (Int("BITPIX") != bitpix) throw new InvalidDataException($"Unexpected BITPIX in {ext}.");
        long length = 0;
        if (ext == "PRIMARY")
        {
            if (Value("SIMPLE") != "T" || Int("NAXIS") != 0) throw new InvalidDataException("Unexpected primary HDU.");
        }
        else
        {
            if (Value("XTENSION").Trim() != "IMAGE" || Value("EXTNAME").Trim() != ext || Int("NAXIS") != 3 ||
                Int("NAXIS1") != nx || Int("NAXIS2") != ny || Int("NAXIS3") != nz || Int("PCOUNT") != 0 || Int("GCOUNT") != 1)
                throw new InvalidDataException($"Unexpected native dimensions or HDU in {ext}.");
            length = (long)nx * ny * nz * (Math.Abs(bitpix) / 8);
        }
        headers.Add(new ParentHeader(ext, startHeader, offset, bitpix, cards.ToArray()));
        offset += Padded(length);
    }
    if (offset != parentSize) throw new InvalidDataException("Parent HDUs do not span expected size.");

    var jobs = from head in headers.Skip(1) from z in Enumerable.Range(z1, depth) select (head, z);
    await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = totalTimeout.Token },
        async (job, _) =>
        {
            int bpp = Math.Abs(job.head.Bitpix) / 8;
            long first = job.head.DataStart + (((long)(job.z - 1) * ny + (y1 - 1)) * nx + x1 - 1) * bpp;
            int count = ((h - 1) * nx + w) * bpp;
            await Range(first, count, $"{job.head.Name}-{job.z}.bin");
        });

    string child = Path.Combine(dir, "cutout.fits");
    using (var output = new FileStream(child + ".partial", FileMode.CreateNew, FileAccess.Write))
    {
        foreach (var head in headers)
        {
            var cards = new List<string>();
            foreach (string original in head.Cards)
            {
                string key = Key(original);
                if (key is "CHECKSUM" or "DATASUM" or "END") continue;
                string card = original;
                if (head.Name != "PRIMARY")
                {
                    if (key is "NAXIS1" or "NAXIS2" or "NAXIS3")
                        card = Numeric(key, (key == "NAXIS1" ? w : key == "NAXIS2" ? h : depth).ToString(CultureInfo.InvariantCulture));
                    if (key is "CRPIX1" or "CRPIX2" or "CRPIX3")
                    {
                        decimal old = decimal.Parse(CardValue(original), NumberStyles.Float, CultureInfo.InvariantCulture);
                        int first = key == "CRPIX1" ? x1 : key == "CRPIX2" ? y1 : z1;
                        card = Numeric(key, (old - (first - 1)).ToString(CultureInfo.InvariantCulture));
                    }
                }
                cards.Add(card);
            }
            cards.Add("HISTORY TRUTH P-0009 native-pixel subset of PHANGS-MUSE DR1 CADC release.".PadRight(80));
            cards.Add("END".PadRight(80));
            string header = string.Concat(cards);
            output.Write(Encoding.ASCII.GetBytes(header.PadRight((int)Padded(header.Length))));
            if (head.Name == "PRIMARY") continue;
            int bpp = Math.Abs(head.Bitpix) / 8;
            for (int z = z1; z <= z2; z++)
            {
                byte[] slab = File.ReadAllBytes(Path.Combine(dir, $"{head.Name}-{z}.bin"));
                for (int row = 0; row < h; row++) output.Write(slab, row * nx * bpp, w * bpp);
            }
            int dataSize = w * h * depth * bpp;
            output.Write(new byte[Padded(dataSize) - dataSize]);
        }
    }
    File.Move(child + ".partial", child);
    using var fits = File.OpenRead(child);
    cutoutSha256 = Convert.ToHexStringLower(SHA256.HashData(fits));
}
catch (Exception ex)
{
    // Keep diagnostics public-safe. Some redirect URLs contain expiring credentials.
    failure = ex is HttpRequestException ? $"HTTP transport failure ({((HttpRequestException)ex).StatusCode})" : ex.Message;
    Console.Error.WriteLine(failure);
}
finally
{
    var manifest = new { schema = "truth-phangs-cadc-ranges-v1", publicUrl, startUtc, finishedUtc = DateTimeOffset.UtcNow,
        mode = replayDir is null ? "network" : "local-range-replay",
        parentSize, lastModified = validator, requestCount = replayDir is null ? issued : 0, reservedBodyBytes = budget,
        parentShape = new[] { nx, ny, nz }, boundsFitsOneBasedInclusive = new[] { x1,x2,y1,y2,z1,z2 },
        headers = headers.Select(v => new { v.Name, v.HeaderStart, v.DataStart, v.Bitpix }),
        chunks = chunks.OrderBy(c => c.First).ToArray(), cutoutSha256, failure };
    File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest, json) + "\n");
    Console.WriteLine($"{chunks.Count} accepted ranges ({(replayDir is null ? "network" : "local replay")}), cutout SHA-256 {cutoutSha256}");
}
return failure is null ? 0 : 1;

async Task<byte[]> Range(long first, int length, string name)
{
    if (Interlocked.Increment(ref issued) > 210 || Interlocked.Add(ref budget, length) > 63L * 1024 * 1024)
        throw new InvalidDataException("Registered request or byte budget exhausted.");
    if (replayDir is not null)
    {
        byte[] stored = await File.ReadAllBytesAsync(Path.Combine(replayDir, name), totalTimeout.Token);
        if (stored.Length != length) throw new InvalidDataException($"{name}: wrong preserved range size.");
        await File.WriteAllBytesAsync(Path.Combine(dir, name), stored, totalTimeout.Token);
        chunks.Add(new Receipt(name, first, length, Convert.ToHexStringLower(SHA256.HashData(stored))));
        return stored;
    }
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(totalTimeout.Token);
    timeout.CancelAfter(TimeSpan.FromSeconds(30));
    using var request = new HttpRequestMessage(HttpMethod.Get, storage);
    request.Headers.Range = new RangeHeaderValue(first, first + length - 1);
    if (validator.HasValue) request.Headers.IfUnmodifiedSince = validator;
    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
    var cr = response.Content.Headers.ContentRange;
    if (response.StatusCode != HttpStatusCode.PartialContent || cr?.Unit != "bytes" ||
        cr.From != first || cr.To != first + length - 1 || cr.Length != parentSize)
        throw new InvalidDataException($"{name}: rejected HTTP {(int)response.StatusCode} or incorrect Content-Range.");
    if (response.Content.Headers.ContentLength is long actual && actual != length)
        throw new InvalidDataException($"{name}: incorrect Content-Length.");
    var modified = response.Content.Headers.LastModified ?? throw new InvalidDataException("Missing parent version date.");
    if (validator.HasValue && modified != validator) throw new InvalidDataException("Parent last-modified changed.");
    if (!validator.HasValue)
    {
        validator = modified;
        storage = response.RequestMessage?.RequestUri ?? throw new InvalidDataException("Missing delivery URL.");
        if (storage.Scheme != "https") throw new InvalidDataException("Delivery URL requires HTTPS.");
    }
    await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
    byte[] bytes = new byte[length];
    await stream.ReadExactlyAsync(bytes, timeout.Token);
    if (await stream.ReadAsync(new byte[1], timeout.Token) != 0) throw new InvalidDataException("Oversized range.");
    await File.WriteAllBytesAsync(Path.Combine(dir, name), bytes, timeout.Token);
    chunks.Add(new Receipt(name, first, length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
    return bytes;
}

static long Padded(long bytes) => (bytes + 2879) / 2880 * 2880;
static string Key(string card) => card[..8].TrimEnd();
static string CardValue(string card) => card[10..].Split('/')[0].Trim().Trim('\'').TrimEnd();
static string Numeric(string key, string value) => (key.PadRight(8) + "= " + value.PadLeft(20)).PadRight(80);
record Receipt(string Name, long First, int Length, string Sha256);
record ParentHeader(string Name, long HeaderStart, long DataStart, int Bitpix, string[] Cards);
