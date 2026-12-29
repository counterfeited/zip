using System.Text.Json;
using zip.Models;

namespace zip.Services;

public sealed class AppSettings
{
    public bool AdvancedMode { get; set; }
    public string? FfmpegPath { get; set; }
    public string? OutputFolder { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    public ExportOptions Export { get; set; } = new() { Mode = CutMode.FrameAccurate, Quality = 18, Merge = true, Hardware = true };
    // The shortcuts that were changed.
    public Dictionary<string, string[]> Keys { get; set; } = [];

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, IncludeFields = true };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "zip", "settings.json");

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Format) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Format));
        }
        catch { }
    }
}
