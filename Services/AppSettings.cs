using System.Text.Json;

namespace zip.Services;

public sealed class AppSettings
{
    public bool AdvancedMode { get; set; }
    public string? FfmpegPath { get; set; }
    public string? OutputFolder { get; set; }

    internal static string? PathOverride { get; set; }

    private static string FilePath => PathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "zip", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlowCut", "settings.json");
            if (PathOverride == null && !File.Exists(FilePath) && File.Exists(old))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.Copy(old, FilePath);
            }
        }
        catch { }
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
