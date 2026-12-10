using System.Buffers.Binary;
using System.Globalization;
using System.Diagnostics;
using System.Text.Json;

namespace NativeCutout;

internal static class Program
{
    private const double CenterRaDeg = 24.191156017145;
    private const double CenterDecDeg = 15.788996447671;
    private const double RadiusArcsec = 3.0;
    private const double WaveMinAngstrom = 6550.0;
    private const double WaveMaxAngstrom = 6620.0;
    private const double EdgeToleranceAngstrom = 0.000001;
    private const long MaxInputBytes = 8L * 1024 * 1024;
    private static string FirstNonEmpty(string a, string b) => string.IsNullOrWhiteSpace(a) ? b : a;

    private static void VerifyWcs(FitsHeader reference, FitsHeader other)
    {
        foreach (string key in new[] { "CTYPE1", "CTYPE2", "CTYPE3", "CUNIT1", "CUNIT2", "CUNIT3", "RADESYS" })
            if (reference.GetString(key) != other.GetString(key)) throw new InvalidDataException($"Unsynchronized extension WCS: {key}.");
        foreach (string key in new[] { "CRPIX1", "CRPIX2", "CRPIX3", "CRVAL1", "CRVAL2", "CRVAL3", "CD1_1", "CD1_2", "CD2_1", "CD2_2", "CD3_3" })
        {
            double a = reference.GetDouble(key), b = other.GetDouble(key);
            if (!double.IsFinite(a) || !double.IsFinite(b) || a != b) throw new InvalidDataException($"Unsynchronized or missing extension WCS: {key}.");
        }
        foreach (string key in new[] { "CD1_3", "CD2_3", "CD3_1", "CD3_2" })
        {
            double a = reference.GetDouble(key, string.IsNullOrEmpty(reference.GetString(key)) ? 0 : double.NaN);
            double b = other.GetDouble(key, string.IsNullOrEmpty(other.GetString(key)) ? 0 : double.NaN);
            if (!double.IsFinite(a) || !double.IsFinite(b) || a != 0 || b != 0) throw new InvalidDataException($"Unsupported coupled WCS: {key}.");
        }
        foreach (string key in new[] { "PC1_1", "PC1_2", "PC1_3", "PC2_1", "PC2_2", "PC2_3", "PC3_1", "PC3_2", "PC3_3" })
            if (!string.IsNullOrEmpty(reference.GetString(key)) || !string.IsNullOrEmpty(other.GetString(key))) throw new InvalidDataException($"Unsupported PC matrix: {key}.");
        if (!string.IsNullOrEmpty(other.GetString("SPECSYS")) && other.GetString("SPECSYS") != "BARYCENT") throw new InvalidDataException("Conflicting extension spectral frame.");
        double eq = other.GetDouble("EQUINOX", double.NaN);
        if (!string.IsNullOrEmpty(other.GetString("EQUINOX")) && (!double.IsFinite(eq) || eq != 2000)) throw new InvalidDataException("Conflicting extension equinox.");
    }

