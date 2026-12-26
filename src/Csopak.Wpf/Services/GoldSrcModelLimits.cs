using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Csopak.Wpf.Services;

public sealed record GoldSrcModelLimitViolation(string Path, string ModelName, int Vertices, int Normals, int RequiredParts);

/// <summary>Checks runtime limits used by the GoldSrc studio renderer.</summary>
public static class GoldSrcModelLimits
{
    public const int MaxVerticesPerModel = 2048;
    public const int MaxNormalsPerModel = 2048;

    public static IReadOnlyList<GoldSrcModelLimitViolation> FindViolations(IEnumerable<string> paths)
    {
        var result = new List<GoldSrcModelLimitViolation>();
        foreach (string path in paths)
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                if (data.Length < 244 || BinaryPrimitives.ReadInt32LittleEndian(data) != 0x54534449 ||
                    BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) != 10) continue;
                int bodyCount = Read(data, 204), bodyIndex = Read(data, 208);
                CheckRange(data, bodyIndex, checked(bodyCount * 76));
                for (int body = 0; body < bodyCount; body++)
                {
                    int bodyOffset = bodyIndex + body * 76;
                    int modelCount = Read(data, bodyOffset + 64), modelIndex = Read(data, bodyOffset + 72);
                    CheckRange(data, modelIndex, checked(modelCount * 112));
                    for (int model = 0; model < modelCount; model++)
                    {
                        int modelOffset = modelIndex + model * 112;
                        int vertices = Read(data, modelOffset + 80), normals = Read(data, modelOffset + 92);
                        if (vertices <= MaxVerticesPerModel && normals <= MaxNormalsPerModel) continue;
                        int parts = Math.Max((vertices + MaxVerticesPerModel - 1) / MaxVerticesPerModel,
                            (normals + MaxNormalsPerModel - 1) / MaxNormalsPerModel);
                        string name = Encoding.ASCII.GetString(data, modelOffset, 64).TrimEnd('\0');
                        result.Add(new GoldSrcModelLimitViolation(path, name, vertices, normals, parts));
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidDataException) { }
        }
        return result;
    }

    private static int Read(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
    private static void CheckRange(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)offset + length > data.Length)
            throw new InvalidDataException("Model table is outside the file.");
    }
}
