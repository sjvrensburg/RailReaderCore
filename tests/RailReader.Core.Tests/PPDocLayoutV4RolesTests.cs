using RailReader.Core.Analysis;
using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

public class PPDocLayoutV4RolesTests
{
    /// <summary>
    /// <c>id2label</c> from <c>PaddlePaddle/PP-DocLayoutV4_safetensors</c>'s config.json
    /// (revision 129c3f7a). If upstream changes its labels, this fails and the shared
    /// table must be split from <see cref="PPDocLayoutV3Roles"/>.
    /// </summary>
    private static readonly string[] UpstreamLabels =
    [
        "abstract", "algorithm", "aside_text", "chart", "content", "display_formula", "doc_title",
        "figure_title", "footer", "footer_image", "footnote", "formula_number", "header", "header_image",
        "image", "inline_formula", "number", "paragraph_title", "reference", "reference_content", "seal",
        "table", "text", "vertical_text", "vision_footnote",
    ];

    [Fact]
    public void Classes_MatchUpstreamLabelsAndIds()
    {
        var classes = PPDocLayoutV4Roles.Classes;
        Assert.Equal(UpstreamLabels, classes.Select(c => c.Name));
        Assert.Equal(Enumerable.Range(0, UpstreamLabels.Length), classes.Select(c => c.Id));
    }

    [Fact]
    public void Capabilities_RasterAt800_WithModelReadingOrder()
    {
        var caps = PPDocLayoutV4Roles.Capabilities;
        Assert.Equal(800, caps.InputSize);
        Assert.True(caps.ProvidesReadingOrder);
        Assert.Same(caps, LayoutAnalyzerFactory.CapabilitiesFor(LayoutModelArchitecture.PPDocLayoutV4));
    }

    [Fact]
    public void Descriptors_AgreeWithCapabilities()
    {
        foreach (var d in new[] { LayoutModelRegistry.PPDocLayoutV4, LayoutModelRegistry.PPDocLayoutV4Int8 })
        {
            Assert.Equal(LayoutModelArchitecture.PPDocLayoutV4, d.Architecture);
            Assert.Equal(PPDocLayoutV4Roles.InputSize, d.RasterInputSize);
            Assert.True(d.ProvidesReadingOrder);
            Assert.NotNull(d.Sha256);
        }
    }
}
