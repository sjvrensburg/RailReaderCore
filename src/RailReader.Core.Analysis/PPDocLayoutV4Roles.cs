using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailReader.Core.Analysis;

/// <summary>
/// PP-DocLayoutV4's class table and capabilities. V4 keeps PP-DocLayoutV3's
/// 25-class label list with the same ids (upstream <c>config.json</c>
/// <c>id2label</c>, <c>PaddlePaddle/PP-DocLayoutV4_safetensors</c>), so the
/// table — and its role mapping — is shared with <see cref="PPDocLayoutV3Roles"/>.
/// A separate type so the two can diverge if a later V4 release changes its
/// labels; <c>PPDocLayoutV4RolesTests</c> pins the labels to upstream's list.
/// </summary>
public static class PPDocLayoutV4Roles
{
    /// <summary>
    /// Longest-edge raster size the caller renders the page at — the same as
    /// V3, so hosts keep their rasterisation. The analyzer itself resizes that
    /// raster to the model's 800×800 input without preserving the aspect ratio.
    /// </summary>
    public const int InputSize = 800;

    /// <summary>The model's square input size (<c>pixel_values</c> is 1×3×800×800).</summary>
    internal const int ModelInputSize = 800;

    public static IReadOnlyList<LayoutClassDescriptor> Classes => PPDocLayoutV3Roles.Classes;

    public static LayoutModelCapabilities Capabilities { get; } =
        new(InputSize, Classes, ProvidesReadingOrder: true) { ProvidesPageGeometry = true };
}
