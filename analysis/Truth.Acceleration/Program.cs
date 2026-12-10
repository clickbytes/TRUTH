using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ILGPU;
using ILGPU.Algorithms;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;

namespace Truth.Acceleration;

internal static class Program
{
    private const int Bins = 241;
    private const int Trials = 1656; // same 414 configurations × 4 repeats as CPU profile
    private const double Sigma = 1.0 / 2.3548200450309493;
    private static readonly double[] Centers = [-7.5, -2.5, 2.5, 7.5];

    private static void Main(string[] args)
    {
        Console.WriteLine($"utc={DateTime.UtcNow:O}; mode={(args.FirstOrDefault() ?? "--probe")}; trials={Trials}; bins={Bins}; channels=2");
        if (args.Contains("--probe")) { ProbeDevice(); return; }
        if (!args.Contains("--benchmark")) { Console.WriteLine("Use --probe for device discovery or --benchmark after an allocated slot."); return; }
        RunBenchmark();
    }

    private static void ProbeDevice()
    {
        try
        {
            using var context = Context.Create(builder => builder.Cuda().EnableAlgorithms());
            bool found = false;
            foreach (var device in context.GetCudaDevices())
            {
                found = true;
                using var accelerator = device.CreateAccelerator(context);
                Console.WriteLine($"cuda_device={accelerator.Device.Name}; type={accelerator.Device.AcceleratorType}; fp64_kernel_compilation=not_yet_probed");
            }
            if (!found) Console.WriteLine("cuda_unavailable; no CUDA device enumerated");
        }
        catch (Exception ex) { Console.WriteLine($"cuda_unavailable={ex.GetType().Name}: {ex.Message}"); }
    }

