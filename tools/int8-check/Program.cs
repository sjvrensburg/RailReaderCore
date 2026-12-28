using System.IO.Compression;
using RailReader.Core.Analysis;
using RailReader.Core.Models;
using RailReader.Core.Services;

// Do the INT8 layout models find what is on a known page, on this CPU (#243)?
//   Int8Check <modelDir> [--expect-no-vnni]
// The page (page.gray.gz, from gen_page.py) has 3 display equations, a title, 3 headings and 1 figure
// with a caption. With --expect-no-vnni the CPU must lack VNNI, and Heron INT8 with ONNX Runtime's
// exact mode forced off must fail: if it passed, the page could no longer show the fault.
const int W = 618, H = 800;

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: Int8Check <modelDir> [--expect-no-vnni]");
    return 2;
}
bool expectNoVnni = args.Contains("--expect-no-vnni");
Console.WriteLine($"VNNI: {LayoutModelRegistry.CpuSupportsInt8Safely}");
if (expectNoVnni && LayoutModelRegistry.CpuSupportsInt8Safely)
{
    Console.WriteLine("FAIL: this CPU has VNNI");
    return 1;
}

var grey = new byte[W * H];
using (var gz = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "page.gray.gz")), CompressionMode.Decompress))
    gz.ReadExactly(grey);
var rgb = new byte[grey.Length * 3];
for (int i = 0; i < rgb.Length; i++) rgb[i] = grey[i / 3];

bool ok = Finds(LayoutModelRegistry.HeronInt8, "") & Finds(LayoutModelRegistry.PPDocLayoutV4Int8, "");
if (expectNoVnni)
{
    HeronLayoutAnalyzer.ConfigureSession = o => o.AddSessionConfigEntry("session.x64quantprecision", "0");
    if (Finds(LayoutModelRegistry.HeronInt8, " (exact mode off; must fail)"))
    {
        Console.WriteLine("FAIL: the page does not show the fault any more, so this check proves nothing");
        ok = false;
    }
}
Console.WriteLine(ok ? "INT8CHECK PASSED" : "INT8CHECK FAILED");
return ok ? 0 : 1;

bool Finds(LayoutModelDescriptor model, string note)
{
    using var analyzer = LayoutAnalyzerFactory.Create(model, Path.Combine(args[0], model.FileName));
    var blocks = analyzer.RunAnalysis(rgb, W, H, W, H).Blocks;
    int Count(BlockRole role) => blocks.Count(b => b.Role == role);
    int maths = Count(BlockRole.DisplayMath), title = Count(BlockRole.Title), heading = Count(BlockRole.Heading),
        figure = Count(BlockRole.Figure) + Count(BlockRole.Chart), caption = Count(BlockRole.Caption);
    bool good = maths == 3 && title + heading >= 4 && figure == 1 && caption == 1;
    Console.WriteLine($"{(good ? "ok  " : "MISS")} {model.Id}{note}: {maths} equations, {title} title, {heading} headings, "
        + $"{figure} figure, {caption} caption, {blocks.Count} blocks");
    return good;
}
