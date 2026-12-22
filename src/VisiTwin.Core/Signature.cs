using System.Numerics;

namespace VisiTwin.Core;

public readonly record struct VisualHash(ulong A, ulong B)
{
    public int Distance(VisualHash o) => BitOperations.PopCount(A ^ o.A) + BitOperations.PopCount(B ^ o.B);
}

/// <summary>How two pictures differ. Local: does one spot stand out from the general noise? Global: average difference.</summary>
public readonly record struct Difference(float Local, float Global);

/// <summary>
/// The stored signature: a 64x64 brightness plane, then two 32x32 colour planes (Cb, Cr). Each value is the average of an
/// equal share of the picture, so resizing and recompression mostly cancel out while a small edit still moves its own cell.
/// </summary>
public static class Signature
{
    public const int N = 64, C = 32, Bytes = N * N + 2 * C * C;

    /// <summary>Builds the grid from premultiplied BGRA pixels, placed on white.</summary>
    public static unsafe byte[] FromBgra(byte* pixels, int w, int h, int stride)
    {
        var xs = Spans(w, N); var ys = Spans(h, N);
        var acc = new double[N * N * 3]; var row = new double[N * 3];
        int bin = 0;
        for (int y = 0; y < h; y++)
        {
            byte* p = pixels + (long)y * stride;
            for (int i = 0; i < N; i++)
            {
                var s = xs[i]; double b = 0, g = 0, r = 0;
                void Part(int x, double k)
                {
                    byte* q = p + x * 4L; int a = 255 - q[3];
                    b += k * (q[0] + a); g += k * (q[1] + a); r += k * (q[2] + a);
                }
                Part(s.First, s.FirstWeight);
                if (s.Last > s.First)
                {
                    long bi = 0, gi = 0, ri = 0;
                    for (byte* q = p + (s.First + 1) * 4L, e = p + s.Last * 4L; q < e; q += 4)
                    { int a = 255 - q[3]; bi += q[0] + a; gi += q[1] + a; ri += q[2] + a; }
                    b += bi; g += gi; r += ri;
                    if (s.LastWeight > 0) Part(s.Last, s.LastWeight);
                }
                row[i * 3] = b; row[i * 3 + 1] = g; row[i * 3 + 2] = r;
            }
            while (bin < N && ys[bin].Last < y) bin++;
            for (int j = bin; j < N && ys[j].First <= y; j++)
            {
                double k = y == ys[j].First ? ys[j].FirstWeight : y == ys[j].Last ? ys[j].LastWeight : 1;
                if (k <= 0) continue;
                int o = j * N * 3;
                for (int i = 0; i < row.Length; i++) acc[o + i] += k * row[i];
            }
        }
        double scale = (double)N * N / ((double)w * h);
        var grid = new byte[Bytes];
        var cb = new double[C * C]; var cr = new double[C * C];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int o = (y * N + x) * 3;
                double b = acc[o] * scale, g = acc[o + 1] * scale, r = acc[o + 2] * scale;
                double l = .299 * r + .587 * g + .114 * b;
                grid[y * N + x] = Clamp(l);
                int c = y / 2 * C + x / 2;
                cb[c] += ((b - l) * .564 + 128) / 4; cr[c] += ((r - l) * .713 + 128) / 4;
            }
        for (int i = 0; i < C * C; i++) { grid[N * N + i] = Clamp(cb[i]); grid[N * N + C * C + i] = Clamp(cr[i]); }
        return grid;
    }

    static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);

    readonly record struct Span(int First, double FirstWeight, int Last, double LastWeight);

    /// <summary>For each output cell: which source pixels it covers, and how much of the first and last one.</summary>
    static Span[] Spans(int size, int cells)
    {
        var s = new Span[cells];
        for (int i = 0; i < cells; i++)
        {
            double a = (double)i * size / cells, b = (double)(i + 1) * size / cells;
            int first = Math.Min((int)a, size - 1), last = Math.Min((int)b, size - 1);
            s[i] = first == last ? new(first, b - a, first, 0) : new(first, first + 1 - a, last, b - last);
        }
        return s;
    }

    static readonly Span[] Nine = Spans(N, 9);

    /// <summary>128-bit difference hash: is each cell brighter than its left neighbour (64 bits) and the one above (64 bits)?</summary>
    public static VisualHash Hash(ReadOnlySpan<byte> grid)
    {
        Span<double> h = stackalloc double[72], v = stackalloc double[72];
        for (int y = 0; y < N; y++)
            for (int i = 0; i < 9; i++)
            {
                var s = Nine[i]; double across = 0, down = 0;
                for (int x = s.First; x <= s.Last; x++)
                {
                    double k = x == s.First ? s.FirstWeight : x == s.Last ? s.LastWeight : 1;
                    across += k * grid[y * N + x]; down += k * grid[x * N + y];
                }
                h[y / 8 * 9 + i] += across; v[i * 8 + y / 8] += down;
            }
        ulong a = 0, b = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                // the margin keeps flat areas from flipping bits at random
                if (h[y * 9 + x + 1] > h[y * 9 + x] + 1e-6) a |= 1UL << (y * 8 + x);
                if (v[(y + 1) * 8 + x] > v[y * 8 + x] + 1e-6) b |= 1UL << (y * 8 + x);
            }
        return new(a, b);
    }

    /// <summary>Mirrors left-right if orientation has bit 4 set, then turns clockwise (orientation &amp; 3) quarter turns.</summary>
    public static byte[] Orient(byte[] grid, int orientation)
    {
        if (orientation == 0) return grid;
        var d = new byte[Bytes];
        Plane(0, N); Plane(N * N, C); Plane(N * N + C * C, C);
        return d;
        void Plane(int o, int n)
        {
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    var (sy, sx) = (orientation & 3) switch { 1 => (n - 1 - x, y), 2 => (n - 1 - y, n - 1 - x), 3 => (x, n - 1 - y), _ => (y, x) };
                    if ((orientation & 4) != 0) sx = n - 1 - sx;
                    d[o + y * n + x] = grid[o + sy * n + sx];
                }
        }
    }

    public static Difference Compare(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        Span<int> hist = stackalloc int[256];
        hist.Clear();
        for (int i = 0; i < N * N; i++) hist[Math.Abs(a[i] - b[i])]++;
        var (maxY, highY, meanY) = Read(hist, N * N);
        hist.Clear();
        for (int i = N * N; i < N * N + C * C; i++)
            hist[Math.Max(Math.Abs(a[i] - b[i]), Math.Abs(a[i + C * C] - b[i + C * C]))]++;
        var (maxC, highC, meanC) = Read(hist, C * C);
        // Recompression noise raises the 95th percentile along with the maximum; a local edit raises only the maximum.
        return new((float)Math.Max(maxY / (2 + highY), 1.5 * maxC / (2 + highC)), (float)(meanY + meanC));

        static (double Max, double High, double Mean) Read(Span<int> hist, int n)
        {
            int seen = 0, high = -1, max = 0; long sum = 0;
            for (int v = 0; v < 256; v++)
            {
                if (hist[v] == 0) continue;
                seen += hist[v]; max = v; sum += (long)v * hist[v];
                if (high < 0 && seen >= n * .95) high = v;
            }
            return (max, high, (double)sum / n);
        }
    }
}
