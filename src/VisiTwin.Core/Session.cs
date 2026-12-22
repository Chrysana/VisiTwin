namespace VisiTwin.Core;

public sealed record GroupOptions(Strictness Strictness, bool BetweenFoldersOnly = false);

public sealed class DuplicateGroup(List<ImageRecord> members, HashSet<(int, int)> links)
{
    /// <summary>In order of discovery.</summary>
    public IReadOnlyList<ImageRecord> Members { get; } = members;
    public int Key => Members[0].Index;

    /// <summary>
    /// True if these two were matched with each other, not merely through a third picture. Groups are chains (A~B, B~C), so A and C
    /// can differ more than the slider allows.
    /// </summary>
    public bool DirectMatch(ImageRecord a, ImageRecord b) => links.Contains(a.Index < b.Index ? (a.Index, b.Index) : (b.Index, a.Index));
}

/// <summary>The pictures of one scan and the matches between them. Safe to add to while groups are being read.</summary>
public sealed class Session
{
    readonly Lock _lock = new();
    readonly List<ImageRecord> _records = [];
    readonly List<List<ImageRecord>> _contents = [];          // files with identical bytes, one entry per distinct picture
    readonly Dictionary<UInt128, int> _byHash = [];
    readonly List<int> _visual = [], _matcherToContent = [];
    readonly Matcher _matcher = new();
    readonly List<Pair> _pairs = [];                          // indices into _contents
    readonly HashSet<(UInt128, UInt128)> _notDuplicates = [];
    int _compared;
    public bool Turned { get; init; }

    public int Count { get { lock (_lock) return _records.Count; } }
    public int Pending { get { lock (_lock) return _matcher.Count - _compared; } }

    public void Add(ImageRecord r)
    {
        lock (_lock)
        {
            r.Index = _records.Count; _records.Add(r);
            if (_byHash.TryGetValue(r.ContentHash, out int c)) { _contents[c].Add(r); return; }
            _byHash[r.ContentHash] = _contents.Count; _contents.Add([r]);
            // Only the first frame is read, so animations and multi-page files can only match identical files
            if (!r.Animated) { _matcherToContent.Add(_contents.Count - 1); _matcher.Add(r); }
        }
    }

    public void Remove(IEnumerable<ImageRecord> gone)
    {
        lock (_lock) foreach (var r in gone) if (_byHash.TryGetValue(r.ContentHash, out int c)) _contents[c].Remove(r);
    }

    /// <summary>Compares everything added since the last call. Call from one thread at a time, and not while adding.</summary>
    public int CompareNew(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_compared == _matcher.Count) return 0;
            var found = _matcher.FindPairs(_compared, Turned, ct);
            foreach (var p in found) _pairs.Add(p with { A = _matcherToContent[p.A], B = _matcherToContent[p.B] });
            _compared = _matcher.Count;
            return found.Count;
        }
    }

    static (UInt128, UInt128) Key(UInt128 a, UInt128 b) => a < b ? (a, b) : (b, a);

    public void SetNotDuplicates(IEnumerable<(UInt128, UInt128)> pairs)
    { lock (_lock) foreach (var (a, b) in pairs) _notDuplicates.Add(Key(a, b)); }

    public List<DuplicateGroup> Groups(GroupOptions o)
    {
        lock (_lock)
        {
            var parent = new Dictionary<int, int>(); var links = new List<(ImageRecord, ImageRecord)>();
            int Find(int x)
            {
                if (!parent.TryGetValue(x, out int p)) return parent[x] = x;
                while (p != x) { int g = parent[p]; parent[x] = g; x = g; p = parent[x]; }
                return x;
            }
            void Link(ImageRecord a, ImageRecord b)
            {
                if (o.BetweenFoldersOnly && a.Root == b.Root) return;
                links.Add(a.Index < b.Index ? (a, b) : (b, a));
                int x = Find(a.Index), y = Find(b.Index);
                if (x != y) parent[Math.Max(x, y)] = Math.Min(x, y);
            }
            foreach (var same in _contents)
                if (same.Count > 1 && !_notDuplicates.Contains(Key(same[0].ContentHash, same[0].ContentHash)))
                    for (int i = 1; i < same.Count; i++) for (int j = 0; j < i; j++) Link(same[j], same[i]);
            foreach (var p in _pairs)
            {
                if (!p.Passes(o.Strictness)) continue;
                var (a, b) = (_contents[p.A], _contents[p.B]);
                if (a.Count == 0 || b.Count == 0 || _notDuplicates.Contains(Key(a[0].ContentHash, b[0].ContentHash))) continue;
                foreach (var x in a) foreach (var y in b) Link(x, y);
            }
            var groups = parent.Keys.ToList().GroupBy(Find).ToDictionary(g => g.Key, g => g.Order().Select(i => _records[i]).ToList());
            var linkSets = groups.Keys.ToDictionary(k => k, _ => new HashSet<(int, int)>());
            foreach (var (a, b) in links) linkSets[Find(a.Index)].Add((a.Index, b.Index));
            return groups.OrderBy(g => g.Key).Select(g => new DuplicateGroup(g.Value, linkSets[g.Key])).ToList();
        }
    }
}
