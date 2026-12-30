using System.Text.Json;

namespace WeTypeJiqiCat;

public sealed class AppConfig
{
    public bool Enabled { get; set; } = true;
    public bool ShowStatusBarCat { get; set; } = true;
    public double Scale { get; set; } = 1.0;
    public int OffsetX { get; set; } = 0;
    public int OffsetY { get; set; } = 0;
    public int CutoutInset { get; set; } = 2;
    public int CornerRadius { get; set; } = 9;
    public byte Opacity { get; set; } = 255;
    public string SkinFile { get; set; } = "skins\\极其猫条·星眠轻摇 1.2.ssf";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                if (cfg != null) return cfg;
            }
        }
        catch { }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { }
    }
}
