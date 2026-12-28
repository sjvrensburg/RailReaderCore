using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// Gives a line of prose back the words beside its formula (#268).
///
/// <para>
/// For a short line between display equations ("where Δ = πᵢⱼ − πᵢπⱼ and"), a layout model often returns a
/// box around the formula and none around the line. The <see cref="BlockRole.InlineMath"/> block then stands
/// alone and the words beside it are in no block, so nothing reads or exports them. Such a block becomes a
/// <see cref="BlockRole.Text"/> block over the whole line.
/// </para>
/// <para>
/// Only words that are in no block and directly beside the formula count. A formula with no such words, alone
/// on its line or inside a paragraph's block, stays as it is. So does one whose line runs on into another
/// block's text: the line is that block's, and its box only misses a part of it.
/// </para>
/// </summary>
internal static class InlineMathLines
{
    /// <summary>Widest space between a formula and the words beside it, or between two of those words, as a
    /// multiple of the text height.</summary>
    internal const float MaxGap = 2.5f;

    /// <summary>Glyphs needed beside a formula. A full stop or comma alone is the formula's own.</summary>
    internal const int MinGlyphs = 2;

    /// <summary>
    /// Grows the formula blocks that have words beside them. <paramref name="blocks"/> must be in reading order;
    /// if blocks are merged, the rest are renumbered so <see cref="LayoutBlock.Order"/> equals the index.
    /// </summary>
    internal static void Apply(List<LayoutBlock> blocks, IReadOnlyList<CharBox>? charBoxes)
    {
        if (charBoxes is not { Count: > 0 } || !blocks.Exists(b => b.Role == BlockRole.InlineMath)) return;

        var free = new List<CharBox>();
        var owned = new List<CharBox>();   // in a block of running text
        foreach (var c in charBoxes)
        {
            if (c.Right <= c.Left || c.Bottom <= c.Top) continue;
            if (!blocks.Exists(b => Holds(b.BBox, c))) free.Add(c);
            else if (blocks.Exists(b => IsRunningText(b.Role) && Holds(b.BBox, c))) owned.Add(c);
        }

        bool merged = false;
        for (int i = 0; i < blocks.Count && free.Count > 0; i++)
        {
            if (blocks[i].Role != BlockRole.InlineMath) continue;
            var line = blocks[i].BBox;
            float top = line.Y, bottom = line.Y + line.H;
            var row = free.FindAll(c => MidY(c) >= top && MidY(c) <= bottom);
            if (row.Count == 0) continue;
            float gap = MaxGap * LineDetector.MedianTextHeight([.. row.Select(c => c.Bottom - c.Top).Order()]);

            var words = new List<CharBox>();
            var formulas = new List<LayoutBlock>();
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var c in row)
                {
                    if (words.Contains(c) || !IsNear(BoxOf(c))) continue;
                    words.Add(c);
                    line = Union(line, BoxOf(c));
                    grew = true;
                }
                // The line's other formulas have boxes of their own.
                for (int j = 0; j < blocks.Count; j++)
                {
                    var f = blocks[j];
                    if (j == i || f.Role != BlockRole.InlineMath || formulas.Contains(f) || !IsNear(f.BBox)) continue;
                    if (Math.Min(line.Y + line.H, f.BBox.Y + f.BBox.H) - Math.Max(line.Y, f.BBox.Y) < Math.Min(line.H, f.BBox.H) / 2) continue;
                    formulas.Add(f);
                    line = Union(line, f.BBox);
                    grew = true;
                }
            }
            if (words.Count < MinGlyphs) continue;
            // Level with the words, so that the lines above and below a tall formula don't count.
            float level = words.Select(MidY).Order().ElementAt(words.Count / 2);
            if (owned.Exists(c => c.Top < level && c.Bottom > level && IsNear(BoxOf(c))
                    && (c.Left < line.X || c.Right > line.X + line.W))) continue;

            var block = blocks[i];
            block.BBox = line;
            block.Quad = null;
            block.Role = BlockRole.Text;
            block.IsFormulaLine = true;
            block.ClassId = blocks.Find(b => b.Role == BlockRole.Text && b != block)?.ClassId ?? block.ClassId;
            free.RemoveAll(words.Contains);
            if (formulas.Count == 0) continue;
            blocks.RemoveAll(formulas.Contains);
            i = blocks.IndexOf(block);
            merged = true;

            bool IsNear(BBox b) => b.X - (line.X + line.W) <= gap && line.X - (b.X + b.W) <= gap;
        }

        if (merged)
            for (int i = 0; i < blocks.Count; i++)
                blocks[i].Order = i;
    }

    private static bool IsRunningText(BlockRole role) => role is
        BlockRole.Text or BlockRole.Reference or BlockRole.Footnote or BlockRole.Aside or BlockRole.Caption;

    private static BBox BoxOf(in CharBox c) => new(c.Left, c.Top, c.Right - c.Left, c.Bottom - c.Top);

    private static float MidY(CharBox c) => (c.Top + c.Bottom) * 0.5f;

    private static bool Holds(BBox b, in CharBox c)
    {
        float x = (c.Left + c.Right) * 0.5f, y = MidY(c);
        return x >= b.X && x <= b.X + b.W && y >= b.Y && y <= b.Y + b.H;
    }

    private static BBox Union(BBox a, BBox b)
    {
        float x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new BBox(x, y, Math.Max(a.X + a.W, b.X + b.W) - x, Math.Max(a.Y + a.H, b.Y + b.H) - y);
    }
}
