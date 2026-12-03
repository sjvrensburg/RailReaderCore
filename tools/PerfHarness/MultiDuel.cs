using System.Diagnostics;
using RailReader.Core.Analysis;
using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Renderer.Skia;

namespace PerfHarness;

/// <summary>
/// Paired, interleaved N-way timing of layout analyzers (generalises <see cref="Duel"/>).
/// For every page each analyzer runs back-to-back, and the order rotates each round, so
/// frequency ramps and contention spikes hit every analyzer equally. Reports min / median /
/// max ms per page and each analyzer's paired median ratio against the first one.
/// Each analyzer gets its own raster at its advertised input size, as AnalysisWorker does.
/// </summary>
internal static class MultiDuel
{
    public static void Run(IReadOnlyList<string> pdfs, IReadOnlyList<(string Label, LayoutModelArchitecture Arch, string Model)> specs,
        int pagesPerPdf, int rounds)
    {
        var factory = new SkiaPdfServiceFactory();
        var textService = factory.CreatePdfTextService();
        var analyzers = specs.Select(s => LayoutAnalyzerFactory.Create(s.Arch, s.Model)).ToList();
        try
        {
            // inputs[page][analyzer]
            var inputs = new List<(byte[] Rgb, int W, int H, double PW, double PH, IReadOnlyList<CharBox> C)[]>();
            foreach (var pdf in pdfs)
            {
                var svc = factory.CreatePdfService(pdf);
                for (int p = 0; p < Math.Min(pagesPerPdf, svc.PageCount); p++)
                {
                    var (pw, ph) = svc.GetPageSize(p);
                    IReadOnlyList<CharBox> chars = textService.ExtractPageText(svc.PdfBytes, p).CharBoxes;
                    inputs.Add(analyzers.Select(a =>
                    {
                        var (rgb, w, h) = svc.RenderPagePixmap(p, a.Capabilities.InputSize);
                        return (rgb, w, h, pw, ph, chars);
                    }).ToArray());
                }
            }

            int k = analyzers.Count;
            void RunOne(int a, int page)
            {
                var x = inputs[page][a];
                analyzers[a].RunAnalysis(x.Rgb, x.W, x.H, x.PW, x.PH, x.C);
            }
            for (int a = 0; a < k; a++) { RunOne(a, 0); RunOne(a, Math.Min(1, inputs.Count - 1)); }

            var times = new List<double>[k];
            for (int a = 0; a < k; a++) times[a] = [];
            for (int round = 0; round < rounds; round++)
                for (int page = 0; page < inputs.Count; page++)
                    for (int j = 0; j < k; j++)
                    {
                        int a = (j + round + page) % k;
                        long t0 = Stopwatch.GetTimestamp();
                        RunOne(a, page);
                        times[a].Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
                    }

            Console.WriteLine($"MULTIDUEL pdfs={pdfs.Count} pages={inputs.Count} rounds={rounds} nproc={Environment.ProcessorCount} loadavg={File.ReadAllText("/proc/loadavg").Trim()}");
            Console.WriteLine($"{"analyzer",-14}{"min",9}{"median",9}{"max",9}{"ratio/" + specs[0].Label,16}  (ms/pg; ratio = paired median of this/first)");
            for (int a = 0; a < k; a++)
            {
                var s = times[a].OrderBy(t => t).ToList();
                var ratios = times[a].Zip(times[0], (t, b) => t / b).OrderBy(r => r).ToList();
                Console.WriteLine($"{specs[a].Label,-14}{s[0],9:F1}{Median(s),9:F1}{s[^1],9:F1}{Median(ratios),16:F3}");
            }
        }
        finally
        {
            foreach (var a in analyzers) a.Dispose();
        }
    }

    private static double Median(List<double> sorted)
    {
        int c = sorted.Count;
        return c % 2 == 1 ? sorted[c / 2] : (sorted[c / 2 - 1] + sorted[c / 2]) / 2.0;
    }
}
