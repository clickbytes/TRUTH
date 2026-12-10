#:property PublishAot=false
// P-0011 production geometry audit. Reads catalog identifiers, sky coordinates,
// quality flags and area; the only image values read are integer mask labels.
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

const string CatalogSha = "07362c128769bba950cff584e6ddd546008d87a455b4bcc145d773f455e355c9";
const string MaskSha = "49cecc076970bb2bcc764386c65822355769e11be4a0fb2c18841827484baace";
const double TargetRa = 24.191156017145;
const double TargetDec = 15.788996447671;
const double ApertureArcsec = 3.0;
const double GridTolerancePixel = 0.0001;

string root = Directory.GetCurrentDirectory();
string catalogPath = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetFullPath(Path.Combine(root, "sources", "checkouts", "ASAP", "results", "nebulae", "phangs-dr11.fits.gz"));
string maskPath = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.GetFullPath(Path.Combine(root, "runs", "P-0011", "ngc0628-mask.fits"));
string cubePath = args.Length > 2 ? Path.GetFullPath(args[2]) : Path.GetFullPath(Path.Combine(root, "runs", "P-0009", "offline", "cutout.fits"));
string outputPath = args.Length > 3 ? Path.GetFullPath(args[3]) : Path.GetFullPath(Path.Combine(root, "results", "P-0011", "footprint.json"));
string catalogStablePath = StablePath(catalogPath, root);
string maskStablePath = StablePath(maskPath, root);
string cubeStablePath = StablePath(cubePath, root);
string scriptPath = Path.Combine(root, "analysis", "NebulaFootprint.cs");
string scriptSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(scriptPath))).ToLowerInvariant();

if (!File.Exists(catalogPath) || !File.Exists(maskPath) || !File.Exists(cubePath))
    throw new FileNotFoundException("Required P-0011 catalog, segmentation mask, or P-0009 FITS header source is missing.");
if (!File.Exists(Path.Combine(root, "protocols", "P-0011.md")))
    throw new InvalidOperationException("Run this file-based app from the TRUTH repository root.");

CatalogData catalog = ReadCatalog(catalogPath, CatalogSha);
FitsHdu cubeDataHdu;
FitsHdu cubePrimary;
using (FileStream cubeStream = File.OpenRead(cubePath))
{
    FitsHdu[] cubeHdus = ReadHdus(cubeStream);
    cubePrimary = cubeHdus[0];
    cubeDataHdu = cubeHdus.Single(h => h.Name == "DATA");
}
if (cubeDataHdu.Int("NAXIS") != 3 || cubeDataHdu.Int("NAXIS1") != 35 || cubeDataHdu.Int("NAXIS2") != 35 || cubeDataHdu.Int("NAXIS3") != 57)
    throw new InvalidDataException("P-0009 DATA image geometry changed from the frozen 35x35x57 cutout.");
Wcs cubeWcs = Wcs.From(cubeDataHdu, cubePrimary);
if (cubeWcs.Frame != "FK5" || Math.Abs(cubeWcs.Equinox - 2000) > 1e-9)
    throw new InvalidDataException("P-0009 cube WCS is not the expected FK5 J2000 frame.");

MaskData mask = ReadMask(maskPath, MaskSha);
if (mask.Wcs.Frame != "ICRS" || mask.Width != 1412 || mask.Height != 1426 || mask.Bitpix != 32)
    throw new InvalidDataException("P-0011 mask geometry/frame differs from preregistration.");

var aperturePixels = new List<PixelWorld>();
SkyCoord targetFk5 = new(TargetRa, TargetDec);
Vec3 targetVector = SkyMath.ToVector(targetFk5);
for (int y = 1; y <= cubeDataHdu.Int("NAXIS2"); y++)
for (int x = 1; x <= cubeDataHdu.Int("NAXIS1"); x++)
{
    SkyCoord worldFk5 = cubeWcs.PixelToWorld(x, y);
    double separation = SeparationArcsec(targetVector, SkyMath.ToVector(worldFk5));
    if (separation <= ApertureArcsec)
        aperturePixels.Add(new PixelWorld(x, y, worldFk5, separation));
}
if (aperturePixels.Count != 705)
    throw new InvalidDataException($"P-0009 aperture pixel count expected 705; got {aperturePixels.Count}.");