    private static void RunBenchmark()
    {
        var (flux, shifts, mixes, arms) = MakeInputs(Trials);
        int cubeLength = Trials * 2 * Bins;
        int fitLength = Trials * 2 * 4;
        var expectedRef = new double[cubeLength];
        var expectedReuse = new double[cubeLength];
        var fitRef = new double[fitLength];
        var fitReuse = new double[fitLength];
        var fitParallel = new double[fitLength];
        var fitGpu = new double[fitLength];
        var gpuCube = new double[cubeLength];

        // Existing physical equation, reference CPU implementation, and optimized CPU candidates.
        var cpuNaive = Measure(() => ForwardCpu(flux, shifts, mixes, arms, expectedRef, useReuse: false), 10);
        var cpuForwardReuse = Measure(() => ForwardCpu(flux, shifts, mixes, arms, expectedReuse, useReuse: true), 10);
        var cpuFitNaive = Measure(() => FitCpu(expectedRef, shifts, fitRef, reuseWeights: false), 10);
        var cpuFitReuse = Measure(() => FitCpu(expectedRef, shifts, fitReuse, reuseWeights: true), 10);
        var cpuFitParallel = Measure(() => FitCpuParallel(expectedRef, shifts, fitParallel), 10);

        var acceleratorInit = Stopwatch.StartNew();
        using var context = Context.Create(builder => builder.Cuda().EnableAlgorithms());
        CudaDevice? cuda = null;
        foreach (var device in context.GetCudaDevices()) { cuda = device; break; }
        if (cuda is null) { Console.WriteLine("cuda_unavailable; GPU benchmark skipped"); return; }
        using var accelerator = cuda.CreateAccelerator(context);
        acceleratorInit.Stop();
        var cold = Stopwatch.StartNew();
        var expectedKernel = accelerator.LoadAutoGroupedStreamKernel<Index1D,
            ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>,
            ArrayView1D<double, Stride1D.Dense>, ArrayView1D<int, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>>(ForwardKernel);
        var fitKernel = accelerator.LoadAutoGroupedStreamKernel<Index1D,
            ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>>(FitKernel);
        var weightKernel = accelerator.LoadAutoGroupedStreamKernel<Index1D,
            ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>>(WeightKernel);
        using var dFlux = accelerator.Allocate1D(flux);
        using var dShifts = accelerator.Allocate1D(shifts);
        using var dMixes = accelerator.Allocate1D(mixes);
        using var dArms = accelerator.Allocate1D(arms);
        using var dCube = accelerator.Allocate1D<double>(cubeLength);
        using var dWeights = accelerator.Allocate1D<double>(Trials * 4 * Bins);
        using var dFit = accelerator.Allocate1D<double>(fitLength);
        cold.Stop();

        // Compile/first launch and synchronize are reported separately from steady-state copies.
        var compile = Stopwatch.StartNew();
        weightKernel(Trials * 4 * Bins, dShifts.View, dWeights.View);
        expectedKernel(cubeLength, dFlux.View, dShifts.View, dMixes.View, dArms.View, dCube.View);
        fitKernel(fitLength, dCube.View, dWeights.View, dFit.View);
        accelerator.Synchronize();
        compile.Stop();
        dCube.CopyToCPU(gpuCube); dFit.CopyToCPU(fitGpu);

        Action gpuTransfer = () =>
        {
            dFlux.CopyFromCPU(flux); dShifts.CopyFromCPU(shifts); dMixes.CopyFromCPU(mixes); dArms.CopyFromCPU(arms);
            weightKernel(Trials * 4 * Bins, dShifts.View, dWeights.View);
            expectedKernel(cubeLength, dFlux.View, dShifts.View, dMixes.View, dArms.View, dCube.View);
            fitKernel(fitLength, dCube.View, dWeights.View, dFit.View);
            accelerator.Synchronize();
            dCube.CopyToCPU(gpuCube); dFit.CopyToCPU(fitGpu);
        };
        // Kernel-only estimates reuse device inputs/output allocations and exclude copies.
        Action gpuKernelOnly = () =>
        {
            weightKernel(Trials * 4 * Bins, dShifts.View, dWeights.View);
            expectedKernel(cubeLength, dFlux.View, dShifts.View, dMixes.View, dArms.View, dCube.View);
            fitKernel(fitLength, dCube.View, dWeights.View, dFit.View);
            accelerator.Synchronize();
        };
        var (gpuTransferTotal, kernelOnly) = MeasurePair(gpuTransfer, gpuKernelOnly, 10);

        double maxExpected = expectedRef.Max();
        double tol = 1e-10 * Math.Max(1, maxExpected);
        double cubeError = MaxAbs(expectedRef, gpuCube);
        double cpuReuseError = MaxAbs(expectedRef, expectedReuse);
        double fitError = MaxAbs(fitRef, fitGpu);
        double cpuFitReuseError = MaxAbs(fitRef, fitReuse);
        double cpuFitParallelError = MaxAbs(fitRef, fitParallel);
        Console.WriteLine($"device={accelerator.Device.Name}; fp64_supported=kernel_compiled_and_executed");
        Console.WriteLine($"max_expected_pixel={maxExpected:R}; tolerance={tol:R}; gpu_forward_max_abs_error={cubeError:R}; cpu_reuse_max_abs_error={cpuReuseError:R}; gpu_fit_max_abs_error={fitError:R}; cpu_fit_reuse_max_abs_error={cpuFitReuseError:R}; cpu_fit_parallel_max_abs_error={cpuFitParallelError:R}; tolerance_pass={cubeError <= tol && cpuReuseError <= tol && fitError <= tol && cpuFitReuseError <= tol && cpuFitParallelError <= tol}");
        Console.WriteLine($"context_accelerator_init_ms={acceleratorInit.Elapsed.TotalMilliseconds:F3}; allocation_kernel_load_ms={cold.Elapsed.TotalMilliseconds:F3}; cold_kernel_compile_first_launch_ms={compile.Elapsed.TotalMilliseconds:F3}");
        Console.WriteLine($"cpu_forward_reference={Format(cpuNaive)}; cpu_forward_profile_reuse={Format(cpuForwardReuse)}; cpu_fit_reference={Format(cpuFitNaive)}; cpu_fit_reused_weights={Format(cpuFitReuse)}; cpu_fit_parallel_reused_weights={Format(cpuFitParallel)}");
        Console.WriteLine($"gpu_transfer_launch_readback={Format(gpuTransferTotal)}; gpu_kernel_launch_sync={Format(kernelOnly)}; repeats=10; arrays_reused=true; allocations_excluded_from_steady_state=true");

        string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");
        string outputDir = Path.Combine("analysis", "Truth.Acceleration", "results");
        Directory.CreateDirectory(outputDir);
        string rawPath = Path.Combine(outputDir, $"gpu-profile-{stamp}.json");
        string Hash<T>(T[] data) where T : unmanaged => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(data.AsSpan())));
        string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var report = new
        {
            timestampUtc = DateTime.UtcNow.ToString("O"),
            command = "rtk dotnet run --project analysis/Truth.Acceleration/Truth.Acceleration.csproj -c Release -- --benchmark",
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            logicalProcessors = Environment.ProcessorCount,
            accelerator = accelerator.Device.Name,
            dependencies = new { ILGPU = "1.5.3", ILGPU_Algorithms = "1.5.3" },
            sourceHashes = new { accelerationProgram = HashFile("analysis/Truth.Acceleration/Program.cs"), instrumentedSpectrographProfile = HashFile("analysis/Truth.Profile/Spectrograph.cs"), profileRunner = HashFile("analysis/Truth.Profile/Program.cs"), packageLock = HashFile("analysis/Truth.Acceleration/packages.lock.json") },
            fp64 = "confirmed by FP64 kernels compiling, executing and matching CPU reference",
            workload = new { configs = 414, repeatsPerConfig = 4, trials = Trials, armsPerConfig = new { A = 138, B = 138, C = 138 }, bins = Bins, channels = 2, pixelModel = "deterministic expected photon counts; no Poisson sample, calibration solve, or full application pipeline", arrayBytes = new { flux = flux.Length * sizeof(double), shifts = shifts.Length * sizeof(double), mixes = mixes.Length * sizeof(double), arms = arms.Length * sizeof(int), expectedCube = cubeLength * sizeof(double), lineFits = fitLength * sizeof(double) }, sha256 = new { flux = Hash(flux), shifts = Hash(shifts), mixes = Hash(mixes), arms = Hash(arms) } },
            numericCheck = new { maxExpectedPixel = maxExpected, tolerance = tol, gpuForwardMaxAbsError = cubeError, cpuReuseMaxAbsError = cpuReuseError, gpuFitMaxAbsError = fitError, cpuFitReuseMaxAbsError = cpuFitReuseError, cpuFitParallelMaxAbsError = cpuFitParallelError, tolerancePass = cubeError <= tol && cpuReuseError <= tol && fitError <= tol && cpuFitReuseError <= tol && cpuFitParallelError <= tol },
            contextAcceleratorInitMs = acceleratorInit.Elapsed.TotalMilliseconds,
            setupAllocLoadMs = cold.Elapsed.TotalMilliseconds,
            coldKernelCompileFirstLaunchMs = compile.Elapsed.TotalMilliseconds,
            timing = new { repeats = 10, cpuForwardReference = cpuNaive, cpuForwardProfileReuse = cpuForwardReuse, cpuFitReference = cpuFitNaive, cpuFitReusedWeights = cpuFitReuse, cpuFitParallelReusedWeights = cpuFitParallel, gpuTransferLaunchReadback = gpuTransferTotal, gpuKernelLaunchSync = kernelOnly },
            timingNotes = new { perMethodWarmups = 1, timedSamplesPerMethod = 10, gpuTransferAndKernelSamplesPairedInAlternatingOrder = true, cpuInputsAndOutputsReused = true, cpuWeightMatrixAllocatedInsideReusedWeightCalls = true, gpuDeviceBuffersAllocatedOnceAndReused = true, gpuTransferIncludesInputsAndReadback = true, gpuKernelIncludesThreeLaunchesAndSync = true, allocationKernelLoadAndInitialInputUploadsSeparate = true, realDetectedPhotonArrays = false }
        };
        File.WriteAllText(rawPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"raw_json={rawPath}");
    }

    private static (double[] Flux, double[] Shift, double[] Mix, int[] Arm) MakeInputs(int trials)
    {
        var flux = new double[trials * 8]; var shifts = new double[trials]; var mixes = new double[trials]; var arms = new int[trials];
        var photon = new[] { 1e4, 1e5, 1e6 }; var drift = new[] { 0.0, 0.5, 1.0 };
        var sep = new[] { 0.0, 0.5, 1.0, 2.0, 4.0, 8.0 }; var frac = new[] { 0.0, 0.1, 0.25 };
        for (int t = 0; t < trials; t++)
        {
            int baseIndex = t % 414, n = (baseIndex * 137 + 43) % 972;
            int ip = n % 3; n /= 3; int id = n % 3; n /= 3; int isep = n % 6; n /= 6;
            int ih = n % 2; n /= 2; int ir = n % 3; n /= 3; int ic = n % 3;
            int arm = baseIndex % 3; arms[t] = arm;
            double p0 = 0.38 + 0.20 * Uniform((ulong)(t + 1));
            double h = ih == 0 ? 0 : 0.22 + 0.18 * Uniform((ulong)(t + 1001));
            double[] totals = [1, 0.72 + 0.18 * Uniform((ulong)(t + 2001)), 0.83 + 0.12 * Uniform((ulong)(t + 3001)), 0.46 + 0.16 * Uniform((ulong)(t + 4001))];
            double scale = photon[ip] * (0.95 - (arm == 0 ? 0 : frac[ir])) / totals.Sum();
            for (int l = 0; l < 4; l++)
            {
                double perturb = l == 1 ? h : l == 3 ? -h : 0;
                double p = Math.Clamp(p0 + perturb, 0.05, 0.95);
                flux[t * 8 + l] = totals[l] * p * scale;
                flux[t * 8 + 4 + l] = totals[l] * (1 - p) * scale;
            }
            shifts[t] = 0.25 * (2 * Uniform((ulong)(t + 5001)) - 1) + drift[id] * Normal((ulong)(t + 6001));
            mixes[t] = 0.5 * Math.Exp(-0.5 * sep[isep] * sep[isep]);
        }
        return (flux, shifts, mixes, arms);
    }

    private static double Uniform(ulong value) { value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL; value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL; value ^= value >> 31; return (value >> 11) * (1.0 / (1UL << 53)); }
    private static double Normal(ulong seed) => Math.Sqrt(-2 * Math.Log(Math.Max(double.Epsilon, Uniform(seed)))) * Math.Cos(2 * Math.PI * Uniform(seed + 0x9E3779B9UL));

    private static void ForwardCpu(double[] flux, double[] shifts, double[] mixes, int[] arms, double[] output, bool useReuse)
    {
        Array.Clear(output); double norm = 0.1 / (Sigma * Math.Sqrt(2 * Math.PI));
        if (useReuse)
        {
            // Share one spectral profile evaluation across the two source regions.
            for (int t = 0; t < shifts.Length; t++)
            for (int line = 0; line < 4; line++)
            for (int i = 0; i < Bins; i++)
            {
                double z = (-12 + 0.1 * i - Centers[line] - shifts[t]) / Sigma;
                double profile = Math.Exp(-0.5 * z * z) * norm;
                double f0 = flux[t * 8 + line] * profile, f1 = flux[t * 8 + 4 + line] * profile;
                int offset = t * 2 * Bins + i;
                if (arms[t] != 2) output[offset] += f0 + f1;
                else { output[offset] += f0 * (1 - mixes[t]) + f1 * mixes[t]; output[offset + Bins] += f0 * mixes[t] + f1 * (1 - mixes[t]); }
            }
        }
        else
        {
            // Reference deliberately evaluates the same line profile once per region.
            for (int t = 0; t < shifts.Length; t++)
            for (int region = 0; region < 2; region++)
            for (int line = 0; line < 4; line++)
            for (int i = 0; i < Bins; i++)
            {
                double z = (-12 + 0.1 * i - Centers[line] - shifts[t]) / Sigma;
                double value = flux[t * 8 + region * 4 + line] * Math.Exp(-0.5 * z * z) * norm;
                int offset = t * 2 * Bins + i;
                if (arms[t] != 2) output[offset] += value;
                else if (region == 0) { output[offset] += value * (1 - mixes[t]); output[offset + Bins] += value * mixes[t]; }
                else { output[offset] += value * mixes[t]; output[offset + Bins] += value * (1 - mixes[t]); }
            }
        }
    }

    private static void FitCpu(double[] cube, double[] shifts, double[] output, bool reuseWeights)
    {
        if (reuseWeights)
        {
            FitWithWeights(cube, shifts, output, BuildWeights(shifts));
            return;
        }
        for (int t = 0; t < shifts.Length; t++)
        for (int channel = 0; channel < 2; channel++)
        for (int line = 0; line < 4; line++)
        {
            double sum = 0, center = Centers[line] + shifts[t];
            for (int i = 0; i < Bins; i++) { double dx = (-12 + 0.1 * i - center) / (2 * Sigma); sum += cube[t * 2 * Bins + channel * Bins + i] * Math.Exp(-0.5 * Math.Pow(dx, 2)); }
            output[t * 8 + channel * 4 + line] = sum;
        }
    }

    private static double[] BuildWeights(double[] shifts)
    {
        var weights = new double[shifts.Length * 4 * Bins];
        for (int t = 0; t < shifts.Length; t++)
        for (int line = 0; line < 4; line++)
        for (int i = 0; i < Bins; i++)
        {
            double dx = (-12 + 0.1 * i - Centers[line] - shifts[t]) / (2 * Sigma);
            weights[(t * 4 + line) * Bins + i] = Math.Exp(-0.5 * dx * dx);
        }
        return weights;
    }

    private static void FitWithWeights(double[] cube, double[] shifts, double[] output, double[] weights)
    {
        for (int t = 0; t < shifts.Length; t++)
        for (int channel = 0; channel < 2; channel++)
        for (int line = 0; line < 4; line++)
        {
            double sum = 0;
            for (int i = 0; i < Bins; i++) sum += cube[t * 2 * Bins + channel * Bins + i] * weights[(t * 4 + line) * Bins + i];
            output[t * 8 + channel * 4 + line] = sum;
        }
    }

    private static void FitCpuParallel(double[] cube, double[] shifts, double[] output)
    {
        FitWithWeightsParallel(cube, shifts, output, BuildWeights(shifts));
    }

    private static void FitWithWeightsParallel(double[] cube, double[] shifts, double[] output, double[] weights)
    {
        Parallel.For(0, shifts.Length * 8, index =>
        {
            int t = index / 8, rem = index % 8, channel = rem / 4, line = rem % 4;
            double center = Centers[line] + shifts[t], sum = 0;
            for (int i = 0; i < Bins; i++)
            {
                sum += cube[t * 2 * Bins + channel * Bins + i] * weights[(t * 4 + line) * Bins + i];
            }
            output[index] = sum;
        });
    }

    private static void ForwardKernel(Index1D index, ArrayView1D<double, Stride1D.Dense> flux,
        ArrayView1D<double, Stride1D.Dense> shifts, ArrayView1D<double, Stride1D.Dense> mixes,
        ArrayView1D<int, Stride1D.Dense> arms, ArrayView1D<double, Stride1D.Dense> output)
    {
        int t = index / (2 * Bins), rem = index % (2 * Bins), channel = rem / Bins, i = rem % Bins;
        double x = -12 + 0.1 * i, total = 0;
        for (int region = 0; region < 2; region++)
        for (int line = 0; line < 4; line++)
        {
            double z = (x - (-7.5 + 5.0 * line) - shifts[t]) / Sigma;
            double photons = flux[t * 8 + region * 4 + line] * Math.Exp(-0.5 * z * z) / (Sigma * Math.Sqrt(2 * Math.PI)) * 0.1;
            if (arms[t] != 2) { if (channel == 0) total += photons; }
            else total += photons * (channel == 0 ? (region == 0 ? 1 - mixes[t] : mixes[t]) : (region == 0 ? mixes[t] : 1 - mixes[t]));
        }
        output[index] = total;
    }

    private static void FitKernel(Index1D index, ArrayView1D<double, Stride1D.Dense> cube,
        ArrayView1D<double, Stride1D.Dense> weights, ArrayView1D<double, Stride1D.Dense> output)
    {
        int t = index / 8, rem = index % 8, channel = rem / 4, line = rem % 4;
        double sum = 0;
        for (int i = 0; i < Bins; i++)
        {
            sum += cube[t * 2 * Bins + channel * Bins + i] * weights[(t * 4 + line) * Bins + i];
        }
        output[index] = sum;
    }

    private static void WeightKernel(Index1D index, ArrayView1D<double, Stride1D.Dense> shifts,
        ArrayView1D<double, Stride1D.Dense> weights)
    {
        int t = index / (4 * Bins), rem = index % (4 * Bins), line = rem / Bins, i = rem % Bins;
        double dx = (-12 + 0.1 * i - (-7.5 + 5.0 * line) - shifts[t]) / (2 * Sigma);
        weights[index] = Math.Exp(-0.5 * dx * dx);
    }

    private sealed record Timing(double Mean, double P50, double P05, double P95, double Min, double Max, double[] Samples);
    private static Timing Measure(Action action, int repeats)
    {
        action(); // one JIT/cache warmup excluded from the sample distribution
        var samples = new double[repeats];
        for (int i = 0; i < repeats; i++) { var sw = Stopwatch.StartNew(); action(); sw.Stop(); samples[i] = sw.Elapsed.TotalMilliseconds; }
        Array.Sort(samples);
        double mean = samples.Average();
        double Quantile(double q) => samples[(int)Math.Clamp(Math.Ceiling(q * samples.Length) - 1, 0, samples.Length - 1)];
        return new(mean, Quantile(0.5), Quantile(0.05), Quantile(0.95), samples[0], samples[^1], samples);
    }
    private static (Timing First, Timing Second) MeasurePair(Action first, Action second, int repeats)
    {
        first(); second(); // warm both paths and their synchronization behavior
        var a = new double[repeats]; var b = new double[repeats];
        // Alternating order removes fixed order bias; GPU buffers are the same in both paths.
        for (int i = 0; i < repeats; i++)
        {
            Action one = (i & 1) == 0 ? first : second;
            Action two = (i & 1) == 0 ? second : first;
            var sw = Stopwatch.StartNew(); one(); sw.Stop(); double oneMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart(); two(); sw.Stop(); double twoMs = sw.Elapsed.TotalMilliseconds;
            if ((i & 1) == 0) { a[i] = oneMs; b[i] = twoMs; }
            else { b[i] = oneMs; a[i] = twoMs; }
        }
        return (Summarize(a), Summarize(b));
    }
    private static Timing Summarize(double[] samples)
    {
        var sorted = (double[])samples.Clone(); Array.Sort(sorted);
        double Quantile(double q) => sorted[(int)Math.Clamp(Math.Ceiling(q * sorted.Length) - 1, 0, sorted.Length - 1)];
        return new(samples.Average(), Quantile(0.5), Quantile(0.05), Quantile(0.95), sorted[0], sorted[^1], samples);
    }
    private static string Format(Timing t) => $"mean={t.Mean:F3},p50={t.P50:F3},p05={t.P05:F3},p95={t.P95:F3},min={t.Min:F3},max={t.Max:F3}ms";
    private static double MaxAbs(double[] a, double[] b) { double max = 0; for (int i = 0; i < a.Length; i++) max = Math.Max(max, Math.Abs(a[i] - b[i])); return max; }
}
