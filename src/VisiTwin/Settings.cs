using System.Text.Json;
using VisiTwin.Core;

namespace VisiTwin;

public sealed class Settings
{
    public List<string> Folders { get; set; } = [];
    /// <summary>Subfolders of the above that are left out.</summary>
    public List<string> Ignored { get; set; } = [];
    public Strictness Strictness { get; set; } = Strictness.Basic;
    public bool Subfolders { get; set; } = true;
    public bool HiddenFolders { get; set; }
    public bool Turned { get; set; }
    public bool BetweenFolders { get; set; }
    public int MinSide { get; set; } = 50;
    public int MaxSide { get; set; }
    public bool LowerResolution { get; set; } = true;
    public bool Uncompressed { get; set; } = true;
    public bool SmallerFile { get; set; } = true;
    public bool OnlyTrueCopies { get; set; } = true;
    public string MoveFolder { get; set; } = "";
    public double Width { get; set; } = 1240;
    public double Height { get; set; } = 820;

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(Cache.DefaultPath)!, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(DefaultPath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string path)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* settings are a convenience */ }
    }
}
