using System.Collections.Concurrent;

namespace VisiTwin.Core;

public enum Strictness { Identical, Strict, Basic, Relaxed, Loose }

/// <summary>Two pictures that look alike, by index into the session's list of distinct pictures.</summary>
public readonly record struct Pair(int A, int B, int HashDistance, Difference Difference, float AspectGap, int Orientation)
{
    /// <summary>
    /// Thresholds measured on copies and edits made from real pictures (see docs/how-it-works.md). Basic keeps about 99% of
    /// resized and recompressed copies. Relaxed lets small edits through; Loose also takes variants and slight crops.
    /// </summary>
    public bool Passes(Strictness s) => s switch
    {
        Strictness.Strict => HashDistance <= 8 && Difference.Global <= 5 && Difference.Local <= 3f && AspectGap <= .02f,
        Strictness.Basic => HashDistance <= 12 && Difference.Global <= 14 && Difference.Local <= 4.5f && AspectGap <= .02f,
        Strictness.Relaxed => HashDistance <= 14 && Difference.Global <= 16 && Difference.Local <= 12f && AspectGap <= .03f,
        Strictness.Loose => HashDistance <= Matcher.MaxHashDistance && Difference.Global <= 35 && AspectGap <= Matcher.MaxAspectGap,
        _ => false,
    };
}

public sealed class Matcher
{
    public const int MaxHashDistance = 20;
    public const float MaxAspectGap = .10f;

    // One entry per distinct picture
    ulong[] _a = new ulong[1024], _b = new ulong[1024];
    float[] _aspect = new float[1024];
    byte[][] _grid = new byte[1024][];
    public int Count { get; private set; }

    public int Add(ImageRecord r)
    {
        int i = Count++;
        if (i == _a.Length) { int n = i * 2; Array.Resize(ref _a, n); Array.Resize(ref _b, n); Array.Resize(ref _aspect, n); Array.Resize(ref _grid, n); }
        var h = Signature.Hash(r.Grid);
        (_a[i], _b[i], _aspect[i], _grid[i]) = (h.A, h.B, MathF.Log((float)r.Width / r.Height), r.Grid);
        return i;
    }

    /// <summary>
    /// Compares pictures from..Count with everything before them. Every pair is checked: at two XORs and two bit counts each,
    /// 50,000 pictures take well under a second, so an index would only add ways to miss matches.
    /// </summary>
    public List<Pair> FindPairs(int from, bool turned, CancellationToken ct = default)
    {
        int count = Count; var (ha, hb, aspect, grid) = (_a, _b, _aspect, _grid);
        var found = new ConcurrentBag<List<Pair>>();
        int next = from;
        const int Step = 64;
        Parallel.For(0, Environment.ProcessorCount, new ParallelOptions { CancellationToken = ct }, _ =>
        {
            var list = new List<Pair>();
            for (int start; (start = Interlocked.Add(ref next, Step) - Step) < count && !ct.IsCancellationRequested;)
                for (int i = start; i < Math.Min(start + Step, count); i++)
                    for (int o = 0; o < (turned ? 8 : 1); o++)
                    {
                        byte[] g = Signature.Orient(grid[i], o);
                        var h = o == 0 ? new VisualHash(ha[i], hb[i]) : Signature.Hash(g);
                        float asp = (o & 1) != 0 ? -aspect[i] : aspect[i];
                        for (int j = 0; j < i; j++)
                        {
                            int d = System.Numerics.BitOperations.PopCount(ha[j] ^ h.A) + System.Numerics.BitOperations.PopCount(hb[j] ^ h.B);
                            if (d > MaxHashDistance) continue;
                            float gap = Math.Abs(asp - aspect[j]);
                            if (gap > MaxAspectGap) continue;
                            var p = new Pair(j, i, d, Signature.Compare(g, grid[j]), gap, o);
                            if (p.Passes(Strictness.Loose)) list.Add(p);
                        }
                    }
            found.Add(list);
        });
        ct.ThrowIfCancellationRequested();
        // The same pair can match in more than one orientation; keep the closest
        return found.SelectMany(l => l).GroupBy(p => (p.A, p.B)).Select(g => g.MinBy(p => (p.Difference.Global, p.Orientation))).ToList();
    }
}