// Derived transform notice: this implementation uses the published J2000 FK5-to-Hipparcos
// orientation matrix returned by SOFA/ERFA iauFk5hip and multiplies it by a unit position
// vector. It does not apply the spin/epoch terms. This is a derived computation, not SOFA
// software and not endorsed by SOFA. Matrix source: SOFA 2023-10-11 fk5hip.c; Mignard &
// Froeschle, A&A 354, 732-739 (2000).
SkyCoord targetIcrs = SkyMath.ToSky(ApplyFk5ToHipparcos(targetVector));
var apertureMaskCoordinates = new List<MaskPixelMap>(aperturePixels.Count);
var apertureLabelCounts = new SortedDictionary<int, int>();
int outsideMask = 0;
double minDx = double.PositiveInfinity, maxDx = double.NegativeInfinity;
double minDy = double.PositiveInfinity, maxDy = double.NegativeInfinity;
double maxAbsDx = 0, maxAbsDy = 0;
foreach (PixelWorld pixel in aperturePixels)
{
    SkyCoord worldIcrs = SkyMath.ToSky(ApplyFk5ToHipparcos(SkyMath.ToVector(pixel.WorldFk5)));
    (double maskX, double maskY) = mask.Wcs.WorldToPixel(worldIcrs);
    double nearestX = Math.Round(maskX, MidpointRounding.ToEven);
    double nearestY = Math.Round(maskY, MidpointRounding.ToEven);
    double dx = maskX - nearestX;
    double dy = maskY - nearestY;
    minDx = Math.Min(minDx, dx); maxDx = Math.Max(maxDx, dx);
    minDy = Math.Min(minDy, dy); maxDy = Math.Max(maxDy, dy);
    maxAbsDx = Math.Max(maxAbsDx, Math.Abs(dx)); maxAbsDy = Math.Max(maxAbsDy, Math.Abs(dy));
    int ix = (int)nearestX, iy = (int)nearestY;
    bool inside = ix >= 1 && ix <= mask.Width && iy >= 1 && iy <= mask.Height;
    int? label = inside ? mask.Labels[(iy - 1) * mask.Width + (ix - 1)] : null;
    if (!inside) outsideMask++;
    else apertureLabelCounts[label!.Value] = apertureLabelCounts.GetValueOrDefault(label.Value) + 1;
    apertureMaskCoordinates.Add(new MaskPixelMap(pixel.X, pixel.Y, maskX, maskY, ix, iy, dx, dy, inside, label));
}
if (apertureLabelCounts.Values.Sum() + outsideMask != aperturePixels.Count)
    throw new InvalidDataException("Aperture-to-mask label partition failed.");

double maxBasisError = MeasureBasisError(cubeWcs, mask.Wcs, aperturePixels);
bool sameSampling = maxBasisError < GridTolerancePixel;
bool registered = maxAbsDx < GridTolerancePixel && maxAbsDy < GridTolerancePixel;
bool exactGridEquivalence = sameSampling && registered;

var maskRegionAreas = mask.LabelCounts.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
HashSet<int> catalogRegionIds = catalog.Rows.Where(r => r.RegionId.HasValue).Select(r => r.RegionId!.Value).ToHashSet();
var maskUnknownIds = maskRegionAreas.Keys.Where(id => !catalogRegionIds.Contains(id)).Order().ToArray();
var catalogIdsAbsentFromMask = catalogRegionIds.Where(id => !maskRegionAreas.ContainsKey(id)).Order().ToArray();
var touchedRegions = new List<object>();
foreach (int regionId in apertureLabelCounts.Keys.Where(id => id >= 0).Order())
{
    int intersection = apertureLabelCounts[regionId];
    int regionArea = maskRegionAreas.GetValueOrDefault(regionId);
    CatalogRow? row = catalog.Rows.FirstOrDefault(r => r.RegionId == regionId);
    double? catalogArea = row is null ? null : row.RegionArea;
    touchedRegions.Add(new
    {
        regionId,
        sourceId = row?.SourceId,
        maskPixelArea = regionArea,
        catalogRegionAreaPixelsSquared = catalogArea,
        areaDifferenceMaskMinusCatalog = catalogArea.HasValue ? regionArea - catalogArea.Value : (double?)null,
        areaAgreementExact = catalogArea.HasValue ? Math.Abs(regionArea - catalogArea.Value) < 1e-9 : (bool?)null,
        apertureIntersectionPixels = intersection,
        apertureFractionInRegion = (double)intersection / aperturePixels.Count,
        regionFractionInsideAperture = regionArea == 0 ? (double?)null : (double)intersection / regionArea,
        jaccard = regionArea + aperturePixels.Count - intersection == 0 ? (double?)null : (double)intersection / (regionArea + aperturePixels.Count - intersection),
        unknownCatalogId = row is null
    });
}
bool singleRegionAllPixels = apertureLabelCounts.Count == 1 && apertureLabelCounts.First().Key >= 0 && apertureLabelCounts.First().Value == aperturePixels.Count && outsideMask == 0;
bool exactGeometricCorrespondence = exactGridEquivalence && touchedRegions.Count == 1 && singleRegionAllPixels;
string geometryStatus = exactGeometricCorrespondence
    ? "exact_single_region_same_grid_membership"
    : exactGridEquivalence
        ? "same_grid_but_no_exact_single_region_membership"
        : apertureLabelCounts.Count == 1 && apertureLabelCounts.First().Key == -1 && aperturePixels.Count == 705
            ? "transformed_grid_all_aperture_pixels_unassigned_no_region_overlap"
            : outsideMask > 0
                ? "transformed_grid_with_pixels_outside_mask"
                : "transformed_grid_partial_or_unknown_region_overlap";

