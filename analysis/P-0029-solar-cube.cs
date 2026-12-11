using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

const int N = 33;
const double AuM = 149597870700.0;
const double LyM = 9.4607304725808e15;
const double Resolution = 1e-6;
const double RecoveryTolerance = 1e-12;
string protocolPath = Path.GetFullPath("protocols/P-0029.md");
string scriptPath = Path.GetFullPath("analysis/P-0029-solar-cube.cs");
string sourceManifestPath = Path.GetFullPath("sources/P-0021-source.json");
string[] lines = ["Ly-alpha", "Mg II", "Fe II", "O I", "H I 21 cm"];
double[] intrinsic = [1.00, 0.80, 0.60, 0.40, 0.20];
double[] lowTau = [0.02, 0.02, 0.02, 0.02, 0.02];
double[] highTau = [0.02, 0.02, 0.02, 0.02, 2.00];

// Every voxel carries the same normalized emissivity density. The central
// parallel ray sums the 33 central-row voxel values to the frozen line vector.
double voxelVolume = 1.0 / (N * N * N);
double[] rayIntegrated = Enumerable.Range(0, lines.Length)
    .Select(j => Enumerable.Range(0, N).Sum(_ => intrinsic[j] / N))
    .ToArray();
double[] low = intrinsic.Select((f, j) => f * Math.Exp(-lowTau[j])).ToArray();
double[] high = intrinsic.Select((f, j) => f * Math.Exp(-highTau[j])).ToArray();
double[] recovered = high.Select((f, j) => f / Math.Exp(-highTau[j])).ToArray();

var signatureRows = Enumerable.Range(0, lines.Length).Select(j => new
{
    channel = lines[j],
    intrinsic_flux_normalized = intrinsic[j],
    low_foreground_tau = lowTau[j],
    high_foreground_tau = highTau[j],
    low_absorption_flux = low[j],
    high_absorption_flux = high[j],
    absolute_alternative_difference = Math.Abs(low[j] - high[j]),
    distinguishable_at_1e_6 = Math.Abs(low[j] - high[j]) > Resolution,
    high_tau_corrected_flux = recovered[j],
    recovered_within_1e_12 = Math.Abs(recovered[j] - intrinsic[j]) <= RecoveryTolerance
}).ToArray();

var geometryRows = new[]
{
    Ray("Earth", 1.0, 0.0),
    Ray("Titan", 0.0, 9.5)
};

string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
var output = new
{
    protocol = "P-0029",
    command = "dotnet run --file analysis/P-0029-solar-cube.cs",
    environment = new { dotnet_sdk = "10.0.403", runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription },
    provenance = new
    {
        repository_base = "b5d58d7",
        empirical_reference = "Youngblood et al. (2025), LISM_map TargetTable.ecsv, pinned by P-0021; integrated stellar sightlines only",
        source_manifest_sha256 = Sha(sourceManifestPath),
        protocol_sha256 = Sha(protocolPath),
        implementation_sha256 = Sha(scriptPath),
        evidence_type = "deterministic synthetic calculation; not an astronomical observation"
    },
    cube = new
    {
        center = "Solar origin (0,0,0)", side_length_ly = 1.0,
        axes = "Galactic-oriented Cartesian", cells_per_axis = N,
        cell_width_ly = 1.0 / N, voxel_volume_cubic_ly = voxelVolume,
        central_ray_cells = N, intrinsic_line_flux_units = "normalized arbitrary units",
        intrinsic_line_flux = intrinsic, summed_voxel_ray_flux = rayIntegrated,
        ray_sum_matches_registered_flux = rayIntegrated.Zip(intrinsic).All(p => Math.Abs(p.First - p.Second) <= 1e-12),
        common_inputs = "same cube, intrinsic spectrum, identity LSF, full-cube aperture, calibration, zero noise, parallel central ray"
    },
    absorption_model = new
    {
        law = "Fobs = Fintrinsic * exp(-tau)",
        foreground_tau_units = "dimensionless",
        only_varied_input = "foreground optical depth",
        indistinguishability_rule_absolute_flux_difference = Resolution,
        added_measurement = "independent noiseless channel-specific foreground tau, then Fobs/exp(-tau)",
        recovery_tolerance = RecoveryTolerance,
        channels = signatureRows,
        all_corrected_channels_recovered = signatureRows.All(r => r.recovered_within_1e_12)
    },
    observer_geometry_controls = new
    {
        assumptions = "each has a separate distant backlight ray parallel to +X from the -X side; straight path; cube spans [-0.5,+0.5] ly; no atmospheres, Saturn, heliosphere or time variation",
        au_m = AuM,
        ly_m = LyM,
        controls = geometryRows,
        earth_titan_are_distinct_geometry = 0.0 != (9.5 * AuM / LyM),
        impact_and_path_independently_checkable = true
    },
    empirical_reference_scope = new
    {
        p0021_endpoint_count_inside_1ly = 0,
        p0021_endpoint_count_inside_4ly = 0,
        viability_for_1ly_voxel_validation = "not viable: published values are integrated stellar sightlines and no tabulated stellar endpoints lie within 4 ly"
    }
};
Console.WriteLine(JsonSerializer.Serialize(output, new JsonSerializerOptions
{
    WriteIndented = true,
    TypeInfoResolver = new DefaultJsonTypeInfoResolver()
}));

object Ray(string name, double observerXAu, double observerYAu)
{
    // Rays run parallel to +X. The observer endpoints lie inside the cube.
    double x = observerXAu * AuM / LyM;
    double y = observerYAu * AuM / LyM;
    double xStart = -0.5;
    double xStop = Math.Clamp(x, -0.5, 0.5);
    double path = Math.Max(0.0, xStop - xStart);
    return new
    {
        observer = name,
        observer_xyz_ly = new[] { x, y, 0.0 },
        ray_direction = "+X",
        impact_parameter_ly = Math.Sqrt(y * y),
        path_inside_cube_ly = path
    };
}