    private static void VerifyLockedHeaderBlocks(JsonElement lockJson, string block0Path, string? block1Path)
    {
        var blocks = lockJson.GetProperty("parentDataHeaderBlocks").EnumerateArray().ToArray();
        if (blocks.Length != 2) throw new InvalidDataException("Acquisition lock must contain exactly two native DATA header block hashes.");
        byte[][] supplied;
        if (string.IsNullOrWhiteSpace(block1Path))
        {
            byte[] complete = File.ReadAllBytes(block0Path);
            long expectedTotal = blocks.Sum(b => b.GetProperty("bytes").GetInt64());
            if (complete.LongLength != expectedTotal) throw new InvalidDataException("Complete native DATA header length differs from acquisition lock.");
            supplied = blocks.Select((b, i) => complete.Skip(checked((int)blocks.Take(i).Sum(x => x.GetProperty("bytes").GetInt64()))).Take(checked((int)b.GetProperty("bytes").GetInt64())).ToArray()).ToArray();
        }
        else supplied = [File.ReadAllBytes(block0Path), File.ReadAllBytes(block1Path)];
        string[] paths = [block0Path, block1Path ?? ""];
        for (int i = 0; i < 2; i++)
        {
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(supplied[i])).ToLowerInvariant();
            bool wrongName = !string.IsNullOrWhiteSpace(block1Path) && Path.GetFileName(paths[i]) != blocks[i].GetProperty("name").GetString();
            if (wrongName || supplied[i].LongLength != blocks[i].GetProperty("bytes").GetInt64() || hash != blocks[i].GetProperty("sha256").GetString())
                throw new InvalidDataException($"Native parent header block {i} does not match the acquisition lock.");
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "--selftest")
            {
                SelfTest();
                Console.WriteLine("selftest passed");
                return 0;
            }
            if (args.Length < 2 || args.Length > 4)
            {
                Console.Error.WriteLine("Usage: NativeCutout <bounded-cutout.fits> <identity.json> [<complete-parent-data-header.bin> | <parent-data-header-block-0.bin> <parent-data-header-block-1.bin>] | --selftest");
                return 2;
            }
            var result = Reduce(args[0], args[1], args.Length >= 3 ? args[2] : null, args.Length == 4 ? args[3] : null);
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static object Reduce(string path, string identityPath, string? parentHeaderPath, string? parentHeaderPath2)
    {
        var fileInfo = new FileInfo(path);
        if (fileInfo.Length > MaxInputBytes) throw new InvalidDataException($"Input is {fileInfo.Length} bytes; cutout limit is {MaxInputBytes} bytes.");
        using var parentJson = JsonDocument.Parse(File.ReadAllText(identityPath));
        var parent = parentJson.RootElement;
        bool p9Identity = parent.TryGetProperty("schema", out var identitySchema) && identitySchema.GetString() == "truth-p0009-acquisition-lock-v1";
        string identityProductId = p9Identity ? parent.GetProperty("productId").GetString() ?? "" : parent.GetProperty("id").GetString() ?? "";
        string expectedCutoutHash = p9Identity ? parent.GetProperty("cutout").GetProperty("acceptedSha256").GetString() ?? "" : "";
        string actualHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        FitsHeader? nativeParentHeader = parentHeaderPath is null ? null : FitsReader.ReadStandaloneHeader(parentHeaderPath, parentHeaderPath2);
        if (identityProductId != "ADP.2021-07-16T10:20:56.339") throw new InvalidDataException("Identity record does not name frozen P-0006 native product.");
        if (p9Identity)
        {
            if (parentHeaderPath is null) throw new InvalidDataException("P-0009 identity requires preserved native parent DATA header bytes.");
            if (actualHash != expectedCutoutHash) throw new InvalidDataException("Cutout SHA-256 differs from the P-0009 acquisition lock.");
            var parentShape = parent.GetProperty("dataShapeXYZ").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            var cutoutShape = parent.GetProperty("cutout").GetProperty("shapeXYZ").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            if (parent.GetProperty("target").GetString() != "NGC0628-P1" || parent.GetProperty("instrument").GetString() != "MUSE" ||
                parent.GetProperty("sourceFilename").GetString() != "NGC0628_PHANGS_DATACUBE_native.fits" ||
                parent.GetProperty("sourceUrl").GetString() != "https://www.canfar.net/storage/vault/file/phangs/RELEASES/PHANGS-MUSE/DR1.0/DATACUBES/NGC0628_PHANGS_DATACUBE_native.fits" ||
                parent.GetProperty("parentBytes").GetInt64() != 68155401600L ||
                parent.GetProperty("spectralFrame").GetString() != "BARYCENT" ||
                !parentShape.SequenceEqual(new[] { 1412, 1426, 3761 }) || !cutoutShape.SequenceEqual(new[] { 35, 35, 57 }) ||
                parent.GetProperty("dataUnit").GetString() != "10**(-20)angstrom**(-1).cm**(-2).erg.s**(-1)" ||
                parent.GetProperty("statUnit").GetString() != "10**(-40)angstrom**(-2).cm**(-4).erg**(2).s**(-2)" ||
                parent.GetProperty("spectralStepAngstrom").GetDouble() != 1.25 || parent.GetProperty("spatialStepArcsec").GetDouble() != 0.2)
                throw new InvalidDataException("P-0009 acquisition lock does not match the P-0006 target/instrument/frame/shape.");
            VerifyLockedHeaderBlocks(parent, parentHeaderPath, parentHeaderPath2);
        }
        else if (parent.GetProperty("originalFile").GetString() != "NGC0628_PHANGS_DATACUBE_native.fits" ||
                 !parent.GetProperty("dataShapeXYZ").EnumerateArray().Select(e => e.GetInt32()).SequenceEqual(new[] { 1412, 1426, 3761 }) ||
                 parent.GetProperty("spectralFrame").GetString() != "BARYCENT" || parent.GetProperty("spectralStepAngstrom").GetDouble() != 1.25 ||
                 parent.GetProperty("spatialStepArcsec").GetDouble() != 0.2 || parent.GetProperty("dataUnit").GetString() != "1e-20 erg s^-1 cm^-2 Angstrom^-1" ||
                 parent.GetProperty("statUnit").GetString() != "1e-40 erg^2 s^-2 cm^-4 Angstrom^-2")
            throw new InvalidDataException("Parent metadata do not match frozen P-0006 native product facts.");
        using var stream = File.OpenRead(path);
        var hdus = FitsReader.ReadImageHdus(stream);
        var data = hdus.SingleOrDefault(h => h.Header.GetString("EXTNAME") == "DATA")
                   ?? throw new InvalidDataException("Missing DATA image extension.");
        var stat = hdus.SingleOrDefault(h => h.Header.GetString("EXTNAME") == "STAT")
                   ?? throw new InvalidDataException("Missing STAT image extension.");
        var dq = hdus.SingleOrDefault(h => h.Header.GetString("EXTNAME") == "DQ")
                 ?? throw new InvalidDataException("Missing DQ image extension.");
        if (!data.Header.GetString("CTYPE1").Equals("RA---TAN", StringComparison.OrdinalIgnoreCase) ||
            !data.Header.GetString("CTYPE2").Equals("DEC--TAN", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected RA---TAN / DEC--TAN celestial axes.");
        if (!data.Header.GetString("CTYPE3").Equals("AWAV", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected AWAV spectral axis.");
        if (data.Header.GetString("CUNIT1") != "deg" || data.Header.GetString("CUNIT2") != "deg") throw new InvalidDataException("Expected celestial WCS in degrees.");
        var productHeader = hdus.FirstOrDefault()?.PrimaryHeader;
        string specSys = FirstNonEmpty(data.Header.GetString("SPECSYS"), productHeader?.GetString("SPECSYS") ?? "");
        if (!specSys.Equals("BARYCENT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected barycentric spectral coordinates.");
        if (!string.IsNullOrEmpty(productHeader?.GetString("SPECSYS")) && productHeader.GetString("SPECSYS") != "BARYCENT") throw new InvalidDataException("Conflicting primary spectral frame.");
        string frame = FirstNonEmpty(data.Header.GetString("RADESYS"), productHeader?.GetString("RADESYS") ?? "");
        double equinox = data.Header.GetDouble("EQUINOX", productHeader?.GetDouble("EQUINOX") ?? double.NaN);
        double primaryEquinox = productHeader?.GetDouble("EQUINOX", double.NaN) ?? double.NaN;
        if ((!string.IsNullOrEmpty(data.Header.GetString("EQUINOX")) && !double.IsFinite(data.Header.GetDouble("EQUINOX"))) || !frame.Equals("FK5", StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(productHeader?.GetString("RADESYS")) && productHeader.GetString("RADESYS") != "FK5") || !double.IsFinite(equinox) || Math.Abs(equinox - 2000) > 1e-8 ||
            (!string.IsNullOrEmpty(productHeader?.GetString("EQUINOX")) && (!double.IsFinite(primaryEquinox) || Math.Abs(primaryEquinox - 2000) > 1e-8)))
            throw new InvalidDataException("Expected FK5/J2000 equatorial WCS.");
        if (data.Naxis != 3 || !data.SameShape(stat) || !data.SameShape(dq))
            throw new InvalidDataException("DATA, STAT, DQ must have identical 3-D shapes.");
        if (data.Header.GetString("BUNIT") != "10**(-20)angstrom**(-1).cm**(-2).erg.s**(-1)")
            throw new InvalidDataException($"Unexpected or missing BUNIT: '{data.Header.GetString("BUNIT")}'.");
        if (stat.Header.GetString("BUNIT") != "10**(-40)angstrom**(-2).cm**(-4).erg**(2).s**(-2)")
            throw new InvalidDataException("Cutout STAT unit is missing or incompatible.");
        VerifyWcs(data.Header, stat.Header); VerifyWcs(data.Header, dq.Header);
        if (!p9Identity && FirstNonEmpty(data.Header.GetString("ORIGFILE"), productHeader?.GetString("ORIGFILE") ?? "") != "NGC0628_PHANGS_DATACUBE_native.fits")
            throw new InvalidDataException("Cutout ORIGFILE does not identify the frozen native parent cube.");
        if (!p9Identity && !string.IsNullOrEmpty(productHeader?.GetString("ORIGFILE")) && productHeader.GetString("ORIGFILE") != "NGC0628_PHANGS_DATACUBE_native.fits") throw new InvalidDataException("Conflicting primary original filename.");
        if (!p9Identity && (productHeader?.GetString("OBJECT") != "NGC0628-P1" || productHeader.GetString("INSTRUME") != "MUSE"))
            throw new InvalidDataException("Cutout primary target or instrument does not identify the frozen parent.");
        if (p9Identity && (productHeader?.GetString("OBJECT") != parent.GetProperty("cutout").GetProperty("identityHeader").GetProperty("OBJECT").GetString() ||
            productHeader!.GetString("INSTRUME") != parent.GetProperty("cutout").GetProperty("identityHeader").GetProperty("INSTRUME").GetString() ||
            specSys != parent.GetProperty("cutout").GetProperty("identityHeader").GetProperty("SPECSYS").GetString()))
            throw new InvalidDataException("CADC primary OBJECT/INSTRUME do not match the P-0006 target/instrument.");

        int nx = data.Dimensions[0], ny = data.Dimensions[1], nw = data.Dimensions[2];
        if (nx <= 0 || ny <= 0 || nw < 57 || (long)nx * ny > 1_000_000) throw new InvalidDataException("Unsafe dimensions or expected 57-channel extraction not found.");
        var wcs = new TanWcs(data.Header);
        int parentXOffset = 0, parentYOffset = 0;
        if (nativeParentHeader is not null)
        {
            if (nativeParentHeader.GetInt("NAXIS1") != 1412 || nativeParentHeader.GetInt("NAXIS2") != 1426 || nativeParentHeader.GetInt("NAXIS3") != 3761 ||
                nativeParentHeader.GetString("BUNIT") != data.Header.GetString("BUNIT") || nativeParentHeader.GetString("CTYPE1") != data.Header.GetString("CTYPE1") ||
                nativeParentHeader.GetString("CTYPE2") != data.Header.GetString("CTYPE2") || nativeParentHeader.GetString("CTYPE3").Trim() != "AWAV" ||
                Math.Abs(nativeParentHeader.GetDouble("CRVAL1") - data.Header.GetDouble("CRVAL1")) > 1e-10 ||
                Math.Abs(nativeParentHeader.GetDouble("CRVAL2") - data.Header.GetDouble("CRVAL2")) > 1e-10 ||
                Math.Abs(nativeParentHeader.GetDouble("CD1_1") - data.Header.GetDouble("CD1_1")) > 1e-14 ||
                Math.Abs(nativeParentHeader.GetDouble("CD1_2") - data.Header.GetDouble("CD1_2")) > 1e-14 ||
                Math.Abs(nativeParentHeader.GetDouble("CD2_1") - data.Header.GetDouble("CD2_1")) > 1e-14 ||
                Math.Abs(nativeParentHeader.GetDouble("CD2_2") - data.Header.GetDouble("CD2_2")) > 1e-14)
                throw new InvalidDataException("Cutout WCS, units, or shape do not match the preserved native parent DATA header.");
            parentXOffset = (int)Math.Round(nativeParentHeader.GetDouble("CRPIX1") - data.Header.GetDouble("CRPIX1"));
            parentYOffset = (int)Math.Round(nativeParentHeader.GetDouble("CRPIX2") - data.Header.GetDouble("CRPIX2"));
            if (Math.Abs(nativeParentHeader.GetDouble("CRPIX1") - data.Header.GetDouble("CRPIX1") - parentXOffset) > 1e-6 ||
                Math.Abs(nativeParentHeader.GetDouble("CRPIX2") - data.Header.GetDouble("CRPIX2") - parentYOffset) > 1e-6)
                throw new InvalidDataException("Cutout spatial reference-pixel offsets are not integer native pixels.");
        }
        double scaleX = Math.Sqrt(data.Header.GetDouble("CD1_1") * data.Header.GetDouble("CD1_1") + data.Header.GetDouble("CD2_1") * data.Header.GetDouble("CD2_1")) * 3600;
        double scaleY = Math.Sqrt(data.Header.GetDouble("CD1_2") * data.Header.GetDouble("CD1_2") + data.Header.GetDouble("CD2_2") * data.Header.GetDouble("CD2_2")) * 3600;
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY)) throw new InvalidDataException("Missing or invalid cutout celestial scale matrix.");
        double parentSpatialStep = p9Identity ? parent.GetProperty("spatialStepArcsec").GetDouble() : parent.GetProperty("spatialStepArcsec").GetDouble();
        if (Math.Abs(scaleX - parentSpatialStep) > 1e-6 || Math.Abs(scaleY - parentSpatialStep) > 1e-6)
            throw new InvalidDataException("Cutout spatial scale differs from parent metadata.");
        for (int x = 1; x <= nx; x++)
            if (wcs.WithinRadius(x, 1, CenterRaDeg, CenterDecDeg, RadiusArcsec) || wcs.WithinRadius(x, ny, CenterRaDeg, CenterDecDeg, RadiusArcsec))
                throw new InvalidDataException("Extraction rectangle clips the 3 arcsec aperture.");
        for (int y = 1; y <= ny; y++)
            if (wcs.WithinRadius(1, y, CenterRaDeg, CenterDecDeg, RadiusArcsec) || wcs.WithinRadius(nx, y, CenterRaDeg, CenterDecDeg, RadiusArcsec))
                throw new InvalidDataException("Extraction rectangle clips the 3 arcsec aperture.");
        var sums = new double[nw];
        var variances = new double[nw];
        var geometric = new int[nw]; var rejectedDq = new int[nw]; var rejectedFlux = new int[nw]; var rejectedVariance = new int[nw]; var counts = new int[nw];
        var wave = new double[nw];
        var aperturePixels = new bool[checked(nx * ny)];
        var parentCoordinates = new List<int[]>();
        for (int x = 0; x < nx; x++)
        for (int y = 0; y < ny; y++)
        {
            if (!wcs.WithinRadius(x + 1, y + 1, CenterRaDeg, CenterDecDeg, RadiusArcsec)) continue;
            aperturePixels[y * nx + x] = true;
            parentCoordinates.Add(new[] { x + parentXOffset, y + parentYOffset });
        }
        parentCoordinates.Sort((a, b) => a[0] != b[0] ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]));
        string apertureDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parentCoordinates))).ToLowerInvariant();
        double waveRef = data.Header.GetDouble("CRVAL3");
        double pixelRef = data.Header.GetDouble("CRPIX3");
        double waveStep = data.Header.GetDouble("CD3_3", data.Header.GetDouble("CDELT3", double.NaN));
        if (!double.IsFinite(waveStep) || Math.Abs(waveStep - 1.25) > 1e-8) throw new InvalidDataException("Expected AWAV sampling of 1.25 Angstrom/channel.");
        string waveUnit = data.Header.GetString("CUNIT3");
        if (p9Identity && waveUnit != parent.GetProperty("spectralUnit").GetString()) throw new InvalidDataException("Cutout wavelength unit differs from acquisition lock.");
        double toAngstrom = waveUnit.Equals("Angstrom", StringComparison.OrdinalIgnoreCase) || waveUnit.Equals("Ang", StringComparison.OrdinalIgnoreCase)
            ? 1.0
            : waveUnit.Equals("nm", StringComparison.OrdinalIgnoreCase) ? 10.0
            : throw new InvalidDataException($"Unsupported wavelength unit '{waveUnit}'. Expected Angstrom or nm.");

        using var dataStream = File.OpenRead(path);
        using var statStream = File.OpenRead(path);
        using var dqStream = File.OpenRead(path);
        int selectedCount = 0;
        for (int z = 0; z < nw; z++)
        {
            wave[z] = (waveRef + ((z + 1) - pixelRef) * waveStep) * toAngstrom;
            if (wave[z] < WaveMinAngstrom - EdgeToleranceAngstrom || wave[z] > WaveMaxAngstrom + EdgeToleranceAngstrom) continue;
            double expectedWave = WaveMinAngstrom + selectedCount++ * 1.25;
            if (Math.Abs(wave[z] - expectedWave) > EdgeToleranceAngstrom) throw new InvalidDataException($"Missing, duplicated, or shifted wavelength center at channel {z + 1}.");
            double[] dataPlane = data.ReadPlane(dataStream, z), statPlane = stat.ReadPlane(statStream, z), dqPlane = dq.ReadPlane(dqStream, z);
            for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
            {
                if (!aperturePixels[y * nx + x]) continue;
                int p = y * nx + x;
                geometric[z]++;
                double f = dataPlane[p], variance = statPlane[p];
                if (dqPlane[p] != 0) { rejectedDq[z]++; continue; }
                if (!double.IsFinite(f)) { rejectedFlux[z]++; continue; }
                if (!double.IsFinite(variance) || variance <= 0) { rejectedVariance[z]++; continue; }
                sums[z] += f;
                variances[z] += variance;
                counts[z]++;
            }
        }

        if (selectedCount != 57) throw new InvalidDataException("Expected exactly 57 registered spectral channels.");
        var channels = new List<object>();
        for (int z = 0; z < nw; z++)
        {
            if (wave[z] < WaveMinAngstrom - EdgeToleranceAngstrom || wave[z] > WaveMaxAngstrom + EdgeToleranceAngstrom) continue;
            channels.Add(new
            {
                channel = z + 1,
                wavelengthAngstromAir = wave[z],
                geometricPixels = geometric[z],
                rejectedDq = rejectedDq[z],
                rejectedNonfiniteFlux = rejectedFlux[z],
                rejectedInvalidVariance = rejectedVariance[z],
                acceptedPixels = counts[z],
                summedData = counts[z] == 0 ? (double?)null : sums[z],
                summedVariance = counts[z] == 0 ? (double?)null : variances[z],
                diagonalSigma = counts[z] == 0 ? (double?)null : Math.Sqrt(variances[z]),
                status = counts[z] == 0 ? "empty" : "ok"
            });
            if (geometric[z] == 0 || geometric[z] != rejectedDq[z] + rejectedFlux[z] + rejectedVariance[z] + counts[z])
                throw new InvalidDataException($"Invalid aperture support or count partition at channel {z + 1}.");
        }
        return new
        {
            inputName = Path.GetFileName(path),
            bytes = fileInfo.Length,
            sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),
            parentProductId = identityProductId,
            parentApertureCoordinatesSha256 = apertureDigest,
            hduShapeXYZ = data.Dimensions,
            acquisitionLock = p9Identity ? new
            {
                lockName = Path.GetFileName(identityPath),
                sourceUrl = parent.GetProperty("sourceUrl").GetString(),
                sourceFilename = parent.GetProperty("sourceFilename").GetString(),
                expectedCutoutSha256 = expectedCutoutHash,
                parentHeaderBlockSha256 = parent.GetProperty("parentDataHeaderBlocks").EnumerateArray().Select(e => e.GetProperty("sha256").GetString()).ToArray(),
                wholeParentByteIdentityWithEso = false
            } : null,
            aperture = new { frame = "FK5/J2000 sky coordinates as encoded by TAN WCS", raDeg = CenterRaDeg, decDeg = CenterDecDeg, radiusArcsec = RadiusArcsec },
            wavelength = new { axis = "AWAV", unit = "Angstrom", minInclusive = WaveMinAngstrom, maxInclusive = WaveMaxAngstrom },
            checks = new { boundedCompleteFitsParsed = true, parentIdentityAndShapeValidated = true, parentHeaderBlocksHashValidated = p9Identity, extensionsSynchronized = true, unitsAndScaleValidated = true, apertureUnclipped = true, all57ChannelsAndCountPartitionsValidated = true, acquisitionOutcome = p9Identity ? "matched acquisition lock cutout SHA-256, source identity and parent header block hashes" : "not assessed by reducer", independentReductionOutcome = "pending external comparison" },
            wholeParentByteIdentityWithEso = false,
            selection = "mutually exclusive rejection order: DQ!=0, nonfinite DATA, nonfinite/nonpositive STAT; circular sky radius; no pixel-area weighting",
            uncertainty = "diagonal only: sqrt(sum(STAT)); covariance ignored",
            channels
        };
    }

    private static void SelfTest()
    {
        string path = Path.Combine(Path.GetTempPath(), $"native-cutout-{Guid.NewGuid():N}.fits");
        try
        {
            SyntheticFits.Write(path);
            using var stream = File.OpenRead(path);
            var hdus = FitsReader.ReadImageHdus(stream);
            var d = hdus.Single(h => h.Header.GetString("EXTNAME") == "DATA");
            var s = hdus.Single(h => h.Header.GetString("EXTNAME") == "STAT");
            var q = hdus.Single(h => h.Header.GetString("EXTNAME") == "DQ");
            if (!d.SameShape(s) || !d.SameShape(q) || d.Dimensions[0] != 35 || d.Dimensions[1] != 35 || d.Dimensions[2] != 57) throw new Exception("FITS HDU shape check failed.");
            var wcs = new TanWcs(d.Header);
            if (!wcs.WithinRadius(18, 18, CenterRaDeg, CenterDecDeg, RadiusArcsec)) throw new Exception("TAN center should be included.");
            if (wcs.WithinRadius(100, 100, CenterRaDeg, CenterDecDeg, RadiusArcsec)) throw new Exception("Distant pixel should be excluded.");
            double[] dp = d.ReadPlane(stream, 0), sp = s.ReadPlane(stream, 0), qp = q.ReadPlane(stream, 0);
            if (Math.Abs(dp[0] - 1) > 1e-6 || Math.Abs(sp[0] - 4) > 1e-6 || qp[0] != 0) throw new Exception("FITS big-endian/scaling check failed.");
            stream.Dispose();
            string parentPath = path + ".parent.json";
            File.WriteAllText(parentPath, "{\"id\":\"ADP.2021-07-16T10:20:56.339\",\"originalFile\":\"NGC0628_PHANGS_DATACUBE_native.fits\",\"dataShapeXYZ\":[1412,1426,3761],\"spectralFrame\":\"BARYCENT\",\"spectralStepAngstrom\":1.25,\"spatialStepArcsec\":0.2,\"dataUnit\":\"1e-20 erg s^-1 cm^-2 Angstrom^-1\",\"statUnit\":\"1e-40 erg^2 s^-2 cm^-4 Angstrom^-2\"}");
            using var json = System.Text.Json.JsonDocument.Parse(JsonSerializer.Serialize(Reduce(path, parentPath, null, null)));
            var channels = json.RootElement.GetProperty("channels"); var first = channels[0];
            int geometric = first.GetProperty("geometricPixels").GetInt32();
            if (channels.GetArrayLength() != 57 || geometric <= 2 || first.GetProperty("rejectedDq").GetInt32() != 1 ||
                first.GetProperty("rejectedInvalidVariance").GetInt32() != 1 || first.GetProperty("acceptedPixels").GetInt32() != geometric - 2 ||
                Math.Abs(first.GetProperty("summedData").GetDouble() - (geometric - 2)) > 1e-9)
                throw new Exception("Reducer counts/sum self-check failed.");
            void ExpectFailure(string reason)
            {
                try { Reduce(path, parentPath, null, null); }
                catch (InvalidDataException) { return; }
                throw new Exception($"Expected rejection: {reason}");
            }
            SyntheticFits.Write(path, padded: true);
            using (var padded = JsonDocument.Parse(JsonSerializer.Serialize(Reduce(path, parentPath, null, null))))
                if (padded.RootElement.GetProperty("channels").GetArrayLength() != 57 || padded.RootElement.GetProperty("channels")[0].GetProperty("channel").GetInt32() != 2)
                    throw new Exception("Padded spectral selection failed.");
            foreach (string ext in new[] { "STAT", "DQ" }) { SyntheticFits.Write(path, shiftedExtension: ext); ExpectFailure($"shifted {ext} WCS"); }
            SyntheticFits.Write(path, badEquinox: true); ExpectFailure("conflicting equinox");
            SyntheticFits.Write(path, badStatUnit: true); ExpectFailure("STAT unit");
            SyntheticFits.Write(path);
            using (var truncated = new FileStream(path, FileMode.Open, FileAccess.Write)) truncated.SetLength(truncated.Length - 1);
            ExpectFailure("truncated terminal padding");
        }
        finally { if (File.Exists(path)) File.Delete(path); if (File.Exists(path + ".parent.json")) File.Delete(path + ".parent.json"); }
    }
}

