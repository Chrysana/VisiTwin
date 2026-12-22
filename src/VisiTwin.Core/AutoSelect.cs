namespace VisiTwin.Core;

public sealed record AutoSelectOptions(bool LowerResolution = true, bool Uncompressed = true, bool SmallerFile = true);

public static class AutoSelect
{
    static readonly HashSet<string> Uncompressed = ["BMP", "DIB", "TIF", "TIFF", "TGA", "PCX"];

    static readonly HashSet<string> Raw = ["DNG", "CR2", "CR3", "NEF", "ARW", "ORF", "RW2", "RAF", "PEF", "SRW"];

    /// <summary>
    /// Chooses which pictures of a group to mark for removal. Two promises: something is always kept, and a picture is only marked if
    /// it was matched directly with one that is kept.
    /// </summary>
    public static List<ImageRecord> Choose(DuplicateGroup group, AutoSelectOptions o, Func<ImageRecord, bool>? isProtected = null)
    {
        isProtected ??= _ => false;
        var best = group.Members.OrderByDescending(isProtected);
        // A camera RAW file holds more than any JPEG made from it, whatever the sizes say
        best = best.ThenByDescending(r => Raw.Contains(r.Format));
        if (o.LowerResolution) best = best.ThenByDescending(r => r.Pixels);
        if (o.Uncompressed) best = best.ThenBy(r => Uncompressed.Contains(r.Format));
        if (o.SmallerFile) best = best.ThenByDescending(r => r.FileSize);
        // then folder priority; then the oldest file, and the shortest path, which is usually the one without "copy (2)"
        best = best.ThenBy(r => r.Root).ThenBy(r => r.ModifiedTicks).ThenBy(r => r.Path.Length).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase);
        var keep = new List<ImageRecord>(); var mark = new List<ImageRecord>();
        foreach (var r in best)
            if (!isProtected(r) && keep.Any(k => group.DirectMatch(k, r))) mark.Add(r); else keep.Add(r);
        return mark;
    }
}
