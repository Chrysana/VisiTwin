using System.Diagnostics;
using System.Text.Json;
using VisiTwin.Core;

// Reports only: this tool never changes or deletes pictures.
if (args.Length == 0)
{
    Console.WriteLine("""
        visitwin-cli scan <folder>... [--strictness identical|strict|basic|relaxed|loose] [--turned] [--between] [--min 50] [--ignore subfolder]... [--cache file] [--json file]
        visitwin-cli compare <picture> <picture>...     compares the first picture with each of the others
        visitwin-cli compare --list <file>              the same for a tab-separated list with one pair per line
        """);
    return 1;
}
string? Opt(string n) { int i = Array.IndexOf(args, n); return i > 0 && i + 1 < args.Length ? args[i + 1] : null; }
ImageRecord Read(string p) => Decoder.Read(p, File.ReadAllBytes(p), 0);

if (args[0] == "compare")
{
    var pairs = Opt("--list") is { } file ? File.ReadLines(file).Select(l => l.Split('\t')).Select(c => (c[0], c[1])).ToList() : args[2..].Select(p => (args[1], p)).ToList();
    var lines = pairs.AsParallel().AsOrdered().Select(p =>
    {
        try
        {
            var (a, b) = (Read(p.Item1), Read(p.Item2)); var m = new Matcher(); m.Add(a); m.Add(b);
            var d = Signature.Compare(a.Grid, b.Grid);
            var pair = new Pair(0, 1, Signature.Hash(a.Grid).Distance(Signature.Hash(b.Grid)), d, Math.Abs(MathF.Log((float)a.Width / a.Height * b.Height / b.Width)), 0);
            var level = a.ContentHash == b.ContentHash ? "Identical" : Enum.GetValues<Strictness>().Where(pair.Passes).Select(s => s.ToString()).FirstOrDefault("none");
            return FormattableString.Invariant($"{level}\t{pair.HashDistance}\t{d.Local:F2}\t{d.Global:F2}\t{pair.AspectGap:F4}\t{p.Item2}");
        }
        catch (Exception e) { return $"error\t{e.Message}\t{p.Item1}\t{p.Item2}"; }
    });
    Console.WriteLine("matches from\thash\tlocal\tglobal\taspect\tpicture");
    foreach (var l in lines) Console.WriteLine(l);
    return 0;
}

var folders = args.Skip(1).TakeWhile(a => !a.StartsWith("--")).ToList();
if (args[0] != "scan" || folders.Count == 0) { Console.Error.WriteLine("Run visitwin-cli without arguments for help."); return 1; }
if (folders.FirstOrDefault(f => !Directory.Exists(f)) is { } missing) { Console.Error.WriteLine($"No such folder: {missing}"); return 1; }
var strictness = Enum.Parse<Strictness>(Opt("--strictness") ?? "basic", true);
using var cache = Opt("--cache") is { } cp ? new Cache(cp) : null;
var session = new Session { Turned = args.Contains("--turned") };
if (cache != null) session.SetNotDuplicates(cache.NotDuplicates());
var scanner = new Scanner(new(folders, MinSide: int.Parse(Opt("--min") ?? "50"), Turned: session.Turned, Ignored: [.. args.Zip(args.Skip(1)).Where(a => a.First == "--ignore").Select(a => a.Second)]), cache, session);
var sw = Stopwatch.StartNew(); await scanner.RunAsync();
double scan = sw.Elapsed.TotalSeconds;
Console.WriteLine($"{scanner.Done} pictures in {scan:F1} s ({scanner.Done / scan:F0}/s), {scanner.FromCache} from cache, {scanner.Skipped} too small, {scanner.Failures.Count} unreadable");
foreach (var s in Enum.GetValues<Strictness>())
{
    var g = session.Groups(new(s, args.Contains("--between"))); long extra = g.Sum(x => x.Members.Sum(m => m.FileSize) - x.Members.Max(m => m.FileSize));
    Console.WriteLine($"{(s == strictness ? "*" : " ")} {s,-10} {g.Count,6} groups  {g.Sum(x => x.Members.Count - 1),6} extra pictures  {extra / 1e6,9:F1} MB  largest group {(g.Count == 0 ? 0 : g.Max(x => x.Members.Count))}");
}
if (Opt("--json") is { } json)
    File.WriteAllText(json, JsonSerializer.Serialize(new
    {
        groups = session.Groups(new(strictness, args.Contains("--between"))).Select(g => g.Members.Select(m => new { m.Path, m.Width, m.Height, m.FileSize, m.Format, Hash = m.ContentHash.ToString("x32") })),
        failures = scanner.Failures.Select(f => new { f.Path, f.Error }),
    }, new JsonSerializerOptions { WriteIndented = true }));
return 0;