internal sealed class TanWcs
{
    private readonly double _ra0, _dec0, _crpix1, _crpix2;
    private readonly double _a, _b, _c, _d;
    public TanWcs(FitsHeader h)
    {
        _ra0 = h.GetDouble("CRVAL1") * Math.PI / 180;
        _dec0 = h.GetDouble("CRVAL2") * Math.PI / 180;
        _crpix1 = h.GetDouble("CRPIX1"); _crpix2 = h.GetDouble("CRPIX2");
        _a = h.GetDouble("CD1_1", h.GetDouble("CDELT1", double.NaN));
        _b = h.GetDouble("CD1_2", 0);
        _c = h.GetDouble("CD2_1", 0);
        _d = h.GetDouble("CD2_2", h.GetDouble("CDELT2", double.NaN));
        if (!double.IsFinite(_a) || !double.IsFinite(_d)) throw new InvalidDataException("Missing celestial CD or CDELT matrix.");
        if (_a == 0 && _b == 0 || _c == 0 && _d == 0) throw new InvalidDataException("Singular celestial WCS matrix.");
    }

    public bool WithinRadius(double xFits, double yFits, double raDeg, double decDeg, double radiusArcsec)
    {
        double dx = xFits - _crpix1, dy = yFits - _crpix2;
        double xiDeg = _a * dx + _b * dy, etaDeg = _c * dx + _d * dy;
        double xi = xiDeg * Math.PI / 180, eta = etaDeg * Math.PI / 180;
        double rho = Math.Sqrt(xi * xi + eta * eta);
        double ra = _ra0, dec = _dec0;
        if (rho > 0)
        {
            double cc = Math.Atan(rho);
            dec = Math.Asin(Math.Cos(cc) * Math.Sin(_dec0) + eta * Math.Sin(cc) * Math.Cos(_dec0) / rho);
            ra = _ra0 + Math.Atan2(xi * Math.Sin(cc), rho * Math.Cos(_dec0) * Math.Cos(cc) - eta * Math.Sin(_dec0) * Math.Sin(cc));
        }
        double targetRa = raDeg * Math.PI / 180, targetDec = decDeg * Math.PI / 180;
        double cos = Math.Sin(targetDec) * Math.Sin(dec) + Math.Cos(targetDec) * Math.Cos(dec) * Math.Cos(targetRa - ra);
        double sep = Math.Acos(Math.Clamp(cos, -1, 1)) * (180 / Math.PI) * 3600;
        return sep <= radiusArcsec;
    }
}

