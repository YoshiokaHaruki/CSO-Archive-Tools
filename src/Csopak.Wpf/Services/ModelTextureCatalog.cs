using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Csopak.Wpf.Services;

public sealed record ModelTextureMapping(string Placeholder, string? ResourcePath);

public sealed class ModelTextureCatalog
{
    public const string FileName = "model-textures.json";
    public const string DownloadUrl = "https://gist.githubusercontent.com/YoshiokaHaruki/22b7603c90fa7b6b1a044d48722fd431/raw/4029078cbff0fb00f87aa178ddc9240274cd2d29/model-textures.min.json";
    private const int MaximumBytes = 32 * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly Dictionary<string, IReadOnlyList<ModelTextureMapping>> models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> sourcesByName = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset GeneratedAt { get; private init; }

    public bool TryGetModel(string path, out IReadOnlyList<ModelTextureMapping> mappings) =>
        models.TryGetValue(NormalizePath(path), out mappings!);

    internal string? UniqueSource(string placeholder) => sourcesByName.GetValueOrDefault(placeholder);

    internal static bool MatchesFileName(string source, string placeholder)
    {
        string name = Path.GetFileName(source);
        if (DdsTextureConverter.IsDds(name)) name = Path.ChangeExtension(name, ".bmp");
        if (name.Equals(placeholder, StringComparison.OrdinalIgnoreCase)) return true;
        if (placeholder.All(c => c < 128) || placeholder.Any(c => c > 255)) return false;

        // В MDL имя сохраняется побайтно через Latin-1, а в пути архива оно уже декодировано.
        var korean = CodePagesEncodingProvider.Instance.GetEncoding(949, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
        if (korean is null) return false;
        try
        {
            return name.Equals(korean.GetString(Encoding.Latin1.GetBytes(placeholder)), StringComparison.OrdinalIgnoreCase);
        }
        catch (DecoderFallbackException) { return false; }
    }

    public static string NormalizePath(string path)
    {
        string normalized = path.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized.Split('/').Any(p => p.Length == 0 || p is "." or ".." ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException($"Unsafe resource path: {path}");
        return normalized;
    }

    public static ModelTextureCatalog Load(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (new FileInfo(path).Length > MaximumBytes) throw new InvalidDataException("JSON catalog exceeds the size limit.");
        return Parse(File.ReadAllBytes(path));
    }

    public static ModelTextureCatalog Parse(byte[] data)
    {
        if (data.Length > MaximumBytes) throw new InvalidDataException("JSON catalog exceeds the size limit.");
        ReadOnlyMemory<byte> json = data;
        if (data.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1 ||
            !root.TryGetProperty("models", out var entries) || entries.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("generated_at", out var generated) || generated.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(generated.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidDataException("Invalid catalog: schema=1, models and a valid generated_at are required.");
        var result = new ModelTextureCatalog { GeneratedAt = date };
        foreach (var entry in entries.EnumerateObject())
        {
            string modelPath = NormalizePath(entry.Name);
            if (!modelPath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || entry.Value.ValueKind != JsonValueKind.Object ||
                !entry.Value.TryGetProperty("placeholder", out var placeholders) || placeholders.ValueKind != JsonValueKind.Array ||
                !entry.Value.TryGetProperty("texture", out var textures) || textures.ValueKind != JsonValueKind.Array ||
                placeholders.GetArrayLength() != textures.GetArrayLength())
                throw new InvalidDataException($"Invalid texture mappings for model: {entry.Name}");
            var mappings = new List<ModelTextureMapping>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < placeholders.GetArrayLength(); i++)
            {
                if (placeholders[i].ValueKind != JsonValueKind.String || string.IsNullOrEmpty(placeholders[i].GetString()) ||
                    !names.Add(placeholders[i].GetString()!))
                    throw new InvalidDataException($"Empty or ambiguous placeholder name: {entry.Name}");
                if (textures[i].ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    throw new InvalidDataException($"Invalid texture resource path: {entry.Name}");
                string? resource = textures[i].GetString();
                if (resource is not null)
                {
                    resource = NormalizePath(resource);
                    if (!resource.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) && !DdsTextureConverter.IsDds(resource))
                        throw new InvalidDataException($"Texture resource must be a BMP or DDS: {resource}");
                }
                string placeholder = placeholders[i].GetString()!;
                mappings.Add(new(placeholder, resource));
                if (resource is not null && MatchesFileName(resource, placeholder) &&
                    !result.sourcesByName.TryAdd(placeholder, resource) &&
                    !string.Equals(result.sourcesByName[placeholder], resource, StringComparison.OrdinalIgnoreCase))
                    result.sourcesByName[placeholder] = null;
            }
            if (!result.models.TryAdd(modelPath, mappings))
                throw new InvalidDataException($"Ambiguous model path: {modelPath}");
        }
        return result;
    }

    public static async Task<(ModelTextureCatalog Catalog, byte[] Data)> FetchAsync(CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl);
        request.Headers.UserAgent.ParseAdd("CSOArchiveTools/1.0");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException("Online catalog exceeds the size limit.");
        using var input = await response.Content.ReadAsStreamAsync(cancellation);
        using var output = new MemoryStream();
        byte[] buffer = new byte[65536];
        int count;
        while ((count = await input.ReadAsync(buffer, cancellation)) != 0)
        {
            if (output.Length + count > MaximumBytes) throw new InvalidDataException("Online catalog exceeds the size limit.");
            output.Write(buffer, 0, count);
        }
        byte[] data = output.ToArray();
        return (Parse(data), data);
    }

    public static async Task<ModelTextureCatalog> DownloadAsync(string directory, CancellationToken cancellation)
    {
        var (catalog, data) = await FetchAsync(cancellation);
        string target = Path.Combine(directory, FileName);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, data, cancellation);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return catalog;
    }
}
