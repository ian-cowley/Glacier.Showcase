namespace Glacier.Showcase.Tests;

using System;
using System.Linq;
using System.Threading.Tasks;
using Glacier.Showcase.Services;
using Xunit;

[Trait("Category", "Hardware")]
public class GpuAccelerationBenchmarkServiceTests
{
    private readonly GpuAccelerationBenchmarkService _service = new();

    [Fact]
    public void DetectedHardware_ReturnsDynamicHardwareDescription()
    {
        string hardware = _service.DetectedHardware;

        Assert.False(string.IsNullOrWhiteSpace(hardware));

        // It should identify either a real GPU device (NVIDIA/AMD/Intel) or Host CPU with SIMD capability
        bool hasGpuOrCpuSimd = hardware.Contains("VRAM", StringComparison.OrdinalIgnoreCase) ||
                               hardware.Contains("SIMD", StringComparison.OrdinalIgnoreCase) ||
                               hardware.Contains("AVX", StringComparison.OrdinalIgnoreCase) ||
                               hardware.Contains("CPU", StringComparison.OrdinalIgnoreCase);

        Assert.True(hasGpuOrCpuSimd, $"DetectedHardware '{hardware}' should report authentic hardware or SIMD capabilities.");
    }

    [Fact]
    public async Task RunAllBenchmarksAsync_ExecutesAllSixPillarsWithVerification()
    {
        var results = await _service.RunAllBenchmarksAsync();

        Assert.NotNull(results);
        Assert.Equal(6, results.Count);

        string[] expectedPillars =
        [
            "Glacier.Polaris",
            "Glacier.ML",
            "Glacier.Tensor",
            "Glacier.Vector",
            "Glacier.Plot",
            "Glacier.Plot.Statistical"
        ];

        for (int i = 0; i < expectedPillars.Length; i++)
        {
            var r = results[i];
            Assert.Equal(expectedPillars[i], r.Pillar);
            Assert.False(string.IsNullOrWhiteSpace(r.Operation));
            Assert.False(string.IsNullOrWhiteSpace(r.Workload));
            Assert.True(r.CpuTimeMs >= 0, $"{r.Pillar} CPU time must be non-negative.");
            Assert.True(r.GpuTimeMs >= 0, $"{r.Pillar} GPU time must be non-negative.");
            Assert.True(r.Speedup > 0, $"{r.Pillar} speedup must be positive.");
            Assert.False(string.IsNullOrWhiteSpace(r.HardwareUsed));
            Assert.True(r.Verified, $"{r.Pillar} computation must verify mathematical consistency between CPU and accelerator.");
        }
    }

    [Theory]
    [InlineData(17)]
    [InlineData(127)]
    [InlineData(1021)]
    public void VectorParity_AcrossPrimeLengths_ChecksFullArray(int length)
    {
        float[] a = new float[length];
        float[] b = new float[length];
        float[] cpuOut = new float[length];
        float[] gpuOut = new float[length];
        for (int i = 0; i < length; i++)
        {
            a[i] = MathF.Sin(i * 0.13f);
            b[i] = MathF.Cos(i * 0.07f);
        }

        Glacier.Polaris.Compute.GpuPolarisAccelerator.VectorAdd(a, b, cpuOut, Glacier.Polaris.Compute.GpuTarget.Cpu);
        Glacier.Polaris.Compute.GpuPolarisAccelerator.VectorAdd(a, b, gpuOut, Glacier.Polaris.Compute.GpuTarget.Auto);

        Assert.True(GpuAccelerationBenchmarkService.VerifyAllClose(cpuOut, gpuOut, absTol: 1e-4f, relTol: 1e-4f));

        // Confirm tail-element corruption is caught (regression against [0]-only check).
        gpuOut[^1] += 1.0f;
        Assert.False(GpuAccelerationBenchmarkService.VerifyAllClose(cpuOut, gpuOut, absTol: 1e-4f, relTol: 1e-4f));
    }
}