internal sealed class FitsHeader
{
    private readonly Dictionary<string, string> _values;
    public FitsHeader(Dictionary<string, string> values) => _values = values;
    public string GetString(string key) => _values.TryGetValue(key, out string? v) ? v.Trim().Trim('\'').Trim() : "";
    public double GetDouble(string key, double fallback = double.NaN) =>
        _values.TryGetValue(key, out string? v) && double.TryParse(v.Replace('D', 'E'), NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ? result : fallback;
    public int GetInt(string key, int fallback = 0) => _values.TryGetValue(key, out string? v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : fallback;
}

internal sealed class FitsImage
{
    public FitsHeader Header { get; }
    public FitsHeader? PrimaryHeader { get; }
    public int[] Dimensions { get; }
    public int Naxis => Dimensions.Length;
    public long DataOffset { get; }
    public int Bitpix { get; }
    private readonly double _scale, _zero;
    public FitsImage(FitsHeader header, int[] dimensions, long offset, int bitpix, double scale, double zero, FitsHeader? primaryHeader) { Header = header; Dimensions = dimensions; DataOffset = offset; Bitpix = bitpix; _scale = scale; _zero = zero; PrimaryHeader = primaryHeader; }
    public bool SameShape(FitsImage other) => Dimensions.SequenceEqual(other.Dimensions);
    public double[] ReadPlane(Stream stream, int z)
    {
        int nx = Dimensions[0], ny = Dimensions[1], bytes = Math.Abs(Bitpix) / 8;
        if (Dimensions.Length != 3 || z < 0 || z >= Dimensions[2]) throw new ArgumentOutOfRangeException(nameof(z));
        stream.Seek(DataOffset + (long)z * nx * ny * bytes, SeekOrigin.Begin);
        var plane = new double[checked(nx * ny)]; byte[] buf = new byte[bytes];
        for (int i = 0; i < plane.Length; i++)
        {
            int at = 0; while (at < buf.Length) { int n = stream.Read(buf, at, buf.Length-at); if (n == 0) throw new EndOfStreamException("Truncated FITS image plane."); at += n; }
            double raw = Bitpix switch
            {
                8 => buf[0], 16 => BinaryPrimitives.ReadInt16BigEndian(buf), 32 => BinaryPrimitives.ReadInt32BigEndian(buf),
                64 => BinaryPrimitives.ReadInt64BigEndian(buf), -32 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(buf)),
                -64 => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(buf)), _ => throw new InvalidDataException("Unsupported BITPIX.")
            };
            plane[i] = raw * _scale + _zero;
        }
        return plane;
    }
}

