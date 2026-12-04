namespace RailReader.Core.Models;

public sealed class PageAnalysis
{
    public List<LayoutBlock> Blocks { get; set; } = [];
    public double PageWidth { get; set; }
    public double PageHeight { get; set; }

    /// <summary>
    /// The page deformation the layout model predicted (roll, shear, keystone), or null when the
    /// model predicts none — only PP-DocLayoutV4 does. Turn it into a correction with
    /// <see cref="Services.PageRectifier.Plan"/>.
    /// </summary>
    public PageGeometry? Geometry { get; set; }
}
