namespace Csopak.Wpf;

/// <summary>Labels and explanations supplied to the shared conversion windows.</summary>
public sealed record ConversionPresentation(string Title, string CountFormat, string Description, string Action, string Operation)
{
    public static ConversionPresentation EncryptedModels { get; } = new(
        "Encrypted CSO models found", "Found {0} encrypted CSO model(s), version 20 or 21.",
        "Decrypt the extracted copies to GoldSrc version 10? The source archives will not be changed.",
        "Decrypt to version 10", "GoldSrc v20/v21 → v10");

    public static ConversionPresentation Models2026 { get; } = new(
        "CSO v2026 models found", "Found {0} IDST v2026 model(s) with embedded DDS texture data.",
        "Convert the extracted copies to GoldSrc version 10? The source archives will not be changed.",
        "Convert to version 10", "CSO v2026 → v10");

    public static ConversionPresentation Sprites { get; } = new(
        "CSO v3 sprites found", "Found {0} CSO sprite(s), version 3 (DDS frames).",
        "Convert the extracted copies to GoldSrc sprite version 2 using a 256-entry palette based on all animation frames? Source archives will not be changed.",
        "Convert to version 2", "IDSP sprite v3 → v2");
}
