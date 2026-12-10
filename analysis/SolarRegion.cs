using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

const double SolarRadiusM = 6.957e8;
const double C = 299792458d;
const double JulianYearSeconds = 31557600d;
const double MilliarcsecondToRad = Math.PI / (180d * 3600d * 1000d);
const double PixelPitchMas = 0.1d;
const int Nxy = 320;
const int Nz = 33;
const double LyM = C * JulianYearSeconds;

string sourcePath = Path.GetFullPath("sources/P-0018-geometry.json");
string codePath = Path.GetFullPath("analysis/SolarRegion.cs");
string shaSource = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))).ToLowerInvariant();
string shaCode = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(codePath))).ToLowerInvariant();
var rows = new List<object>();
var diameterPixelsByDistance = new List<double>();
bool passed = true;

foreach (int distanceLy in new[] { 1, 4, 16 })
{
    double distanceM = distanceLy * LyM;
    double pixelAngleRad = PixelPitchMas * MilliarcsecondToRad;
    double physicalPitchM = distanceM * Math.Tan(pixelAngleRad);
    double[] z = Enumerable.Range(0, Nz).Select(i => -SolarRadiusM + 2 * SolarRadiusM * i / (Nz - 1)).ToArray();
    var sphere = new bool[Nz, Nxy, Nxy];
    var disk = new bool[Nz, Nxy, Nxy];
    var sphereProjection = new bool[Nxy, Nxy];
    var diskProjection = new bool[Nxy, Nxy];
    long sphereVoxels = 0;
    long diskVoxels = 0;

    for (int iy = 0; iy < Nxy; iy++)
    for (int ix = 0; ix < Nxy; ix++)
    {
        double x = (ix - (Nxy - 1) / 2d) * physicalPitchM;
        double y = (iy - (Nxy - 1) / 2d) * physicalPitchM;
        double r2 = x * x + y * y;
        bool insideProjectedRadius = r2 <= SolarRadiusM * SolarRadiusM;
        if (insideProjectedRadius)
        {
            disk[Nz / 2, iy, ix] = true;
            diskProjection[iy, ix] = true;
            diskVoxels++;
        }

        for (int iz = 0; iz < Nz; iz++)
        {
            bool occupied = r2 + z[iz] * z[iz] <= SolarRadiusM * SolarRadiusM;
            sphere[iz, iy, ix] = occupied;
            if (occupied)
            {
                sphereProjection[iy, ix] = true;
                sphereVoxels++;
            }
        }
    }

    long intersection2D = 0, countSphere2D = 0, countDisk2D = 0;
    for (int iy = 0; iy < Nxy; iy++)
    for (int ix = 0; ix < Nxy; ix++)
    {
        if (sphereProjection[iy, ix]) countSphere2D++;
        if (diskProjection[iy, ix]) countDisk2D++;
        if (sphereProjection[iy, ix] && diskProjection[iy, ix]) intersection2D++;
    }

    long intersection3D = 0;
    for (int iz = 0; iz < Nz; iz++)
    for (int iy = 0; iy < Nxy; iy++)
    for (int ix = 0; ix < Nxy; ix++)
        if (sphere[iz, iy, ix] && disk[iz, iy, ix]) intersection3D++;

    double dice2D = 2d * intersection2D / (countSphere2D + countDisk2D);
    double dice3D = 2d * intersection3D / (sphereVoxels + diskVoxels);
    double angularRadiusMas = Math.Atan(SolarRadiusM / distanceM) / MilliarcsecondToRad;
    double angularDiameterMas = 2d * angularRadiusMas;
    double diameterInPixels = angularDiameterMas / PixelPitchMas;
    diameterPixelsByDistance.Add(diameterInPixels);
    bool contained = countSphere2D > 0 && countDisk2D > 0 &&
                     sphereProjection[0, 0] == false && sphereProjection[Nxy - 1, Nxy - 1] == false;
    bool passThis = contained && dice2D == 1d && dice3D < 1d;
    passed &= passThis;

    rows.Add(new
    {
        distance_ly = distanceLy,
        angular_diameter_mas = angularDiameterMas,
        projected_disk_area_continuous_px = Math.PI * Math.Pow(angularRadiusMas / PixelPitchMas, 2),
        diameter_pixels = diameterInPixels,
        physical_transverse_pixel_pitch_m = physicalPitchM,
        cube_projection_sphere_pixels = countSphere2D,
        cube_projection_disk_pixels = countDisk2D,
        projection_dice = dice2D,
        sphere_occupied_voxels = sphereVoxels,
        disk_occupied_voxels = diskVoxels,
        volume_dice = dice3D,
        cube_contains_footprint = contained,
        adequately_sampled_at_declared_5_pixel_threshold = diameterInPixels >= 5d,
        decision_pass = passThis
    });
}

double[] diameters = diameterPixelsByDistance.ToArray();
passed &= diameters[0] > diameters[1] && diameters[1] > diameters[2];

var result = new
{
    protocol = "P-0018",
    protocol_revision = 2,
    status = passed ? "pass" : "fail",
    evidence_class = "deterministic_synthetic_geometry",
    run_utc = DateTimeOffset.UtcNow,
    runtime = Environment.Version.ToString(),
    source_sha256 = shaSource,
    implementation_sha256 = shaCode,
    command = "dotnet run --file analysis/SolarRegion.cs",
    assumptions = new
    {
        solar_nominal_radius_m = SolarRadiusM,
        light_year_m = LyM,
        spatial_pitch_mas = PixelPitchMas,
        cube_size = new[] { Nxy, Nxy, Nz },
        seed = (string?)null,
        split = "none; deterministic geometry"
    },
    distances = rows,
    distance_order_strictly_decreasing = diameters[0] > diameters[1] && diameters[1] > diameters[2],
    interpretation = "A binary projected footprint is identical for the stipulated sphere and same-radius disk. The 3D occupancy differs only because depth coordinates are supplied by this synthetic cube."
};
Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
{
    WriteIndented = true,
    TypeInfoResolver = new DefaultJsonTypeInfoResolver()
}));
return passed ? 0 : 1;
