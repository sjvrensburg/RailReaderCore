using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// Accelerator-aware routing: <see cref="LayoutModelRegistry.Resolve"/> and
/// <see cref="LayoutModelRegistry.DefaultFor"/> pick the right descriptor for a
/// (architecture, accelerator) pair without any filesystem/ONNX involvement.
/// </summary>
public class LayoutModelRegistryTests
{
    [Fact]
    public void Resolve_HeronOnCpu_IsInt8OnlyWhereTheCpuHasVnni()
        => Assert.Equal(LayoutModelRegistry.CpuSupportsInt8Safely ? "heron-int8" : "heron",
            LayoutModelRegistry.Resolve(LayoutModelArchitecture.Heron, AcceleratorPreference.Cpu).Id);

    [Theory]
    [InlineData(LayoutModelArchitecture.Heron, AcceleratorPreference.Gpu, "heron")]
    [InlineData(LayoutModelArchitecture.PPDocLayoutV3, AcceleratorPreference.Cpu, "ppdoclayoutv3")]
    [InlineData(LayoutModelArchitecture.PPDocLayoutV3, AcceleratorPreference.Gpu, "ppdoclayoutv3")]
    [InlineData(LayoutModelArchitecture.PPDocLayoutV4, AcceleratorPreference.Cpu, "ppdoclayoutv4-int8")]
    [InlineData(LayoutModelArchitecture.PPDocLayoutV4, AcceleratorPreference.Gpu, "ppdoclayoutv4")]
    public void Resolve_PicksTheExpectedDescriptor(
        LayoutModelArchitecture architecture, AcceleratorPreference accelerator, string expectedId)
    {
        var descriptor = LayoutModelRegistry.Resolve(architecture, accelerator);
        Assert.Equal(expectedId, descriptor.Id);
        Assert.Equal(architecture, descriptor.Architecture);
    }

    [Fact]
    public void Resolve_FallsBackToTheCpuDescriptorWhenNoGpuExportExists()
    {
        // PP-DocLayout-S has no FP16 export yet -- a GPU request must still return a
        // usable (CPU) descriptor rather than throwing or returning something null.
        var descriptor = LayoutModelRegistry.Resolve(LayoutModelArchitecture.PPDocLayoutS, AcceleratorPreference.Gpu);
        Assert.Equal(LayoutModelRegistry.PPDocLayoutS.Id, descriptor.Id);
    }

    [Fact]
    public void DefaultFor_RoutesThroughHeronForBothAccelerators()
    {
        // Switching accelerators shouldn't also switch the model's class taxonomy
        // underneath the caller -- both preferences route through Heron.
        Assert.Equal(LayoutModelArchitecture.Heron, LayoutModelRegistry.DefaultFor(AcceleratorPreference.Cpu).Architecture);
        Assert.Equal(LayoutModelArchitecture.Heron, LayoutModelRegistry.DefaultFor(AcceleratorPreference.Gpu).Architecture);
        // INT8 only where the CPU has VNNI; elsewhere it mislabels formulas/captions as text (#243).
        var cpuExpected = LayoutModelRegistry.CpuSupportsInt8Safely ? LayoutModelRegistry.HeronInt8 : LayoutModelRegistry.Heron;
        Assert.Equal(cpuExpected.Id, LayoutModelRegistry.DefaultFor(AcceleratorPreference.Cpu).Id);
        Assert.Equal(cpuExpected.Id, LayoutModelRegistry.Default.Id);
        Assert.Equal(LayoutModelRegistry.Heron.Id, LayoutModelRegistry.DefaultFor(AcceleratorPreference.Gpu).Id);
    }

    [Fact]
    public void CpuCandidates_StartWithWhatResolveReturns()
    {
        foreach (var architecture in Enum.GetValues<LayoutModelArchitecture>())
        {
            var candidates = LayoutModelRegistry.CpuCandidates(architecture);
            Assert.Equal(LayoutModelRegistry.Resolve(architecture, AcceleratorPreference.Cpu), candidates[0]);
            Assert.All(candidates, c => Assert.Equal(architecture, c.Architecture));
        }
    }

    [Fact]
    public void CpuSupportsInt8Safely_AgreesWithTheKernelsFlags()
    {
        // CPUID against an independent reading of the same fact, where there is one.
        if (!OperatingSystem.IsLinux() || !System.Runtime.Intrinsics.X86.X86Base.IsSupported) return;
        var flags = File.ReadLines("/proc/cpuinfo").First(l => l.StartsWith("flags")).Split(' ', '\t');
        Assert.Equal(flags.Contains("avx512_vnni") || flags.Contains("avx_vnni"), LayoutModelRegistry.CpuSupportsInt8Safely);
    }

    [Fact]
    public void DownloadScript_HasEveryModelsUrlAndHash()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "RailReaderCore.slnx"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var script = File.ReadAllText(Path.Combine(dir!, "scripts", "download-model.sh"));
        foreach (var model in LayoutModelRegistry.All)
        {
            Assert.Contains(model.DownloadUrl.Replace("https://huggingface.co/", "$HF/"), script);
            Assert.Contains(model.Sha256!, script);
        }
    }

    [Fact]
    public void Resolve_EveryArchitectureIsHandled()
    {
        // Every enum member must resolve for both accelerators without throwing --
        // regression guard for adding a new architecture without updating Resolve.
        foreach (LayoutModelArchitecture architecture in Enum.GetValues<LayoutModelArchitecture>())
        {
            LayoutModelRegistry.Resolve(architecture, AcceleratorPreference.Cpu);
            LayoutModelRegistry.Resolve(architecture, AcceleratorPreference.Gpu);
        }
    }
}