internal static class FitsReader
{
    private const int Block = 2880;
    public static FitsHeader ReadStandaloneHeader(string path0, string? path1)
    {
        using var secondPath = new MemoryStream();
        secondPath.Write(File.ReadAllBytes(path0));
        if (!string.IsNullOrWhiteSpace(path1)) secondPath.Write(File.ReadAllBytes(path1));
        secondPath.Position = 0;
        return new FitsHeader(ReadHeader(secondPath));
    }
    public static List<FitsImage> ReadImageHdus(Stream stream)
    {
        var result = new List<FitsImage>();
        FitsHeader? primaryHeader = null;
        while (stream.Position < stream.Length)
        {
            var cards = ReadHeader(stream);
            var header = new FitsHeader(cards);
            if (primaryHeader is null) primaryHeader = header;
            int bitpix = header.GetInt("BITPIX"), naxis = header.GetInt("NAXIS");
            if (naxis < 0 || naxis > 9) throw new InvalidDataException("Invalid NAXIS.");
            var dims = Enumerable.Range(1, naxis).Select(i => header.GetInt($"NAXIS{i}")).ToArray();
            if (dims.Any(d => d <= 0)) throw new InvalidDataException("Invalid or unsafe FITS image axis length.");
            long elements = naxis == 0 ? 0 : dims.Aggregate(1L, (p, n) => checked(p * n));
            int bytesPer = Math.Abs(bitpix) / 8;
            if (bitpix is not (8 or 16 or 32 or 64 or -32 or -64) || (bitpix == 0)) throw new InvalidDataException($"Unsupported BITPIX={bitpix}.");
            long byteCount = checked(elements * bytesPer);
            if (byteCount > stream.Length - stream.Position) throw new InvalidDataException("FITS HDU payload exceeds remaining file length.");
            double bscale = header.GetDouble("BSCALE", 1), bzero = header.GetDouble("BZERO", 0);
            long dataOffset = stream.Position;
            long padding = (Block - byteCount % Block) % Block;
            if (checked(byteCount + padding) > stream.Length - stream.Position) throw new InvalidDataException("FITS HDU padding exceeds remaining file length.");
            stream.Seek(checked(byteCount + padding), SeekOrigin.Current);
            if (naxis > 0 && header.GetString("XTENSION").Equals("IMAGE", StringComparison.OrdinalIgnoreCase)) result.Add(new FitsImage(header, dims, dataOffset, bitpix, bscale, bzero, primaryHeader));
        }
        return result;
    }

