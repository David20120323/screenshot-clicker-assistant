namespace ScreenshotClicker.Models;

public sealed class MarkerPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "我的标志";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public MarkerDesign Design { get; set; } = new();
}

public sealed class MarkerSettings
{
    public MarkerDesign? Current { get; set; }
    public List<MarkerPreset> Presets { get; set; } = new();
}
