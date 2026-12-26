using System.Text.Json.Serialization;

namespace Csopak.Wpf.Services;

[JsonConverter(typeof(JsonStringEnumConverter<MapPackErrorMode>))]
public enum MapPackErrorMode { Copy, Ask, Skip }

public sealed class MapProcessingSettings
{
    public bool Enabled { get; set; }
    public bool CreatePack { get; set; } = true;
    public string PackDirectory { get; set; } = "maps_pack";
    public string ExclusionList { get; set; } = "";
    public MapPackErrorMode OnErrors { get; set; } = MapPackErrorMode.Ask;
    public bool GenerateRes { get; set; } = true;
    public bool ShowResourceList { get; set; } = true;
    public bool CheckFiles { get; set; } = true;
}
