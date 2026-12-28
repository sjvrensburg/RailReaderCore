using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Export;
using RailReader.Renderer.Skia;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>Which layout model a Markdown export loads, given the model files on disk.</summary>
public class MarkdownExportModelSelectionTests
{
    private static LayoutModelDescriptor HeronCpu => LayoutModelRegistry.HeronInt8;

    private static Func<LayoutModelDescriptor, string?> OnDisk(params LayoutModelDescriptor[] present)
        => d => present.Contains(d) ? "/models/" + d.FileName : null;

    private static LayoutModelDescriptor? Pick(LayoutModelArchitecture? requested, params LayoutModelDescriptor[] present)
        => MarkdownExportService.SelectCpuModel(requested, OnDisk(present))?.Descriptor;

    [Fact]
    public void AutomaticPrefersV4ThenV3ThenHeronThenPpS()
    {
        var all = new[] { LayoutModelRegistry.PPDocLayoutS, HeronCpu,
                          LayoutModelRegistry.PPDocLayoutV3, LayoutModelRegistry.PPDocLayoutV4Int8 };
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV4Int8, Pick(null, all));
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV3, Pick(null, all[..3]));
        Assert.Equal(HeronCpu, Pick(null, all[..2]));
        Assert.Equal(LayoutModelRegistry.PPDocLayoutS, Pick(null, all[..1]));
        Assert.Null(Pick(null));
    }

    [Fact]
    public void StockInstallWithOnlyHeronExportsWithHeron()
        // Export used to look for V3 only, and ran without layout on such an install.
        => Assert.Equal(HeronCpu, Pick(null, HeronCpu));

    [Fact]
    public void HeronFp32RunsOnlyWithoutTheInt8File()
    {
        Assert.Equal(LayoutModelRegistry.Heron, Pick(null, LayoutModelRegistry.Heron));
        Assert.Equal(LayoutModelRegistry.HeronInt8, Pick(null, LayoutModelRegistry.Heron, LayoutModelRegistry.HeronInt8));
    }

    [Fact]
    public void RequestedArchitectureWinsWhenPresent()
        => Assert.Equal(HeronCpu,
            Pick(LayoutModelArchitecture.Heron, LayoutModelRegistry.PPDocLayoutV4Int8, HeronCpu));

    [Fact]
    public void MissingRequestedArchitectureFallsBackToAutomaticOrder()
        => Assert.Equal(LayoutModelRegistry.PPDocLayoutV4Int8,
            Pick(LayoutModelArchitecture.PPDocLayoutS, LayoutModelRegistry.PPDocLayoutV4Int8, HeronCpu));

    [Fact]
    public void GpuOnlyFileRunsOnCpu()
    {
        // Only V4's FP32 (GPU) model downloaded: it is still V4, on CPU.
        Assert.Equal(LayoutModelRegistry.PPDocLayoutV4, Pick(null, LayoutModelRegistry.PPDocLayoutV4, HeronCpu));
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

    private sealed class WarnLog : ILogger
    {
        public readonly List<string> Warnings = [];
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message) => Warnings.Add(message);
        public void Error(string message, Exception? ex = null) { }
    }

    [Fact]
    public void UnloadableModelIsSkippedNotThrown()
    {
        // V4 first in the order: a corrupt V4 file must fall through to the next model, not abort.
        var bad = Path.GetTempFileName();
        try
        {
            File.WriteAllText(bad, "not an onnx model");
            var log = new WarnLog();
            var svc = new MarkdownExportService(new SkiaPdfServiceFactory(), log);
            using var analyzer = svc.BuildAnalyzer(AcceleratorPreference.Cpu, null,
                d => d == LayoutModelRegistry.PPDocLayoutV4Int8 || d == LayoutModelRegistry.PPDocLayoutV3 ? bad : null);
            Assert.Null(analyzer); // both candidates on "disk" are unloadable, nothing else installed
            Assert.Contains(log.Warnings, w => w.StartsWith(LayoutModelRegistry.PPDocLayoutV4Int8.DisplayName + " could not be loaded"));
            Assert.Contains(log.Warnings, w => w.StartsWith(LayoutModelRegistry.PPDocLayoutV3.DisplayName + " could not be loaded"));
            Assert.Contains(log.Warnings, w => w.StartsWith("No usable layout model"));
        }
        finally { File.Delete(bad); }
    }

    [Fact]
    public void UndefinedArchitectureIsIgnored()
    {
        var bogus = (LayoutModelArchitecture)99;
        Assert.Equal(MarkdownExportService.AutomaticOrder, MarkdownExportService.CandidateOrder(bogus));
        Assert.Equal(HeronCpu, Pick(bogus, HeronCpu));

        var log = new WarnLog();
        using var analyzer = new MarkdownExportService(new SkiaPdfServiceFactory(), log)
            .BuildAnalyzer(AcceleratorPreference.Cpu, bogus, _ => null);
        Assert.Null(analyzer);
        Assert.Contains(log.Warnings, w => w.StartsWith("Unknown layout model architecture (99)"));
    }
}