    private static Dictionary<string, string> ReadHeader(Stream s)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        byte[] block = new byte[Block]; bool ended = false;
        while (!ended)
        {
            ReadExactly(s, block);
            for (int off = 0; off < Block; off += 80)
            {
                string card = System.Text.Encoding.ASCII.GetString(block, off, 80);
                string key = card[..8].Trim();
                if (key == "END") { ended = true; break; }
                if (card.Length > 10 && card[8] == '=' && key.Length > 0)
                {
                    string val = card[10..]; int slash = val.IndexOf('/'); if (slash >= 0) val = val[..slash];
                    values[key] = val.Trim();
                }
            }
        }
        return values;
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        int at = 0;
        while (at < buffer.Length) { int n = stream.Read(buffer, at, buffer.Length - at); if (n == 0) throw new EndOfStreamException($"Truncated FITS file at byte {stream.Position} of {stream.Length}."); at += n; }
    }
}

internal static class SyntheticFits
{
    public static void Write(string path, bool padded = false, string? shiftedExtension = null, bool badEquinox = false, bool badStatUnit = false)
    {
        using var fs = File.Create(path);
        WriteHdu(fs, new Dictionary<string, string> { ["SIMPLE"]="T", ["BITPIX"]="8", ["NAXIS"]="0", ["EXTEND"]="T", ["SPECSYS"]="'BARYCENT'", ["OBJECT"]="'NGC0628-P1'", ["INSTRUME"]="'MUSE'", ["ORIGFILE"]="'NGC0628_PHANGS_DATACUBE_native.fits'", ["EQUINOX"]=badEquinox ? "1950" : "2000" }, Array.Empty<double>(), 8);
        var common = new Dictionary<string, string>
        {
            ["XTENSION"]="'IMAGE   '", ["BITPIX"]="-32", ["NAXIS"]="3", ["NAXIS1"]="3", ["NAXIS2"]="3", ["NAXIS3"]="3",
            ["PCOUNT"]="0", ["GCOUNT"]="1", ["CTYPE1"]="'RA---TAN'", ["CTYPE2"]="'DEC--TAN'", ["CTYPE3"]="'AWAV'",
            ["CRVAL1"]="24.191156017145", ["CRVAL2"]="15.788996447671", ["CRVAL3"]="6550", ["CRPIX1"]="18", ["CRPIX2"]="18", ["CRPIX3"]="1",
            ["CD1_1"]="-0.000055555555555556", ["CD1_2"]="0", ["CD2_1"]="0", ["CD2_2"]="0.000055555555556", ["CD3_3"]="1.25", ["CUNIT1"]="'deg'", ["CUNIT2"]="'deg'", ["CUNIT3"]="'Angstrom'",
            ["BUNIT"]="'10**(-20)angstrom**(-1).cm**(-2).erg.s**(-1)'", ["RADESYS"]="'FK5'"
        };
        int depth = padded ? 59 : 57;
        common["NAXIS1"] = "35"; common["NAXIS2"] = "35"; common["NAXIS3"] = depth.ToString(CultureInfo.InvariantCulture);
        if (padded) common["CRVAL3"] = "6548.75";
        int centerPixel = 17 * 35 + 17;
        var data = Enumerable.Repeat(1.0, 35 * 35 * depth).ToArray();
        var stat = Enumerable.Repeat(4.0, 35 * 35 * depth).ToArray();
        var dq = new double[35 * 35 * depth]; dq[centerPixel] = 1; stat[centerPixel + 1] = 0;
        WriteImage(fs, common, "DATA", data, shiftedExtension, badStatUnit); WriteImage(fs, common, "STAT", stat, shiftedExtension, badStatUnit); WriteImage(fs, common, "DQ", dq, shiftedExtension, badStatUnit);
    }
    private static void WriteImage(Stream fs, Dictionary<string,string> common, string name, double[] values, string? shiftedExtension, bool badStatUnit)
    {
        var cards = new Dictionary<string,string>(common) { ["EXTNAME"]=$"'{name}'" };
        if (name == "STAT") cards["BUNIT"] = badStatUnit ? "'bad'" : "'10**(-40)angstrom**(-2).cm**(-4).erg**(2).s**(-2)'";
        if (name == shiftedExtension) cards["CRPIX1"] = "19";
        WriteHdu(fs, cards, values, -32);
    }
    private static void WriteHdu(Stream fs, Dictionary<string,string> cards, double[] values, int bitpix)
    {
        var lines = cards.Select(kv => Card(kv.Key, kv.Value)).Append(Card("END", ""));
        byte[] header = Pad(string.Concat(lines)); fs.Write(header);
        foreach (double value in values)
        {
            byte[] b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, BitConverter.SingleToInt32Bits((float)value)); fs.Write(b);
        }
        int pad = (int)((2880 - (values.Length * 4L) % 2880) % 2880); if (pad > 0) fs.Write(new byte[pad]);
    }
    private static string Card(string key, string value)
    {
        string raw = key == "END" ? "END" : $"{key,-8}= {value,20}";
        return raw.PadRight(80);
    }
    private static byte[] Pad(string text)
    {
        byte[] b = System.Text.Encoding.ASCII.GetBytes(text); int n = (Block - b.Length % Block) % Block;
        return b.Concat(Enumerable.Repeat((byte)' ', n)).ToArray();
    }
    private const int Block = 2880;
}
