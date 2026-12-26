using System.Text.Json.Serialization;

namespace Csopak.Wpf.Services;

[JsonConverter(typeof(JsonStringEnumConverter<TextureCleanupMode>))]
public enum TextureCleanupMode { Ask, Yes, No }

[JsonConverter(typeof(JsonStringEnumConverter<DdsOutputFormat>))]
public enum DdsOutputFormat { Bmp, Tga, BmpAndTga }

/// <summary>Controls geometry splitting, texture restoration and flags for extracted models.</summary>
public sealed class ModelProcessingSettings
{
    [JsonPropertyName("assignAdditiveFlags")]
    public bool AssignAdditiveFlags { get; set; }
    [JsonPropertyName("splitOverLimitModels")]
    public bool SplitOverLimitModels { get; set; }
    [JsonPropertyName("restoreModelTextures")]
    public bool RestoreModelTextures { get; set; }
    [JsonPropertyName("automaticallyExportTextures")]
    public bool AutomaticallyExportTextures { get; set; }
    [JsonPropertyName("temporaryTextureCleanup")]
    public TextureCleanupMode TemporaryTextureCleanup { get; set; } = TextureCleanupMode.Ask;
    [JsonPropertyName("ddsConversionEnabled")]
    public bool DdsConversionEnabled { get; set; }
    [JsonPropertyName("ddsOutputFormat")]
    public DdsOutputFormat DdsOutputFormat { get; set; } = DdsOutputFormat.Bmp;
    [JsonPropertyName("keepDdsOriginal")]
    public bool KeepDdsOriginal { get; set; } = true;
}
