using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Csopak.Wpf.Services;

public sealed record ModelSplitResult(bool Changed, int SplitModels, int Parts);

/// <summary>Разделяет геометрию v10 на совместно отрисовываемые части без перекомпиляции анимаций.</summary>
public static class GoldSrcModelSplitter
{
    private const int Limit = 2048;
    private const int MaxBodies = 32;
    private const int MaxModels = 32;
    private const int MaxBytes = 256 * 1024 * 1024;
    private const int MaxTriangles = 1_000_000;
    private readonly record struct Corner(short Vertex, short Normal, short S, short T);
    private sealed record Triangle(int Mesh, Corner A, Corner B, Corner C);
    private sealed record Model(int Offset, IReadOnlyList<Triangle> Triangles);
    private sealed record Body(int Offset, IReadOnlyList<Model> Models);
    private sealed record Part(int SourceModel, IReadOnlyList<Triangle>? Triangles);
    private sealed record OutputBody(int SourceBody, int Layer, IReadOnlyList<Part> Models);

    public static bool NeedsSplit(string path)
    {
        byte[] data = ReadModel(path);
        foreach (var body in ReadLayout(data, CancellationToken.None, readTriangles: false))
            foreach (var model in body.Models)
                if (I32(data, model.Offset + 80) > Limit || I32(data, model.Offset + 92) > Limit) return true;
        return false;
    }

