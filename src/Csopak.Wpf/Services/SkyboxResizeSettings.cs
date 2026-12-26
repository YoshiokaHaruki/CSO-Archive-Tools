namespace Csopak.Wpf.Services;

public sealed class SkyboxResizeSettings
{
    public bool Enabled { get; set; }
    public int Width { get; set; } = 512;
    public int Height { get; set; } = 512;
    public bool HasValidSize => Width is >= 1 and <= 4096 && Height is >= 1 and <= 4096;
}
