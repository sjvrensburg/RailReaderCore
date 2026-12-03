using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
// args: model.onnx input.f32 (1x3x800x800 raw float32) ref.f32 (python ORT logits, 1x300x25)
var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = 4,
    InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, EnableCpuMemArena = false,
    LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
using var s = new InferenceSession(args[0], opts);
Console.WriteLine($"ORT {OrtEnv.Instance().GetVersionString()} inputs={string.Join(",", s.InputMetadata.Select(kv => $"{kv.Key}[{string.Join("x", kv.Value.Dimensions)}]"))}");
Console.WriteLine("outputs=" + string.Join(",", s.OutputMetadata.Select(kv => $"{kv.Key}[{string.Join("x", kv.Value.Dimensions)}]")));
var bytes = File.ReadAllBytes(args[1]); var x = new float[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, x, 0, bytes.Length);
var input = new DenseTensor<float>(x, new[] { 1, 3, 800, 800 });
using var r = s.Run(new[] { NamedOnnxValue.CreateFromTensor("pixel_values", input) });
var logits = r.First(o => o.Name == "logits").AsTensor<float>().ToArray();
var warp = r.First(o => o.Name == "warp_params").AsTensor<float>().ToArray();
var rb = File.ReadAllBytes(args[2]); var refl = new float[rb.Length / 4]; Buffer.BlockCopy(rb, 0, refl, 0, rb.Length);
// compare sigmoid scores of the queries that matter (score > 0.3 in python)
double maxd = 0; int n = 0;
for (int i = 0; i < refl.Length; i++) { double p = 1 / (1 + Math.Exp(-refl[i])); if (p < 0.3) continue; n++; maxd = Math.Max(maxd, Math.Abs(p - 1 / (1 + Math.Exp(-logits[i])))); }
var sw = System.Diagnostics.Stopwatch.StartNew(); for (int k = 0; k < 5; k++) s.Run(new[] { NamedOnnxValue.CreateFromTensor("pixel_values", input) }).Dispose();
Console.WriteLine($"scores>0.3: {n}, max |Δscore| vs python ORT = {maxd:E2}; warp=[{string.Join(", ", warp.Select(v => v.ToString("F2")))}]; {sw.ElapsedMilliseconds / 5} ms/run");