var frameFk5 = EvaluateCatalogFrame(catalog.Rows, targetFk5);
var frameIcrs = EvaluateCatalogFrame(catalog.Rows, targetIcrs);
var maskLabelsInAperture = apertureLabelCounts.ToDictionary(kv => kv.Key.ToString(CultureInfo.InvariantCulture), kv => kv.Value);
var allMaskLabels = mask.LabelCounts.ToDictionary(kv => kv.Key.ToString(CultureInfo.InvariantCulture), kv => kv.Value);
var result = new
{
    schema = "truth-p0011-footprint-v1",
    protocol = "protocols/P-0011.md",
    protocolCommit = "c7b6993",
    scientificScope = "geometry_only_no_flux_values_read_or_used",
    inputs = new
    {
        catalogPath = catalogStablePath,
        catalogDecompressedSha256 = catalog.DecompressedSha256,
        catalogCompressedSha256 = catalog.CompressedSha256,
        catalogAsapCommit = "6d6c13436f10b9c886d2e9b2012d045adb5c9be1",
        catalogSourceUrl = "https://www.eso.org/qi/catalog/show/436",
        catalogReleaseDescription = "https://www.eso.org/rm/api/v1/public/releaseDescriptions/235",
        catalogFitsExtension = catalog.ExtensionName,
        catalogRowsTotal = catalog.TotalRows,
        catalogRowsNgc0628 = catalog.Rows.Count,
        catalogFitsRowBytes = catalog.RowBytes,
        catalogTypedUnits = new { coordinates = "deg", regionArea = "pix**2", flags = "dimensionless" },
        maskPath = maskStablePath,
        maskSha256 = mask.Sha256,
        maskRelease = "PHANGS-MUSE DR1.1 ESO ancillary segmentation mask",
        maskProductId = "ADP.2025-05-14T09:12:30.214",
        maskUrl = "https://dataportal.eso.org/dataPortal/file/ADP.2025-05-14T09:12:30.214",
        maskDataLink = "https://archive.eso.org/datalink/links?ID=ivo://eso.org/ID?ADP.2025-05-14T09:12:30.214",
        maskRetrievedUtc = "2026-12-10T21:35:10Z",
        maskContentLengthBytes = mask.FileBytes,
        maskFitsHeader = new { mask.Width, mask.Height, mask.Bitpix, mask.Wcs.Crpix1, mask.Wcs.Crpix2, mask.Wcs.Crval1, mask.Wcs.Crval2, frame = mask.Wcs.Frame, cdDegPerPixel = new[] { new[] { mask.Wcs.Cd[0, 0], mask.Wcs.Cd[0, 1] }, new[] { mask.Wcs.Cd[1, 0], mask.Wcs.Cd[1, 1] } } },
        maskUnassignedValue = -1,
        zeroIsValidRegionId = true,
        cubePath = cubeStablePath,
        cubeFrame = cubeWcs.Frame,
        cubeEquinox = cubeWcs.Equinox,
        cubeCelestialHeader = new { cubeWcs.Crpix1, cubeWcs.Crpix2, cubeWcs.Crval1, cubeWcs.Crval2, cdDegPerPixel = new[] { new[] { cubeWcs.Cd[0, 0], cubeWcs.Cd[0, 1] }, new[] { cubeWcs.Cd[1, 0], cubeWcs.Cd[1, 1] } } },
        centroidConvention = "H-alpha-intensity-weighted J2000 center, per ESO release description 235"
    },
    aperture = new
    {
        frame = "FK5 J2000",
        center = new { raDeg = TargetRa, decDeg = TargetDec },
        radiusArcsec = ApertureArcsec,
        inclusiveBoundary = true,
        cubeCutoutPixels = "35x35",
        selectedPixelCenters = aperturePixels.Count,
        maskFrameTransform = "SOFA iauFk5hip J2000 orientation matrix applied to FK5 unit vectors; Hipparcos/ICRS realization",
        maskFrameTransformSource = "https://docs.rs/crate/rsofa/latest/source/extern/src/fk5hip.c",
        fk5ToIcrsRotation = new double[][]
        {
            [0.99999999999999289, 1.1102233509835495e-7, 4.4118039635273011e-8],
            [-1.1102233084981164e-7, 0.99999999999998923, -9.6477924985310892e-8],
            [-4.4118050326662195e-8, 9.6477920096283677e-8, 0.99999999999999434]
        }
    },
    catalogCenters = new
    {
        rowsInGalaxy = catalog.Rows.Count,
        nonfiniteOrMissingCoordinates = catalog.NonfiniteCoordinates.Select(r => new { r.SourceId, r.RegionId }).ToArray(),
        fk5J2000 = frameFk5,
        icrsSensitivity = frameIcrs
    },
    grid = new
    {
        maskWidth = mask.Width,
        maskHeight = mask.Height,
        sameSampling,
        basisMaxPixelError = maxBasisError,
        maxAbsFractionalDxPixel = maxAbsDx,
        maxAbsFractionalDyPixel = maxAbsDy,
        minFractionalDxPixel = minDx,
        maxFractionalDxPixel = maxDx,
        minFractionalDyPixel = minDy,
        maxFractionalDyPixel = maxDy,
        strictRegistrationTolerancePixel = GridTolerancePixel,
        registeredWithinTolerance = registered,
        exactGridEquivalence,
        mappingMethod = exactGridEquivalence ? "direct same-grid pixel indexing" : "transform each cube pixel center FK5->ICRS->mask TAN WCS, then nearest mask pixel",
        outsideMaskPixels = outsideMask,
        partitionValid = apertureLabelCounts.Values.Sum() + outsideMask == aperturePixels.Count
    },
    maskCounts = new
    {
        allImageLabels = allMaskLabels,
        apertureLabels = maskLabelsInAperture,
        foregroundAssignedRegionPixels = apertureLabelCounts.Where(kv => kv.Key >= 0).Sum(kv => kv.Value),
        backgroundUnassignedPixels = apertureLabelCounts.GetValueOrDefault(-1),
        otherNegativeLabelPixels = apertureLabelCounts.Where(kv => kv.Key < -1).Sum(kv => kv.Value),
        unknownMaskRegionIds = maskUnknownIds.Select(id => new { regionId = id, maskPixels = maskRegionAreas[id] }).ToArray(),
        catalogIdsAbsentFromMask = catalogIdsAbsentFromMask,
        touchedRegions
    },
    decision = new
    {
        exactGeometricCorrespondence,
        status = geometryStatus,
        note = "Neither catalog frame interpretation places a center within the aperture; the 705 mapped aperture pixels have label -1 (unassigned). Geometry does not establish photometric comparability."
    },
    audit = new
    {
        catalogTypedColumnsRead = new[] { "SOURCE_ID", "GAL_NAME", "REGION_ID", "RAJ2000", "DECJ2000", "FLAG_EDGE", "FLAG_STAR", "REGION_AREA" },
        catalogFluxColumnsRead = false,
        cubePixelDataRead = false,
        maskPixelDataReadAs = "int32 region labels only",
        scriptPath = "analysis/NebulaFootprint.cs",
        scriptSha256,
        runtime = Environment.Version.ToString(),
        reproduceCommand = "rtk dotnet run analysis/NebulaFootprint.cs -- sources/checkouts/ASAP/results/nebulae/phangs-dr11.fits.gz runs/P-0011/ngc0628-mask.fits runs/P-0009/offline/cutout.fits results/P-0011/footprint.json",
        generatedUtc = DateTimeOffset.UtcNow
    }
};

Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
string json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
await File.WriteAllTextAsync(outputPath, json + "\n", new UTF8Encoding(false));
Console.WriteLine($"Wrote {outputPath}; selected {aperturePixels.Count} aperture pixels; exact grid={exactGridEquivalence}; catalog NGC 628 rows={catalog.Rows.Count}.");