    public static ModelSplitResult SplitFile(string path, CancellationToken cancellation)
    {
        byte[] source = ReadModel(path);
        var bodies = ReadLayout(source, cancellation, readTriangles: true);
        var outputBodies = new List<OutputBody>();
        int splitModels = 0, generatedParts = 0;
        foreach (var body in bodies)
        {
            var variants = new List<IReadOnlyList<Part>>();
            foreach (var model in body.Models)
            {
                cancellation.ThrowIfCancellationRequested();
                if (I32(source, model.Offset + 80) <= Limit && I32(source, model.Offset + 92) <= Limit)
                    variants.Add(new[] { new Part(model.Offset, null) });
                else
                {
                    var parts = Partition(model, cancellation);
                    variants.Add(parts);
                    splitModels++;
                    generatedParts += parts.Count;
                }
            }
            int layers = variants.Max(v => v.Count);
            for (int layer = 0; layer < layers; layer++)
            {
                // Все новые части используют тот же селектор исходного варианта, поэтому рисуются вместе.
                // Для обычного $body nummodels=1 — новые части не добавляют переключаемых состояний.
                outputBodies.Add(new(body.Offset, layer, variants.Select(v => layer < v.Count
                    ? v[layer] : new Part(v[0].SourceModel, Array.Empty<Triangle>())).ToArray()));
            }
        }
        if (splitModels == 0) return new(false, 0, 0);
        if (outputBodies.Count > MaxBodies) throw new InvalidDataException($"Splitting requires {outputBodies.Count} body parts; GoldSrc allows {MaxBodies}.");
        int outputModelCount = outputBodies.Sum(b => b.Models.Count);
        if (outputModelCount > MaxModels) throw new InvalidDataException($"Splitting requires {outputModelCount} submodels; the SDK limit is {MaxModels}.");
        using var stream = new MemoryStream();
        stream.Write(source);
        Align(stream);
        int bodyTable = Position(stream);
        Reserve(stream, checked(outputBodies.Count * 76));
        // SDK также обходит модели подряд сразу за таблицей bodyparts, не только по modelindex.
        int modelTable = Position(stream);
        Reserve(stream, checked(outputBodies.Sum(b => b.Models.Count) * 112));
        int nextModel = modelTable;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in outputBodies.SelectMany(b => b.Models).Where(p => p.Triangles is null))
            usedNames.Add(ModelNameStem(source, part.SourceModel));
        for (int b = 0; b < outputBodies.Count; b++)
        {
            cancellation.ThrowIfCancellationRequested();
            var body = outputBodies[b];
            byte[] descriptor = source.AsSpan(body.SourceBody, 76).ToArray();
            Set(descriptor, 72, nextModel);
            WriteAt(stream, bodyTable + b * 76, descriptor);
            foreach (var part in body.Models)
            {
                byte[] modelDescriptor = source.AsSpan(part.SourceModel, 112).ToArray();
                if (part.Triangles is not null)
                {
                    BuildPart(stream, source, part, modelDescriptor, cancellation);
                    string name = UniquePartName(source, part, body.Layer + 1, usedNames);
                    modelDescriptor.AsSpan(0, 64).Clear();
                    Encoding.Latin1.GetBytes(name).CopyTo(modelDescriptor, 0);
                }
                WriteAt(stream, nextModel, modelDescriptor);
                nextModel += 112;
            }
        }
        byte[] result = stream.ToArray();
        Set(result, 72, result.Length);
        Set(result, 204, outputBodies.Count);
        Set(result, 208, bodyTable);
        ValidatePreservedPrefix(source, result);
        ValidateResult(source, bodies, result, outputBodies, cancellation);
        result = GoldSrcTextureProcessor.RepackTexturePayloads(result);
        string temporary = path + ".split-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, result);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new(true, splitModels, generatedParts);
    }

    private static IReadOnlyList<Part> Partition(Model model, CancellationToken cancellation)
    {
        var parts = new List<Part>();
        var triangles = new List<Triangle>();
        var vertices = new HashSet<short>();
        var normals = new HashSet<(int Mesh, short Normal)>();
        foreach (var triangle in model.Triangles)
        {
            cancellation.ThrowIfCancellationRequested();
            Corner[] corners = [triangle.A, triangle.B, triangle.C];
            int addedVertices = corners.Select(c => c.Vertex).Distinct().Count(v => !vertices.Contains(v));
            int addedNormals = corners.Select(c => (triangle.Mesh, c.Normal)).Distinct().Count(n => !normals.Contains(n));
            if (vertices.Count + addedVertices > Limit || normals.Count + addedNormals > Limit)
            {
                parts.Add(new(model.Offset, triangles));
                triangles = [];
                vertices.Clear();
                normals.Clear();
            }
            triangles.Add(triangle);
            foreach (var corner in corners)
            {
                vertices.Add(corner.Vertex);
                normals.Add((triangle.Mesh, corner.Normal));
            }
        }
        // Удаление неиспользуемых вершин тоже исправляет лимит без потери треугольников.
        if (triangles.Count > 0 || parts.Count == 0) parts.Add(new(model.Offset, triangles));
        return parts;
    }

    private static string ModelNameStem(byte[] source, int offset)
    {
        var bytes = source.AsSpan(offset, 64);
        int end = bytes.IndexOf((byte)0);
        string name = Encoding.Latin1.GetString(end >= 0 ? bytes[..end] : bytes).Replace('\\', '/');
        return Path.GetFileNameWithoutExtension(name);
    }

    private static string UniquePartName(byte[] source, Part part, int number, HashSet<string> usedNames)
    {
        string stem = part.Triangles!.Count == 0 ? "blank" : ModelNameStem(source, part.SourceModel);
        stem = new string(stem.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        if (stem.Length == 0) stem = "model";
        // Декомпиляторы распознают имя, начинающееся с blank, как пустую часть.
        if (part.Triangles.Count > 0 && stem.StartsWith("blank", StringComparison.OrdinalIgnoreCase)) stem = "model_" + stem;
        for (int attempt = 0; ; attempt++)
        {
            string suffix = (attempt == 0 ? "" : $"_{attempt + 1}") + $"_part{number:D2}";
            string name = stem[..Math.Min(stem.Length, 63 - suffix.Length)] + suffix;
            if (usedNames.Add(name)) return name;
        }
    }

    private static void BuildPart(MemoryStream output, byte[] source, Part part, byte[] descriptor, CancellationToken cancellation)
    {
        var triangles = part.Triangles!;
        var vertices = new Dictionary<short, short>();
        var normals = new Dictionary<(int, short), short>();
        var meshes = triangles.GroupBy(t => t.Mesh).ToArray();
        foreach (var triangle in triangles)
            foreach (var corner in new[] { triangle.A, triangle.B, triangle.C })
            {
                if (!vertices.ContainsKey(corner.Vertex)) vertices.Add(corner.Vertex, checked((short)vertices.Count));
                if (!normals.ContainsKey((triangle.Mesh, corner.Normal))) normals.Add((triangle.Mesh, corner.Normal), checked((short)normals.Count));
            }
        if (vertices.Count > Limit || normals.Count > Limit || meshes.Length > 256)
            throw new InvalidDataException("Split part exceeds GoldSrc geometry limits.");
        Set(descriptor, 80, vertices.Count);
        Set(descriptor, 92, normals.Count);
        Set(descriptor, 104, 0);
        Set(descriptor, 108, 0);
        Set(descriptor, 84, Position(output));
        foreach (short index in vertices.Keys) output.WriteByte(source[I32(source, part.SourceModel + 84) + index]);
        Align(output);
        Set(descriptor, 88, Position(output));
        foreach (short index in vertices.Keys) output.Write(source.AsSpan(I32(source, part.SourceModel + 88) + index * 12, 12));
        Set(descriptor, 96, Position(output));
        foreach (var key in normals.Keys) output.WriteByte(source[I32(source, part.SourceModel + 96) + key.Item2]);
        Align(output);
        Set(descriptor, 100, Position(output));
        foreach (var key in normals.Keys) output.Write(source.AsSpan(I32(source, part.SourceModel + 100) + key.Item2 * 12, 12));
        Set(descriptor, 72, meshes.Length);
        int meshTable = Position(output);
        Set(descriptor, 76, meshTable);
        Reserve(output, checked(meshes.Length * 20));
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        int normalStart = 0;
        for (int i = 0; i < meshes.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var mesh = meshes[i];
            byte[] meshDescriptor = source.AsSpan(mesh.Key, 20).ToArray();
            Set(meshDescriptor, 0, mesh.Count());
            Set(meshDescriptor, 4, Position(output));
            int normalCount = normals.Keys.Count(k => k.Item1 == mesh.Key);
            Set(meshDescriptor, 12, normalCount);
            Set(meshDescriptor, 16, normalStart);
            normalStart += normalCount;
            foreach (var triangle in mesh)
            {
                // Независимые strips по три вершины сохраняют порядок, UV и ориентацию треугольников.
                writer.Write((short)3);
                foreach (var corner in new[] { triangle.A, triangle.B, triangle.C })
                {
                    writer.Write(vertices[corner.Vertex]);
                    writer.Write(normals[(triangle.Mesh, corner.Normal)]);
                    writer.Write(corner.S);
                    writer.Write(corner.T);
                }
            }
            writer.Write((short)0);
            WriteAt(output, meshTable + i * 20, meshDescriptor);
        }
        Align(output);
        Position(output);
    }

    private static IReadOnlyList<Body> ReadLayout(byte[] data, CancellationToken cancellation, bool readTriangles)
    {
        int count = I32(data, 204), table = I32(data, 208), bones = I32(data, 140), skinRefs = I32(data, 192);
        Table(data, table, count, 76, MaxBodies);
        if (count > 0 && table < 244) throw new InvalidDataException("Invalid model bodypart table.");
        Table(data, I32(data, 144), bones, 112, 128);
        var result = new List<Body>();
        int totalTriangles = 0;
        for (int b = 0; b < count; b++)
        {
            int body = table + b * 76, models = I32(data, body + 64), modelTable = I32(data, body + 72);
            if (models == 0 || I32(data, body + 68) <= 0) throw new InvalidDataException("Invalid model body selector.");
            Table(data, modelTable, models, 112, MaxModels);
            var variants = new List<Model>();
            for (int m = 0; m < models; m++)
            {
                cancellation.ThrowIfCancellationRequested();
                int model = modelTable + m * 112, vertices = I32(data, model + 80), normals = I32(data, model + 92);
                Table(data, I32(data, model + 84), vertices, 1, 65536);
                Table(data, I32(data, model + 88), vertices, 12, 65536);
                Table(data, I32(data, model + 96), normals, 1, 65536);
                Table(data, I32(data, model + 100), normals, 12, 65536);
                if (I32(data, model + 104) != 0) throw new InvalidDataException("Deformation groups are not supported by model splitting.");
                int meshCount = I32(data, model + 72), meshes = I32(data, model + 76);
                Table(data, meshes, meshCount, 20, 256);
                var triangles = new List<Triangle>();
                if (readTriangles)
                {
                    ValidateBoneData(data, model, vertices, normals, bones);
                    int expectedNormalStart = 0;
                    for (int i = 0; i < meshCount; i++)
                    {
                        int mesh = meshes + i * 20;
                        int skin = I32(data, mesh + 8), meshNormals = I32(data, mesh + 12);
                        if (skin < 0 || skin >= skinRefs || meshNormals < 0 || expectedNormalStart + (long)meshNormals > normals)
                            throw new InvalidDataException("Invalid mesh material or normal range.");
                        int first = triangles.Count;
                        ReadTriangles(data, mesh, vertices, normals, expectedNormalStart, meshNormals, triangles, cancellation);
                        if (triangles.Count - first != I32(data, mesh)) throw new InvalidDataException("Mesh triangle count does not match its command stream.");
                        totalTriangles = checked(totalTriangles + triangles.Count - first);
                        if (totalTriangles > MaxTriangles) throw new InvalidDataException("Model exceeds the splitting triangle budget.");
                        expectedNormalStart += meshNormals;
                    }
                    if (expectedNormalStart != normals && meshCount > 0)
                        throw new InvalidDataException("Mesh normal ranges do not cover the model normal array.");
                }
                variants.Add(new(model, triangles));
            }
            result.Add(new(body, variants));
        }
        return result;
    }

    internal static HashSet<int> UsedSurfaceNormals(byte[] data, int model, CancellationToken cancellation)
    {
        int count = I32(data, model + 72), meshes = I32(data, model + 76);
        Table(data, meshes, count, 20, 256);
        int vertices = I32(data, model + 80), normals = I32(data, model + 92);
        var triangles = new List<Triangle>();
        for (int i = 0; i < count; i++)
            ReadTriangles(data, meshes + i * 20, vertices, normals, 0, normals, triangles, cancellation);

        var result = new HashSet<int>();
        foreach (var (mesh, a, b, c) in triangles)
        {
            // Повторный индекс вершины даёт треугольник нулевой площади при любой анимации.
            if (a.Vertex == b.Vertex || b.Vertex == c.Vertex || c.Vertex == a.Vertex) continue;
            result.Add(a.Normal);
            result.Add(b.Normal);
            result.Add(c.Normal);
        }
        return result;
    }

    private static void ReadTriangles(byte[] data, int mesh, int vertices, int normals, int normalStart, int normalCount,
        List<Triangle> output, CancellationToken cancellation)
    {
        int cursor = I32(data, mesh + 4);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            Need(data, cursor, 2);
            int command = I16(data, cursor);
            cursor += 2;
            if (command == 0) break;
            int count = Math.Abs(command);
            if (count < 3) throw new InvalidDataException("Invalid triangle strip/fan length.");
            Need(data, cursor, checked(count * 8));
            var corners = new Corner[count];
            for (int i = 0; i < count; i++)
            {
                int p = cursor + i * 8;
                var corner = new Corner(I16(data, p), I16(data, p + 2), I16(data, p + 4), I16(data, p + 6));
                if (corner.Vertex < 0 || corner.Vertex >= vertices || corner.Normal < 0 || corner.Normal >= normals ||
                    corner.Normal < normalStart || corner.Normal >= normalStart + normalCount)
                    throw new InvalidDataException("Triangle references a vertex or normal outside its mesh.");
                corners[i] = corner;
            }
            for (int i = 2; i < count; i++)
            {
                if (output.Count >= MaxTriangles) throw new InvalidDataException("Model exceeds the splitting triangle budget.");
                output.Add(command < 0 ? new(mesh, corners[0], corners[i - 1], corners[i]) :
                    i % 2 == 0 ? new(mesh, corners[i - 2], corners[i - 1], corners[i]) :
                    new(mesh, corners[i - 1], corners[i - 2], corners[i]));
            }
            cursor += count * 8;
        }
    }

    private static void ValidateBoneData(byte[] data, int model, int vertices, int normals, int bones)
    {
        foreach (var (count, boneOffset, vectorOffset) in new[]
                 { (vertices, I32(data, model + 84), I32(data, model + 88)), (normals, I32(data, model + 96), I32(data, model + 100)) })
            for (int i = 0; i < count; i++)
            {
                if (data[boneOffset + i] >= bones) throw new InvalidDataException("Invalid geometry bone reference.");
                for (int axis = 0; axis < 3; axis++)
                    if (!float.IsFinite(BitConverter.Int32BitsToSingle(I32(data, vectorOffset + i * 12 + axis * 4))))
                        throw new InvalidDataException("Non-finite geometry coordinates.");
            }
    }

    private static void ValidateResult(byte[] source, IReadOnlyList<Body> sourceBodies, byte[] result,
        IReadOnlyList<OutputBody> layout, CancellationToken cancellation)
    {
        var rebuilt = ReadLayout(result, cancellation, readTriangles: true);
        int b = 0;
        foreach (var body in sourceBodies)
        {
            int layers = layout.Count(x => x.SourceBody == body.Offset);
            for (int m = 0; m < body.Models.Count; m++)
            {
                using var before = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var after = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                AppendTriangles(before, source, body.Models[m], cancellation);
                for (int layer = 0; layer < layers; layer++)
                {
                    var rebuiltBody = rebuilt[b + layer];
                    if (I32(result, rebuiltBody.Offset + 68) != I32(source, body.Offset + 68) || rebuiltBody.Models.Count != body.Models.Count)
                        throw new InvalidDataException("Splitting changed a model body selector.");
                    var model = rebuiltBody.Models[m];
                    if (I32(result, model.Offset + 80) > Limit || I32(result, model.Offset + 92) > Limit)
                        throw new InvalidDataException("Split output still exceeds GoldSrc geometry limits.");
                    AppendTriangles(after, result, model, cancellation);
                }
                if (!before.GetHashAndReset().AsSpan().SequenceEqual(after.GetHashAndReset()))
                    throw new InvalidDataException("Splitting changed triangle order, materials, geometry, UVs or bone assignments.");
            }
            b += layers;
        }
    }

    private static void AppendTriangles(IncrementalHash hash, byte[] data, Model model, CancellationToken cancellation)
    {
        Span<byte> cornerData = stackalloc byte[30];
        Span<byte> material = stackalloc byte[4];
        foreach (var triangle in model.Triangles)
        {
            cancellation.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt32LittleEndian(material, I32(data, triangle.Mesh + 8));
            hash.AppendData(material);
            foreach (var corner in new[] { triangle.A, triangle.B, triangle.C })
            {
                cornerData[0] = data[I32(data, model.Offset + 84) + corner.Vertex];
                data.AsSpan(I32(data, model.Offset + 88) + corner.Vertex * 12, 12).CopyTo(cornerData[1..]);
                cornerData[13] = data[I32(data, model.Offset + 96) + corner.Normal];
                data.AsSpan(I32(data, model.Offset + 100) + corner.Normal * 12, 12).CopyTo(cornerData[14..]);
                BinaryPrimitives.WriteInt16LittleEndian(cornerData[26..], corner.S);
                BinaryPrimitives.WriteInt16LittleEndian(cornerData[28..], corner.T);
                hash.AppendData(cornerData);
            }
        }
    }

    private static void ValidatePreservedPrefix(byte[] source, byte[] result)
    {
        for (int p = 0; p < source.Length; p++)
            if (!(p >= 72 && p < 76) && !(p >= 204 && p < 212) && source[p] != result[p])
                throw new InvalidDataException("Splitting changed preserved model sections.");
    }

    private static byte[] ReadModel(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Model exceeds the splitting memory limit.");
        byte[] data = File.ReadAllBytes(path);
        Need(data, 0, 244);
        if (!data.AsSpan(0, 4).SequenceEqual("IDST"u8) || I32(data, 4) != 10 || I32(data, 72) != data.Length)
            throw new InvalidDataException("Splitting requires a valid GoldSrc v10 model.");
        return data;
    }
    private static void Align(MemoryStream stream) { while (stream.Position % 4 != 0) stream.WriteByte(0); }
    private static int Position(MemoryStream stream)
    {
        if (stream.Length > MaxBytes) throw new InvalidDataException("Split model exceeds the output memory limit.");
        return checked((int)stream.Position);
    }
    private static void Reserve(MemoryStream stream, int bytes)
    {
        if (stream.Length + bytes > MaxBytes) throw new InvalidDataException("Split model exceeds the output memory limit.");
        stream.Write(new byte[bytes]);
    }
    private static void WriteAt(MemoryStream stream, int position, byte[] data)
    {
        long end = stream.Position;
        stream.Position = position;
        stream.Write(data);
        stream.Position = end;
    }
    private static int I32(byte[] data, int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p, 4));
    private static short I16(byte[] data, int p) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(p, 2));
    private static void Set(byte[] data, int p, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(p, 4), value);
    private static void Table(byte[] data, int offset, int count, int stride, int maximum)
    {
        if (count < 0 || count > maximum) throw new InvalidDataException("Invalid model section count.");
        Need(data, offset, checked(count * stride));
    }
    private static void Need(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)offset + length > data.Length)
            throw new InvalidDataException("Model geometry points outside the file.");
    }
}
