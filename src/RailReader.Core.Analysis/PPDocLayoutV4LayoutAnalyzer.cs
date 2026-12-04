using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using RailReader.Core.Analysis;
using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// PP-DocLayoutV4 layout analyzer (PaddleOCR-VL-1.8's layout model; 25-class,
/// the same table as PP-DocLayoutV3). Runs the ONNX exported from
/// <c>PaddlePaddle/PP-DocLayoutV4_safetensors</c> by <c>tools/v4-probe/export_v4.py</c>.
///
/// <para>
/// <b>Input.</b> <c>pixel_values</c> float32 <c>[1,3,800,800]</c>, RGB in [0, 1],
/// no mean/std. The page is <em>stretched</em> to 800×800 — aspect ratio not
/// preserved, as the model was trained. Do not letterbox it the way
/// <see cref="LayoutAnalyzer"/> does for V3: a letterboxed page is out of
/// distribution for V4 and splits reference lists into per-entry blocks. Callers
/// rasterise at <see cref="PPDocLayoutV4Roles.InputSize"/> longest edge, as for
/// V3; this analyzer resizes that raster with the Pillow-exact
/// <see cref="BilinearResampler"/>.
/// </para>
///
/// <para>
/// <b>Outputs</b>, read by name: <c>logits</c> <c>[1,Q,25]</c> (sigmoid per
/// class), <c>pred_boxes</c> <c>[1,Q,10]</c> (<c>[cx, cy, dx1, dy1 … dx4, dy4]</c>
/// normalised; corner k = centre + offset − 0.5, order TL, TR, BR, BL),
/// <c>relative_order_logits</c> and <c>successor_order_logits</c> <c>[1,Q,Q]</c>.
/// The export's fifth output, <c>warp_params</c> <c>[1,5]</c> (rectifying roll °,
/// quadrant confidence, shear °, kx, ky), becomes <see cref="PageAnalysis.Geometry"/>
/// when the model has it; see <see cref="PageRectifier"/> for what to do with it.
/// It is the only output the stretch to a square changes the meaning of, and
/// <see cref="PageRectifier"/> undoes that stretch.
/// </para>
///
/// <para>
/// <b>Reading order</b> is decoded outside the graph by <see cref="D2RoDecoder"/>,
/// over every query above the confidence threshold — before NMS, as upstream
/// does, since a suppressed duplicate can carry the successor edge that links
/// two chains. Each block's <see cref="LayoutBlock.Order"/> is its rank;
/// <see cref="ModelOrderResolver"/> renumbers the survivors densely.
/// </para>
///
/// <para>
/// <b>Quads.</b> V4 regresses each block's four corners directly, so
/// <see cref="LayoutBlock.Quad"/> needs no mask fitting and no
/// corroboration step (cf. <see cref="MaskQuadExtractor.SnapUncorroboratedTilts"/>
/// for V3): measured on upright pages, the top-edge tilt has p90 0.05°. A tilt
/// under <see cref="QuadSnapDegrees"/> snaps to the axis-aligned box, keeping
/// the "upright page ⇒ axis-aligned quads" contract V3 consumers rely on.
/// </para>
/// </summary>
public sealed class PPDocLayoutV4LayoutAnalyzer : ILayoutAnalyzer
{
    private const int ModelInputSize = PPDocLayoutV4Roles.ModelInputSize;
    private const int BoxCoords = 10;

    /// <summary>A quad whose top edge tilts less than this (degrees) is reported as its axis-aligned box.</summary>
    internal const float QuadSnapDegrees = 0.2f;

    internal const string InputName = "pixel_values";
    private static readonly string[] OutputNames =
        ["logits", "pred_boxes", "relative_order_logits", "successor_order_logits"];
    private static readonly string[] OutputNamesWithGeometry = [.. OutputNames, GeometryOutputName];

    /// <summary>Page geometry output; absent from an export made without the geometry head.</summary>
    internal const string GeometryOutputName = "warp_params";
    private const int GeometryValues = 5;

    private readonly InferenceSession _session;
    private readonly bool _hasGeometry;
    private readonly LayoutModelCapabilities _capabilities;
    private readonly LayoutDetectionTuning _tuning;
    private float[]? _chwBuffer;

