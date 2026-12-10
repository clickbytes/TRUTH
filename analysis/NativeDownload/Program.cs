using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Truth.NativeDownload;

internal static class Program
{
    private const long MaxBodyBytes = 8L * 1024 * 1024;
    private const string DataId = "ivo://eso.org/ID?ADP.2021-07-16T10:20:56.339";
    private const string CircleParam = "24.191156017145 15.788996447671 0.000888888888888889";
    private const string BandParam = "6.548e-7 6.625e-7";
    private const string DefaultEndpoint = "https://dataportal.eso.org/dataPortal/soda/sync";
    private static readonly Uri FixedUri = BuildRequestUri(DefaultEndpoint);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                PrintHelp();
                return 0;
            }
            if (args[0] == "self-test") return await SelfTestAsync();
            if (args[0] == "request")
            {
                Console.WriteLine(FixedUri.AbsoluteUri);
                return 0;
            }
            if (args[0] != "fetch" || args.Length < 2 || args.Length > 4)
                throw new ArgumentException("Expected: fetch <output.fits> [--endpoint <url>]");

            string path = Path.GetFullPath(args[1]);
            string endpoint = DefaultEndpoint;
            if (args.Length > 2)
            {
                if (args.Length != 4 || args[2] != "--endpoint")
                    throw new ArgumentException("Expected: fetch <output.fits> [--endpoint <url>]");
                endpoint = args[3];
            }
            // Test endpoints are allowed only on loopback to prevent changing the registered target.
            if (endpoint != DefaultEndpoint && !IsLoopbackEndpoint(endpoint))
                throw new ArgumentException("Custom endpoints must be loopback HTTP/HTTPS endpoints.");

            await FetchAsync(BuildRequestUri(endpoint), path);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return 2;
        }
    }

    private static async Task FetchAsync(Uri uri, string outputPath, HttpMessageHandler? testHandler = null)
    {
        string? directory = Path.GetDirectoryName(outputPath);
        if (directory is null || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("Output directory must already exist.");
        if (File.Exists(outputPath)) throw new IOException("Refusing to overwrite an existing output file.");

        using var client = new HttpClient(testHandler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true)
        { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/fits, application/octet-stream;q=0.8");
        request.Headers.UserAgent.ParseAdd("TRUTH-NativeDownload/1.0");

        DateTimeOffset started = DateTimeOffset.UtcNow;
        HttpStatusCode? status = null;
        string? contentType = null;
        string? diagnostic = null;
        long received = 0;
        string? sha = null;
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.partial");
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            status = response.StatusCode;
            contentType = response.Content.Headers.ContentType?.ToString();
            if (response.Headers.Location is not null)
                throw new InvalidDataException($"Redirect refused (Location={response.Headers.Location}).");
            if (!response.IsSuccessStatusCode)
            {
                string text = await ReadDiagnosticAsync(response.Content, 4096, deadline.Token);
                diagnostic = Clip(text, 4096);
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}; body diagnostic saved.");
            }
            if (response.Content.Headers.ContentLength is long length && length > MaxBodyBytes)
                throw new InvalidDataException($"Content-Length {length} exceeds the 8 MiB cap.");

            await using Stream input = await response.Content.ReadAsStreamAsync(deadline.Token);
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    while (true)
                    {
                        int n = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), deadline.Token);
                        if (n == 0) break;
                        if (received + n > MaxBodyBytes) throw new InvalidDataException("Stream exceeded the 8 MiB response cap.");
                        hash.AppendData(buffer, 0, n);
                        await output.WriteAsync(buffer.AsMemory(0, n), deadline.Token);
                        received += n;
                    }
                    if (response.Content.Headers.ContentLength is long expected && received != expected)
                        throw new InvalidDataException($"Truncated response: received {received} of {expected} declared bytes.");
                    await output.FlushAsync();
                    output.Flush(flushToDisk: true);
                    sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            if (!ValidateFitsFile(tempPath, out string why))
                throw new InvalidDataException($"Response is not a complete FITS product: {why}");
            File.Move(tempPath, outputPath);
        }
        catch (Exception e)
        {
            diagnostic ??= e.ToString();
            throw;
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            var record = new AcquisitionRecord(
                "truth-native-acquisition-v1", started, DateTimeOffset.UtcNow, uri.AbsoluteUri,
                status is null ? null : (int)status, contentType, received, sha,
                File.Exists(outputPath) ? Path.GetFileName(outputPath) : null,
                diagnostic);
            string diagPath = outputPath + ".acquisition.json";
            await File.WriteAllTextAsync(diagPath, JsonSerializer.Serialize(record, JsonOptions) + "\n", new UTF8Encoding(false));
        }
        Console.WriteLine($"Saved {received} bytes; SHA-256 {sha}; metadata {outputPath}.acquisition.json");
    }

    private static Uri BuildRequestUri(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? baseUri) || baseUri.Scheme is not ("https" or "http"))
            throw new ArgumentException("Endpoint must be an absolute HTTP(S) URL.");
        string separator = string.IsNullOrEmpty(baseUri.Query) ? "?" : "&";
        string query = "ID=" + Uri.EscapeDataString(DataId)
            + "&CIRCLE=" + Uri.EscapeDataString(CircleParam)
            + "&BAND=" + Uri.EscapeDataString(BandParam);
        return new Uri(baseUri.AbsoluteUri + separator + query);
    }

    private static bool LooksLikeFits(ReadOnlySpan<byte> bytes, out string reason)
    {
        if (bytes.Length < 80) { reason = "response shorter than one FITS card"; return false; }
        if (!bytes[..8].SequenceEqual("SIMPLE  "u8)) { reason = "missing SIMPLE keyword"; return false; }
        bool hasEnd = false;
        for (int i = 0; i + 80 <= bytes.Length; i += 80)
        {
            if (bytes.Slice(i, 8).SequenceEqual("END     "u8)) { hasEnd = true; break; }
            for (int j = i; j < i + 80; j++)
                if (bytes[j] is < 0x20 or > 0x7e) { reason = "non-ASCII primary header"; return false; }
        }
        if (!hasEnd) { reason = "END card not found in initial 2880 bytes"; return false; }
        reason = "ok";
        return true;
    }

    private static bool ValidateFitsFile(string path, out string reason)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long fileLength = stream.Length;
            if (fileLength < 2880 || fileLength % 2880 != 0) { reason = "length is not a positive multiple of 2880"; return false; }
            int hduCount = 0;
            while (stream.Position < fileLength)
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                bool foundEnd = false;
                long headerStart = stream.Position;
                byte[] block = new byte[2880];
                do
                {
                    if (stream.Position + 2880 > fileLength) { reason = "truncated FITS header block"; return false; }
                    stream.ReadExactly(block);
                    for (int offset = 0; offset < block.Length; offset += 80)
                    {
                        ReadOnlySpan<byte> card = block.AsSpan(offset, 80);
                        foreach (byte b in card)
                            if (b is < 0x20 or > 0x7e) { reason = "non-ASCII FITS header card"; return false; }
                        string key = Encoding.ASCII.GetString(card[..8]).Trim();
                        if (key == "END") { foundEnd = true; break; }
                        if (card[8] == (byte)'=') values[key] = Encoding.ASCII.GetString(card[10..]).Split('/')[0].Trim();
                    }
                } while (!foundEnd);
                if (!values.TryGetValue("BITPIX", out string? bitpixText) || !int.TryParse(bitpixText, out int bitpix) ||
                    !values.TryGetValue("NAXIS", out string? naxisText) || !int.TryParse(naxisText, out int naxis) || naxis is < 0 or > 999)
                { reason = "missing or invalid BITPIX/NAXIS"; return false; }
                int bytesPerElement = Math.Abs(bitpix) switch { 8 => 1, 16 => 2, 32 => 4, 64 => 8, _ => 0 };
                if (bytesPerElement == 0) { reason = "unsupported BITPIX"; return false; }
                long elements = naxis == 0 ? 0 : 1;
                for (int axis = 1; axis <= naxis; axis++)
                {
                    if (!values.TryGetValue($"NAXIS{axis}", out string? axisText) || !long.TryParse(axisText, out long axisLength) || axisLength < 0)
                    { reason = $"missing or invalid NAXIS{axis}"; return false; }
                    elements = checked(elements * axisLength);
                }
                long pcount = values.TryGetValue("PCOUNT", out string? pText) && long.TryParse(pText, out long p) ? p : 0;
                long gcount = values.TryGetValue("GCOUNT", out string? gText) && long.TryParse(gText, out long g) ? g : 1;
                if (pcount < 0 || gcount < 1) { reason = "invalid PCOUNT/GCOUNT"; return false; }
                long dataBytes = naxis == 0 ? 0 : checked(checked(elements + pcount) * gcount * bytesPerElement);
                long paddedDataBytes = checked((dataBytes + 2879) / 2880 * 2880);
                long next = checked(stream.Position + paddedDataBytes);
                if (next > fileLength) { reason = "truncated HDU data"; return false; }
                stream.Position = next;
                hduCount++;
                if (hduCount == 1 && !values.ContainsKey("SIMPLE")) { reason = "primary HDU missing SIMPLE"; return false; }
            }
            if (hduCount == 0 || stream.Position != fileLength) { reason = "no complete FITS HDU sequence"; return false; }
            reason = "ok";
            return true;
        }
        catch (Exception ex) when (ex is IOException or OverflowException or ArgumentException)
        { reason = $"malformed FITS structure: {ex.Message}"; return false; }
    }

    private static async Task<string> ReadDiagnosticAsync(HttpContent content, int max, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        byte[] buffer = new byte[max];
        int used = 0;
        while (used < max)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(used, max - used), cancellationToken);
            if (n == 0) break;
            used += n;
        }
        return Encoding.UTF8.GetString(buffer, 0, used);
    }

    private static bool IsLoopbackEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme is "http" or "https" &&
        (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(uri.Host, out IPAddress? ip) && IPAddress.IsLoopback(ip));

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static async Task<int> SelfTestAsync()
    {
        Uri u = BuildRequestUri(DefaultEndpoint);
        var q = System.Web.HttpUtility.ParseQueryString(u.Query);
        if (q["ID"] != DataId || q["CIRCLE"] != CircleParam || q["BAND"] != BandParam)
            throw new InvalidOperationException("SODA request query regression.");
        byte[] fits = MakeFitsHeader();
        if (!LooksLikeFits(fits, out _) || LooksLikeFits("<html>bad"u8, out _))
            throw new InvalidOperationException("FITS validator regression.");
        string tempDir = Path.Combine(Path.GetTempPath(), "truth-native-download-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string good = Path.Combine(tempDir, "ok.fits");
            var goodHandler = new FakeHandler(req =>
            {
                if (req.Method != HttpMethod.Get || req.RequestUri?.Host != "localhost")
                    throw new InvalidOperationException("Synthetic fetch escaped its loopback endpoint.");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fits) };
            });
            await FetchAsync(BuildRequestUri("http://localhost/soda"), good, goodHandler);
            if (!File.ReadAllBytes(good).AsSpan().SequenceEqual(fits) || !File.Exists(good + ".acquisition.json"))
                throw new InvalidOperationException("Synthetic success fetch did not persist bytes and sidecar.");

            string bad = Path.Combine(tempDir, "bad.fits");
            var badHandler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent("<html>archive error</html>"u8.ToArray()) });
            bool rejected = false;
            try { await FetchAsync(BuildRequestUri("http://localhost/soda"), bad, badHandler); }
            catch (InvalidDataException) { rejected = true; }
            if (!rejected || File.Exists(bad) || !File.Exists(bad + ".acquisition.json"))
                throw new InvalidOperationException("Synthetic HTML response was not rejected with diagnostics.");

            string truncated = Path.Combine(tempDir, "truncated.fits");
            byte[] validDataHdu = MakeImageFits();
            var shortHandler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(validDataHdu.AsSpan(0, 2880).ToArray()) });
            rejected = false;
            try { await FetchAsync(BuildRequestUri("http://localhost/soda"), truncated, shortHandler); }
            catch (InvalidDataException) { rejected = true; }
            if (!rejected || File.Exists(truncated))
                throw new InvalidOperationException("Synthetic truncated response was not rejected.");
        }
        finally { Directory.Delete(tempDir, recursive: true); }
        Console.WriteLine("Synthetic local checks passed: frozen SODA parameters and FITS/error rejection.");
        return 0;
    }

    private static byte[] MakeFitsHeader()
    {
        string[] cards = [
            "SIMPLE  =                    T", "BITPIX  =                   16", "NAXIS   =                    0", "END"];
        byte[] result = Enumerable.Repeat((byte)' ', 2880).ToArray();
        for (int i = 0; i < cards.Length; i++) Encoding.ASCII.GetBytes(cards[i].PadRight(80)).CopyTo(result, i * 80);
        return result;
    }

    private static byte[] MakeImageFits()
    {
        string[] cards = [
            "SIMPLE  =                    T", "BITPIX  =                   16", "NAXIS   =                    1",
            "NAXIS1  =                 1440", "END"];
        byte[] result = Enumerable.Repeat((byte)' ', 5760).ToArray();
        for (int i = 0; i < cards.Length; i++) Encoding.ASCII.GetBytes(cards[i].PadRight(80)).CopyTo(result, i * 80);
        return result;
    }

    private static void PrintHelp() => Console.WriteLine("""
        Truth.NativeDownload — bounded P-0008 ESO SODA acquisition
        request                         Print the frozen request URL; no network access.
        fetch <output.fits>             Fetch once; refuses overwrite, redirects and bodies > 8 MiB.
        self-test                       Run local synthetic request/FITS checks; no network access.
        fetch <output.fits> --endpoint <loopback-url>  Use only for a local test server.
        A sidecar <output.fits>.acquisition.json records status, byte count, SHA-256 and diagnostics.
        """);

    private sealed record AcquisitionRecord(string Schema, DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc,
        string RequestUrl, int? HttpStatus, string? ContentType, long BytesReceived, string? Sha256,
        string? SavedFile, string? Diagnostic);

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