static string StablePath(string path, string root)
{
    string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
    return relative.StartsWith("../", StringComparison.Ordinal) ? Path.GetFileName(path) : relative;
}

static CatalogData ReadCatalog(string path, string expectedSha)
{
    byte[] compressed = File.ReadAllBytes(path);
    string compressedHash = Convert.ToHexString(SHA256.HashData(compressed)).ToLowerInvariant();
    using var gz = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
    using var decompressed = new MemoryStream();
    gz.CopyTo(decompressed);
    byte[] bytes = decompressed.ToArray();
    string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    if (hash != expectedSha) throw new InvalidDataException($"Decompressed ASAP catalog hash mismatch: {hash}");
    using var stream = new MemoryStream(bytes, writable: false);
    FitsHdu primary = ReadHdu(stream);
    SkipHduData(stream, primary);
    FitsHdu table = ReadHdu(stream);
    if (table.String("XTENSION").Trim() != "BINTABLE" || table.Int("NAXIS1") != 603 || table.Int("NAXIS2") != 31399)
        throw new InvalidDataException("Pinned catalog BINTABLE layout changed.");
    int nfields = table.Int("TFIELDS");
    var fields = new Dictionary<string, (int Offset, int Width, char Code)>(StringComparer.OrdinalIgnoreCase);
    int offset = 0;
    for (int i = 1; i <= nfields; i++)
    {
        string name = table.String($"TTYPE{i}").Trim();
        string form = table.String($"TFORM{i}").Trim().Trim('\'');
        (int width, char code) = ParseTform(form);
        fields[name] = (offset, width, code);
        offset += width;
    }
    if (offset != 603) throw new InvalidDataException($"BINTABLE column widths sum to {offset}, expected 603.");
    string[] required = ["SOURCE_ID", "GAL_NAME", "REGION_ID", "RAJ2000", "DECJ2000", "FLAG_EDGE", "FLAG_STAR", "REGION_AREA"];
    foreach (string key in required) if (!fields.ContainsKey(key)) throw new InvalidDataException($"Missing registered catalog field {key}.");
    foreach (string key in required.Skip(2).Where(k => k != "GAL_NAME"))
        if (fields[key].Code != 'D') throw new InvalidDataException($"Expected FITS double for {key}.");
    long dataOffset = table.DataOffset;
    var rows = new List<CatalogRow>();
    var badCoordinates = new List<CatalogRow>();
    var allGalaxies = new SortedSet<string>(StringComparer.Ordinal);
    ReadOnlySpan<byte> tableData = bytes.AsSpan(checked((int)dataOffset), 603 * 31399);
    for (int row = 0; row < 31399; row++)
    {
        ReadOnlySpan<byte> r = tableData.Slice(row * 603, 603);
        string galaxy = ReadAscii(r, fields["GAL_NAME"]);
        allGalaxies.Add(galaxy);
        if (Normalize(galaxy) != "NGC0628") continue;
        string sourceId = ReadAscii(r, fields["SOURCE_ID"]);
        double regionDouble = ReadDouble(r, fields["REGION_ID"]);
        int? regionId = double.IsFinite(regionDouble) && regionDouble >= int.MinValue && regionDouble <= int.MaxValue && regionDouble == Math.Truncate(regionDouble) ? (int)regionDouble : null;
        double ra = ReadDouble(r, fields["RAJ2000"]);
        double dec = ReadDouble(r, fields["DECJ2000"]);
        double edge = ReadDouble(r, fields["FLAG_EDGE"]);
        double star = ReadDouble(r, fields["FLAG_STAR"]);
        double area = ReadDouble(r, fields["REGION_AREA"]);
        var catalogRow = new CatalogRow(sourceId, galaxy, regionId, ra, dec, edge, star, area);
        rows.Add(catalogRow);
        if (!double.IsFinite(ra) || !double.IsFinite(dec) || regionId is null) badCoordinates.Add(catalogRow);
    }
    if (rows.Count == 0) throw new InvalidDataException($"No NGC 628 rows found. GAL_NAME examples: {string.Join(", ", allGalaxies.Take(10))}");
    if (rows.Select(r => r.RegionId).Where(x => x.HasValue).Distinct().Count() != rows.Count(r => r.RegionId.HasValue))
        throw new InvalidDataException("Duplicate NGC 628 region identifiers in pinned catalog.");
    string areaUnit = table.String("TUNIT9").Trim();
    if (areaUnit.Trim('\'') != "pix**2") throw new InvalidDataException($"Unexpected REGION_AREA unit: {areaUnit}");
    return new CatalogData(hash, compressedHash, table.String("EXTNAME").Trim(), 31399, 603, rows, badCoordinates, allGalaxies.ToArray());
}