    public LayoutModelCapabilities Capabilities => _capabilities;

    /// <summary>
    /// Optional hook to customise the ONNX <see cref="SessionOptions"/> before
    /// the inference session is created — e.g. capping <c>IntraOpNumThreads</c>
    /// for a low-core target or registering a hardware execution provider.
    /// Invoked once per analyzer construction, after the defaults are applied.
    /// Null (the default) leaves the session at its built-in configuration.
    /// </summary>
    public static Action<SessionOptions>? ConfigureSession;

    static PPDocLayoutV4LayoutAnalyzer() => OnnxRuntimeInitializer.Ensure();

    /// <summary>
    /// Loads a PP-DocLayoutV4 ONNX export (FP32 or the backbone-INT8 variant).
    /// Throws <see cref="ArgumentException"/> if the file lacks the V4 input or
    /// outputs — e.g. a V3 or Heron model handed to the wrong analyzer.
    /// </summary>
    /// <param name="modelPath">Path to <c>PP-DocLayoutV4.onnx</c> or <c>PP-DocLayoutV4-int8.onnx</c>.</param>
    /// <param name="capabilities">
    /// Optional capability override. Defaults to <see cref="PPDocLayoutV4Roles.Capabilities"/>.
    /// </param>
    /// <param name="tuning">
    /// Optional detection-threshold override — confidence, NMS IoU, minimum detection
    /// size; see <see cref="LayoutDetectionTuning"/>.
    /// </param>
    public PPDocLayoutV4LayoutAnalyzer(string modelPath, LayoutModelCapabilities? capabilities = null,
        LayoutDetectionTuning? tuning = null)
    {
        _capabilities = capabilities ?? PPDocLayoutV4Roles.Capabilities;
        _tuning = tuning ?? LayoutDetectionTuning.Default;

        // ORT copies the options into the session at creation, so the native
        // handle is safe to dispose immediately (and on constructor throw).
        using var opts = AnalyzerSessionOptions.Create(ConfigureSession);
        _session = new InferenceSession(modelPath, opts);

        var missing = OutputNames.Where(n => !_session.OutputMetadata.ContainsKey(n)).ToList();
        if (!_session.InputMetadata.ContainsKey(InputName)) missing.Insert(0, $"input '{InputName}'");
        if (missing.Count > 0)
        {
            _session.Dispose();
            throw new ArgumentException(
                $"'{modelPath}' is not a PP-DocLayoutV4 export: missing {string.Join(", ", missing)}. " +
                $"Inputs: {string.Join(", ", _session.InputNames)}; outputs: {string.Join(", ", _session.OutputNames)}.",
                nameof(modelPath));
        }

        _hasGeometry = _session.OutputMetadata.ContainsKey(GeometryOutputName);
        RailReaderLogging.Logger.Debug($"[PP-V4 ONNX] Input names: {string.Join(", ", _session.InputNames)}");
        RailReaderLogging.Logger.Debug($"[PP-V4 ONNX] Output names: {string.Join(", ", _session.OutputNames)}");
    }

