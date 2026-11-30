using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Core.Vlm.Anthropic;

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: vlm-aot-probe <base-url> [model]");
    return 2;
}

var config = new VlmEndpointConfig(args[0], args.Length > 1 ? args[1] : "claude-sonnet-5-5", "probe-key")
{
    Provider = VlmProvider.Anthropic,
};
var client = new AnthropicVlmClient();
byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

string? test = await client.TestConnectionAsync(config);
Console.WriteLine($"test-connection: {test ?? "ok"}");

var plain = await client.DescribeBlockAsync(png, VlmService.BlockAction.LaTeX, config);
Console.WriteLine($"describe: text={plain.Text ?? "<null>"} error={plain.Error ?? "<none>"}");

var structured = await client.DescribeBlockAsync(png, VlmService.BlockAction.LaTeX, config, structuredOutput: true);
Console.WriteLine($"structured: text={structured.Text ?? "<null>"} error={structured.Error ?? "<none>"}");

return test == null && plain.Text != null && plain.Error == null
    && structured.Text != null && structured.Error == null ? 0 : 1;
