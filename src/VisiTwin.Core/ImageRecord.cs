namespace VisiTwin.Core;

/// <summary>Everything the matcher knows about one file. Width and Height are as displayed (EXIF rotation applied).</summary>
public sealed class ImageRecord
{
    public required string Path { get; set; }
    public long FileSize { get; init; }
    public long ModifiedTicks { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string Format { get; init; } = "";
    public int Frames { get; init; } = 1;
    public UInt128 ContentHash { get; init; }
    public byte[] Grid { get; init; } = [];
    /// <summary>Position in the scan list of the folder this file came from; lower is higher priority.</summary>
    public int Root { get; set; }
    /// <summary>Order of discovery in the current scan.</summary>
    public int Index { get; internal set; }

    public long Pixels => (long)Width * Height;
    public bool Animated => Frames > 1;
}