    public PageAnalysis RunAnalysis(byte[] rgbBytes, int pxW, int pxH, double pageW, double pageH,
        IReadOnlyList<CharBox>? charBoxes = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var chwData = PreprocessImage(rgbBytes, pxW, pxH, ref _chwBuffer);
        ct.ThrowIfCancellationRequested();

        var image = new DenseTensor<float>(chwData, new[] { 1, 3, ModelInputSize, ModelInputSize });
        List<NamedOnnxValue> inputs = [NamedOnnxValue.CreateFromTensor(InputName, image)];

        using var results = _session.Run(inputs, _hasGeometry ? OutputNamesWithGeometry : OutputNames);

        DenseTensor<float> Output(string name) =>
            results.First(r => r.Name == name).AsTensor<float>() as DenseTensor<float>
            ?? throw new InvalidOperationException($"PP-DocLayoutV4 output '{name}' is not a dense float tensor.");

        var logits = Output("logits");
        var boxes = Output("pred_boxes");
        var relative = Output("relative_order_logits");
        var successor = Output("successor_order_logits");

        int queries = logits.Dimensions[1];
        int classes = logits.Dimensions[2];
        if (boxes.Dimensions[1] != queries || boxes.Dimensions[2] != BoxCoords
            || relative.Dimensions[1] != queries || relative.Dimensions[2] != queries
            || successor.Dimensions[1] != queries || successor.Dimensions[2] != queries)
            throw new InvalidOperationException(
                $"Unexpected PP-DocLayoutV4 output shapes: logits [{string.Join(",", logits.Dimensions.ToArray())}], " +
                $"pred_boxes [{string.Join(",", boxes.Dimensions.ToArray())}], " +
                $"order [{string.Join(",", relative.Dimensions.ToArray())}].");

        var blocks = BuildBlocks(logits.Buffer.Span, boxes.Buffer.Span, relative.Buffer.Span,
            successor.Buffer.Span, queries, classes, pxW, pxH, pageW, pageH,
            Capabilities.Classes, _tuning);

        LayoutAnalyzer.Nms(blocks, _tuning.NmsIouThreshold);
        LayoutAnalyzer.SuppressNestedBlocks(blocks);

        PageGeometry? geometry = null;
        if (_hasGeometry && results.FirstOrDefault(r => r.Name == GeometryOutputName)?.AsTensor<float>() is { } warp)
            geometry = ReadGeometry(warp.ToArray());

        return new PageAnalysis { Blocks = blocks, PageWidth = pageW, PageHeight = pageH, Geometry = geometry };
    }

    /// <summary>
    /// <c>warp_params</c>' five values as a <see cref="PageGeometry"/>, or null when there are
    /// fewer. (Upstream pads a two-value (roll, conf) output from older models with zeros;
    /// no published V4 export has one, so it is not special-cased.)
    /// </summary>
    internal static PageGeometry? ReadGeometry(ReadOnlySpan<float> warp) =>
        warp.Length < GeometryValues ? null : new PageGeometry(warp[0], warp[1], warp[2], warp[3], warp[4]);

    /// <summary>
    /// Turns the raw outputs (batch dimension dropped) into blocks: picks each
    /// query's best class, keeps queries scoring at least the confidence
    /// threshold, decodes their reading order, then builds the box, quad and
    /// role of each. Pixmap pixels map to page points by
    /// <paramref name="pageW"/>/<paramref name="pxW"/> and
    /// <paramref name="pageH"/>/<paramref name="pxH"/>. Blocks come back
    /// before NMS.
    /// </summary>
    internal static List<LayoutBlock> BuildBlocks(
        ReadOnlySpan<float> logits, ReadOnlySpan<float> boxes,
        ReadOnlySpan<float> relative, ReadOnlySpan<float> successor,
        int queries, int classes,
        int pxW, int pxH, double pageW, double pageH,
        IReadOnlyList<LayoutClassDescriptor> classTable, LayoutDetectionTuning tuning)
    {
        // Candidates in ascending query order — the decoder's index order.
        var kept = new List<(int Query, int ClassId, float Score)>();
        for (int q = 0; q < queries; q++)
        {
            int bestClass = 0;
            float bestLogit = float.NegativeInfinity;
            for (int c = 0; c < classes; c++)
            {
                float v = logits[q * classes + c];
                if (v > bestLogit) { bestLogit = v; bestClass = c; }
            }
            float score = 1f / (1f + MathF.Exp(-bestLogit));
            if (score >= tuning.ConfidenceThreshold)
                kept.Add((q, bestClass, score));
        }

        var blocks = new List<LayoutBlock>(kept.Count);
        if (kept.Count == 0) return blocks;

        int n = kept.Count;
        var subRelative = new float[n * n];
        var subSuccessor = new float[n * n];
        for (int a = 0; a < n; a++)
        {
            int rowOffset = kept[a].Query * queries;
            for (int b = 0; b < n; b++)
            {
                subRelative[a * n + b] = relative[rowOffset + kept[b].Query];
                subSuccessor[a * n + b] = successor[rowOffset + kept[b].Query];
            }
        }
        var ranks = D2RoDecoder.Decode(subRelative, subSuccessor, n);

        float mapScaleX = pxW > 0 ? (float)(pageW / pxW) : 1f;
        float mapScaleY = pxH > 0 ? (float)(pageH / pxH) : 1f;
        Span<float> xs = stackalloc float[4];
        Span<float> ys = stackalloc float[4];

        for (int k = 0; k < n; k++)
        {
            var (query, classId, score) = kept[k];
            DecodeCorners(boxes.Slice(query * BoxCoords, BoxCoords), pxW, pxH, xs, ys);

            float xmin = Min4(xs), ymin = Min4(ys), xmax = Max4(xs), ymax = Max4(ys);
            if (!LayoutAnalyzer.TryBuildBlock(classId, score, xmin, ymin, xmax, ymax,
                    pxW, pxH, mapScaleX, mapScaleY, classTable, ranks[k], tuning, out var block))
                continue;

            var quad = new BlockQuad(
                new PointF(Math.Clamp(xs[0], 0, pxW) * mapScaleX, Math.Clamp(ys[0], 0, pxH) * mapScaleY),
                new PointF(Math.Clamp(xs[1], 0, pxW) * mapScaleX, Math.Clamp(ys[1], 0, pxH) * mapScaleY),
                new PointF(Math.Clamp(xs[2], 0, pxW) * mapScaleX, Math.Clamp(ys[2], 0, pxH) * mapScaleY),
                new PointF(Math.Clamp(xs[3], 0, pxW) * mapScaleX, Math.Clamp(ys[3], 0, pxH) * mapScaleY));
            block.Quad = MathF.Abs(quad.AngleDegrees) < QuadSnapDegrees
                ? BlockQuad.FromBBox(block.BBox)
                : quad;
            blocks.Add(block);
        }

        return blocks;
    }

