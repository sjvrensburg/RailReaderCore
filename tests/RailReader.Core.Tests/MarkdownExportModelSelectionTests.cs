using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Export;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>Which layout model a Markdown export loads, given the model files on disk.</summary>
public class MarkdownExportModelSelectionTests
{
    private static Func<LayoutModelDescriptor, string?> OnDisk(params LayoutModelDescriptor[] present)
        => d => present.Contains(d) ? "/models/" + d.FileName : null;

    private static LayoutModelDescriptor? Pick(LayoutModelArchitecture? requested, params LayoutModelDescriptor[] present)
        => MarkdownExportService.SelectCpuModel(requested, OnDisk(present))?.Descriptor;

    [Fact]
    public void AutomaticPrefersV4ThenV3ThenHeronThenPpS()
    {
        var all = new[] { LayoutModelRegistry.PPDocLayoutS, LayoutModelRegistry.HeronInt8,
                          LayoutModelRegistry.PPDocLayoutV3, LayoutModelRegistry.PPDocLayoutV4Int8 };
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV4Int8, Pick(null, all));
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV3, Pick(null, all[..3]));
        Assert.Equal(LayoutModelRegistry.HeronInt8, Pick(null, all[..2]));
        Assert.Equal(LayoutModelRegistry.PPDocLayoutS, Pick(null, all[..1]));
        Assert.Null(Pick(null));
    }

    [Fact]
    public void StockInstallWithOnlyHeronExportsWithHeron()
        // Export used to look for V3 only, and ran without layout on such an install.
        => Assert.Equal(LayoutModelRegistry.HeronInt8, Pick(null, LayoutModelRegistry.HeronInt8));

    [Fact]
    public void RequestedArchitectureWinsWhenPresent()
        => Assert.Equal(LayoutModelRegistry.HeronInt8,
            Pick(LayoutModelArchitecture.Heron, LayoutModelRegistry.PPDocLayoutV4Int8, LayoutModelRegistry.HeronInt8));

    [Fact]
    public void MissingRequestedArchitectureFallsBackToAutomaticOrder()
        => Assert.Equal(LayoutModelRegistry.PPDocLayoutV4Int8,
            Pick(LayoutModelArchitecture.PPDocLayoutS, LayoutModelRegistry.PPDocLayoutV4Int8, LayoutModelRegistry.HeronInt8));

    [Fact]
    public void GpuOnlyFileRunsOnCpu()
    {
        // Only V4's FP32 (GPU) model downloaded: it is still V4, on CPU.
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV4, Pick(null, LayoutModelRegistry.PPDocLayoutV4, LayoutModelRegistry.HeronInt8));
        // INT8 preferred when both are there.
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV4Int8,
            Pick(null, LayoutModelRegistry.PPDocLayoutV4, LayoutModelRegistry.PPDocLayoutV4Int8));
    }

    [Fact]
    public void CandidateOrderPutsRequestedFirstWithoutDuplicates()
    {
        var order = MarkdownExportService.CandidateOrder(LayoutModelArchitecture.Heron).ToArray();
        Assert.Equal(LayoutModelArchitecture.Heron, order[0]);
        Assert.Equal(order.Length, order.Distinct().Count());
        Assert.Equal(MarkdownExportService.AutomaticOrder.Order(), order.Order());
    }
}