static string Normalize(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

static string ReadAscii(ReadOnlySpan<byte> row, (int Offset, int Width, char Code) field) => Encoding.ASCII.GetString(row.Slice(field.Offset, field.Width)).Trim().Trim('\0');

static double ReadDouble(ReadOnlySpan<byte> row, (int Offset, int Width, char Code) field)
{
    if (field.Width != 8 || field.Code != 'D') throw new InvalidDataException("Expected 8-byte FITS D field.");
    long bits = BinaryPrimitives.ReadInt64BigEndian(row.Slice(field.Offset, 8));
    return BitConverter.Int64BitsToDouble(bits);
}

static (int Width, char Code) ParseTform(string form)
{
    string digits = new(form.TakeWhile(char.IsDigit).ToArray());
    int repeat = digits.Length == 0 ? 1 : int.Parse(digits, CultureInfo.InvariantCulture);
    if (form.Length == digits.Length) throw new InvalidDataException($"Invalid FITS TFORM '{form}'.");
    char code = form[digits.Length];
    int each = code switch { 'A' or 'B' or 'L' => 1, 'I' => 2, 'J' or 'E' => 4, 'K' or 'D' => 8, _ => throw new InvalidDataException($"Unsupported FITS TFORM '{form}'.") };
    return (checked(repeat * each), code);
}

static MaskData ReadMask(string path, string expectedSha)
{
    byte[] file = File.ReadAllBytes(path);
    string sha = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    if (sha != expectedSha) throw new InvalidDataException($"Segmentation mask SHA mismatch: {sha}");
    using var stream = new MemoryStream(file, writable: false);
    FitsHdu hdu = ReadHdu(stream);
    int width = hdu.Int("NAXIS1"), height = hdu.Int("NAXIS2"), bitpix = hdu.Int("BITPIX");
    if (hdu.Int("NAXIS") != 2 || bitpix != 32 || width != 1412 || height != 1426)
        throw new InvalidDataException("Mask must be a 1412x1426 primary int32 image.");
    Wcs wcs = Wcs.From(hdu, hdu);
    stream.Position = hdu.DataOffset;
    int n = checked(width * height);
    byte[] buf = new byte[n * 4];
    stream.ReadExactly(buf);
    int[] labels = new int[n];
    var counts = new SortedDictionary<int, int>();
    for (int i = 0; i < n; i++)
    {
        int label = BinaryPrimitives.ReadInt32BigEndian(buf.AsSpan(i * 4, 4));
        labels[i] = label;
        counts[label] = counts.GetValueOrDefault(label) + 1;
    }
    if (stream.Length != 8058240) throw new InvalidDataException($"Mask length expected 8058240 bytes; got {stream.Length}.");
    return new MaskData(width, height, bitpix, sha, stream.Length, wcs, labels, counts);
}

static FitsHdu[] ReadHdus(Stream stream)
{
    var hdus = new List<FitsHdu>();
    while (stream.Position < stream.Length)
    {
        FitsHdu hdu = ReadHdu(stream);
        hdus.Add(hdu);
        SkipHduData(stream, hdu);
    }
    return hdus.ToArray();
}

static FitsHdu ReadHdu(Stream stream)
{
    var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    bool ended = false;
    byte[] block = new byte[2880];
    while (!ended)
    {
        if (stream.Position + 2880 > stream.Length) throw new InvalidDataException("Truncated FITS header block.");
        stream.ReadExactly(block);
        for (int i = 0; i < 2880; i += 80)
        {
            ReadOnlySpan<byte> cardBytes = block.AsSpan(i, 80);
            string key = Encoding.ASCII.GetString(cardBytes[..8]).Trim();
            if (key == "END") { ended = true; break; }
            if (cardBytes[8] == (byte)'=') header[key] = ParseFitsValue(Encoding.ASCII.GetString(cardBytes[10..]));
        }
    }
    long dataOffset = stream.Position;
    int naxis = int.Parse(Get(header, "NAXIS"), CultureInfo.InvariantCulture);
    int bitpix = int.Parse(Get(header, "BITPIX"), CultureInfo.InvariantCulture);
    if (naxis < 0 || naxis > 9 || bitpix == 0) throw new InvalidDataException("Unsupported FITS axes or BITPIX.");
    long elements = naxis == 0 ? 0 : 1;
    for (int i = 1; i <= naxis; i++) elements = checked(elements * long.Parse(Get(header, $"NAXIS{i}"), CultureInfo.InvariantCulture));
    long pcount = header.TryGetValue("PCOUNT", out string? ps) ? long.Parse(ps, CultureInfo.InvariantCulture) : 0;
    long gcount = header.TryGetValue("GCOUNT", out string? gs) ? long.Parse(gs, CultureInfo.InvariantCulture) : 1;
    long dataBytes = naxis == 0 ? 0 : checked((elements + pcount) * gcount * (Math.Abs(bitpix) / 8));
    string name = header.TryGetValue("EXTNAME", out string? ext) ? ext.Trim() : "PRIMARY";
    return new FitsHdu(header, name, dataOffset, dataBytes);
}

static string ParseFitsValue(string value)
{
    value = value.TrimStart();
    if (value.StartsWith('\''))
    {
        var result = new StringBuilder();
        for (int i = 1; i < value.Length; i++)
        {
            if (value[i] == '\'')
            {
                if (i + 1 < value.Length && value[i + 1] == '\'') { result.Append('\''); i++; continue; }
                break;
            }
            result.Append(value[i]);
        }
        return result.ToString().TrimEnd();
    }
    int slash = value.IndexOf('/');
    return (slash >= 0 ? value[..slash] : value).Trim();
}

static string Get(Dictionary<string, string> h, string key) => h.TryGetValue(key, out string? v) ? v : throw new InvalidDataException($"Missing FITS header card {key}.");
static void SkipHduData(Stream stream, FitsHdu hdu) => stream.Position = checked(hdu.DataOffset + ((hdu.DataBytes + 2879) / 2880) * 2880);

static CatalogFrameResult EvaluateCatalogFrame(List<CatalogRow> rows, SkyCoord target)
{
    var finite = rows.Where(r => double.IsFinite(r.RaDeg) && double.IsFinite(r.DecDeg)).Select(r => new { Row = r, Separation = SeparationArcsec(SkyMath.ToVector(target), SkyMath.ToVector(new SkyCoord(r.RaDeg, r.DecDeg))) }).ToArray();
    var closest = finite.OrderBy(x => x.Separation).ThenBy(x => x.Row.RegionId ?? int.MaxValue).First();
    var inside = finite.Where(x => x.Separation <= ApertureArcsec).OrderBy(x => x.Separation).ThenBy(x => x.Row.RegionId ?? int.MaxValue)
        .Select(x => new CatalogCenter(x.Row.SourceId, x.Row.RegionId, x.Row.RaDeg, x.Row.DecDeg, x.Separation, x.Row.RegionArea, x.Row.FlagEdge, x.Row.FlagStar)).ToArray();
    return new CatalogFrameResult(
        new CatalogCenter(closest.Row.SourceId, closest.Row.RegionId, closest.Row.RaDeg, closest.Row.DecDeg, closest.Separation, closest.Row.RegionArea, closest.Row.FlagEdge, closest.Row.FlagStar),
        inside);
}

static double SeparationArcsec(Vec3 a, Vec3 b)
{
    double dot = Math.Clamp(Vec3.Dot(a, b), -1, 1);
    double cross = Vec3.Cross(a, b).Norm;
    return Math.Atan2(cross, dot) * (180 / Math.PI) * 3600;
}

static Vec3 ApplyFk5ToHipparcos(Vec3 p) => new Vec3(
    0.99999999999999289 * p.X + 1.1102233509835495e-7 * p.Y + 4.4118039635273011e-8 * p.Z,
    -1.1102233084981164e-7 * p.X + 0.99999999999998923 * p.Y - 9.6477924985310892e-8 * p.Z,
    -4.4118050326662195e-8 * p.X + 9.6477920096283677e-8 * p.Y + 0.99999999999999434 * p.Z).Unit();

static double MeasureBasisError(Wcs cube, Wcs mask, IEnumerable<PixelWorld> points)
{
    double max = 0;
    foreach (PixelWorld point in points)
    {
        (double x0, double y0) = mask.WorldToPixel(SkyMath.ToSky(ApplyFk5ToHipparcos(SkyMath.ToVector(cube.PixelToWorld(point.X, point.Y)))));
        (double xx, double yx) = mask.WorldToPixel(SkyMath.ToSky(ApplyFk5ToHipparcos(SkyMath.ToVector(cube.PixelToWorld(point.X + 1, point.Y)))));
        (double xy, double yy) = mask.WorldToPixel(SkyMath.ToSky(ApplyFk5ToHipparcos(SkyMath.ToVector(cube.PixelToWorld(point.X, point.Y + 1)))));
        max = Math.Max(max, Math.Max(Math.Max(Math.Abs((xx - x0) - 1), Math.Abs(yx - y0)), Math.Max(Math.Abs(xy - x0), Math.Abs((yy - y0) - 1))));
    }
    return max;
}

sealed record SkyCoord(double RaDeg, double DecDeg);
sealed record PixelWorld(int X, int Y, SkyCoord WorldFk5, double SeparationArcsec);
sealed record MaskPixelMap(int CubeX, int CubeY, double MaskX, double MaskY, int NearestMaskX, int NearestMaskY, double FractionalDx, double FractionalDy, bool InMask, int? Label);
sealed record CatalogRow(string SourceId, string GalaxyName, int? RegionId, double RaDeg, double DecDeg, double FlagEdge, double FlagStar, double RegionArea);
sealed record CatalogData(string DecompressedSha256, string CompressedSha256, string ExtensionName, int TotalRows, int RowBytes, List<CatalogRow> Rows, List<CatalogRow> NonfiniteCoordinates, string[] GalaxyNames);
sealed record CatalogCenter(string SourceId, int? RegionId, double RaDeg, double DecDeg, double SeparationArcsec, double RegionArea, double FlagEdge, double FlagStar);
sealed record CatalogFrameResult(CatalogCenter Closest, CatalogCenter[] Inside);
sealed record MaskData(int Width, int Height, int Bitpix, string Sha256, long FileBytes, Wcs Wcs, int[] Labels, SortedDictionary<int, int> LabelCounts);

sealed class FitsHdu(Dictionary<string, string> values, string name, long dataOffset, long dataBytes)
{
    public Dictionary<string, string> Values { get; } = values;
    public string Name { get; } = name;
    public long DataOffset { get; } = dataOffset;
    public long DataBytes { get; } = dataBytes;
    public int Int(string key) => int.Parse(Values.TryGetValue(key, out string? v) ? v : throw new InvalidDataException($"Missing FITS {key}"), CultureInfo.InvariantCulture);
    public double Double(string key, double defaultValue = 0) => FitsUtil.Number(Values, key, defaultValue);
    public string String(string key) => Values.TryGetValue(key, out string? v) ? v : string.Empty;
}

sealed class Wcs
{
    public required Dictionary<string, string> Header { get; init; }
    public required string Frame { get; init; }
    public required double Equinox { get; init; }
    public required double Crpix1 { get; init; }
    public required double Crpix2 { get; init; }
    public required double Crval1 { get; init; }
    public required double Crval2 { get; init; }
    public required double[,] Cd { get; init; }

    public static Wcs From(FitsHdu spatial, FitsHdu primary)
    {
        var h = spatial.Values;
        string frame = spatial.String("RADESYS");
        if (string.IsNullOrWhiteSpace(frame)) frame = primary.String("RADESYS");
        if (string.IsNullOrWhiteSpace(frame) && primary.Values.ContainsKey("EQUINOX")) frame = "FK5";
        double equinox = spatial.Double("EQUINOX", primary.Double("EQUINOX", frame == "FK5" ? 2000 : 0));
        double[,] cd = new double[2, 2];
        bool anyCd = h.ContainsKey("CD1_1") || h.ContainsKey("CD1_2") || h.ContainsKey("CD2_1") || h.ContainsKey("CD2_2");
        for (int i = 1; i <= 2; i++)
        for (int j = 1; j <= 2; j++)
        {
            if (anyCd) cd[i - 1, j - 1] = FitsUtil.Number(h, $"CD{i}_{j}");
            else cd[i - 1, j - 1] = FitsUtil.Number(h, $"CDELT{i}", 1) * FitsUtil.Number(h, $"PC{i}_{j}", i == j ? 1 : 0);
        }
        double det = cd[0, 0] * cd[1, 1] - cd[0, 1] * cd[1, 0];
        if (Math.Abs(det) < 1e-20) throw new InvalidDataException("Singular celestial FITS WCS matrix.");
        return new Wcs
        {
            Header = h,
            Frame = frame,
            Equinox = equinox,
            Crpix1 = spatial.Double("CRPIX1"), Crpix2 = spatial.Double("CRPIX2"),
            Crval1 = spatial.Double("CRVAL1"), Crval2 = spatial.Double("CRVAL2"), Cd = cd
        };
    }

    public SkyCoord PixelToWorld(double x, double y)
    {
        double xi = (Cd[0, 0] * (x - Crpix1) + Cd[0, 1] * (y - Crpix2)) * Math.PI / 180;
        double eta = (Cd[1, 0] * (x - Crpix1) + Cd[1, 1] * (y - Crpix2)) * Math.PI / 180;
        double ra0 = Crval1 * Math.PI / 180, dec0 = Crval2 * Math.PI / 180;
        Vec3 center = new(Math.Cos(dec0) * Math.Cos(ra0), Math.Cos(dec0) * Math.Sin(ra0), Math.Sin(dec0));
        Vec3 east = new(-Math.Sin(ra0), Math.Cos(ra0), 0);
        Vec3 north = new(-Math.Sin(dec0) * Math.Cos(ra0), -Math.Sin(dec0) * Math.Sin(ra0), Math.Cos(dec0));
        return SkyMath.ToSky((center + east * xi + north * eta).Unit());
    }

    public (double X, double Y) WorldToPixel(SkyCoord world)
    {
        Vec3 center = SkyMath.ToVector(new SkyCoord(Crval1, Crval2));
        double ra0 = Crval1 * Math.PI / 180, dec0 = Crval2 * Math.PI / 180;
        Vec3 east = new(-Math.Sin(ra0), Math.Cos(ra0), 0);
        Vec3 north = new(-Math.Sin(dec0) * Math.Cos(ra0), -Math.Sin(dec0) * Math.Sin(ra0), Math.Cos(dec0));
        Vec3 v = SkyMath.ToVector(world);
        double d = Vec3.Dot(v, center);
        if (d <= 0) throw new InvalidDataException("World position is outside TAN projection hemisphere.");
        double xiDeg = Vec3.Dot(v, east) / d * 180 / Math.PI;
        double etaDeg = Vec3.Dot(v, north) / d * 180 / Math.PI;
        double a = xiDeg, b = etaDeg;
        double det = Cd[0, 0] * Cd[1, 1] - Cd[0, 1] * Cd[1, 0];
        double dx = (a * Cd[1, 1] - b * Cd[0, 1]) / det;
        double dy = (b * Cd[0, 0] - a * Cd[1, 0]) / det;
        return (Crpix1 + dx, Crpix2 + dy);
    }
}

readonly record struct Vec3(double X, double Y, double Z)
{
    public double Norm => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Vec3 Unit() { double n = Norm; return new Vec3(X / n, Y / n, Z / n); }
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
}

static class SkyMath
{
    public static Vec3 ToVector(SkyCoord c)
    {
        double ra = c.RaDeg * Math.PI / 180, dec = c.DecDeg * Math.PI / 180;
        double cd = Math.Cos(dec);
        return new Vec3(cd * Math.Cos(ra), cd * Math.Sin(ra), Math.Sin(dec)).Unit();
    }

    public static SkyCoord ToSky(Vec3 v)
    {
        v = v.Unit();
        double ra = Math.Atan2(v.Y, v.X) * 180 / Math.PI;
        if (ra < 0) ra += 360;
        return new SkyCoord(ra, Math.Atan2(v.Z, Math.Sqrt(v.X * v.X + v.Y * v.Y)) * 180 / Math.PI);
    }
}

static class FitsUtil
{
    public static double Number(Dictionary<string, string> h, string key, double defaultValue = 0) =>
        h.TryGetValue(key, out string? v) ? double.Parse(v, CultureInfo.InvariantCulture) : defaultValue;
}