    /// <summary>
    /// Corners in pixmap pixels from one <c>pred_boxes</c> row. Coordinates are
    /// normalised to the stretched canvas, so scaling x by <paramref name="pxW"/>
    /// and y by <paramref name="pxH"/> also undoes the stretch.
    /// </summary>
    internal static void DecodeCorners(ReadOnlySpan<float> row, int pxW, int pxH, Span<float> xs, Span<float> ys)
    {
        float cx = row[0], cy = row[1];
        for (int i = 0; i < 4; i++)
        {
            xs[i] = (cx + row[2 + 2 * i] - 0.5f) * pxW;
            ys[i] = (cy + row[3 + 2 * i] - 0.5f) * pxH;
        }
    }

    private static float Min4(ReadOnlySpan<float> v) => MathF.Min(MathF.Min(v[0], v[1]), MathF.Min(v[2], v[3]));
    private static float Max4(ReadOnlySpan<float> v) => MathF.Max(MathF.Max(v[0], v[1]), MathF.Max(v[2], v[3]));

    /// <summary>
    /// Stretches an HWC RGB byte buffer to 800×800 (Pillow-exact bilinear,
    /// uint8-quantised like Pillow's output) and packs it as CHW floats in
    /// [0, 1]. Reuses <paramref name="buffer"/>; a degenerate source gives black.
    /// </summary>
    internal static float[] PreprocessImage(byte[] rgbBytes, int srcW, int srcH, ref float[]? buffer)
    {
        int pixelCount = ModelInputSize * ModelInputSize;
        if (buffer is null || buffer.Length != 3 * pixelCount)
            buffer = new float[3 * pixelCount];

        if (srcW <= 0 || srcH <= 0)
        {
            Array.Clear(buffer);
            return buffer;
        }

        var sink = new UnitFloatChwSink(buffer, pixelCount);
        BilinearResampler.Resize(rgbBytes, srcW, srcH, ModelInputSize, ref sink);
        return buffer;
    }

    /// <summary>Output stage: round-and-clamp to uint8 (as Pillow would), then scale to [0, 1].</summary>
    private readonly struct UnitFloatChwSink(float[] buffer, int pixelCount) : BilinearResampler.IPixelSink
    {
        public void Write(int dstIdx, float r, float g, float b)
        {
            buffer[dstIdx] = RoundClamp(r) / 255f;
            buffer[pixelCount + dstIdx] = RoundClamp(g) / 255f;
            buffer[2 * pixelCount + dstIdx] = RoundClamp(b) / 255f;
        }

        private static int RoundClamp(float v)
        {
            int i = (int)(v + 0.5f);
            return i < 0 ? 0 : i > 255 ? 255 : i;
        }
    }

    public void Dispose() => _session.Dispose();
}
