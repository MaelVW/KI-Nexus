using System.Buffers.Binary;
using System.Text.Json;

namespace KiNexus.Core.Video;

/// <summary>Dreiecke eines 3D-Modells: Punkte (x, y, z hintereinander) und je drei Punkt-Nummern pro Dreieck.</summary>
public sealed record GlbMesh(float[] Positions, int[] Indices)
{
    public int TriangleCount => Indices.Length / 3;
}

/// <summary>
/// Liest die Form aus einer .glb-Datei (binäres glTF 2.0) für die 3D-Vorschau: alle Dreiecke aller Meshes,
/// ohne Farben, Texturen und Knoten-Verschiebungen (die Modelle aus „3D aus Bild“ haben nur ein Mesh).
/// </summary>
public static class GlbReader
{
    private const uint Magic = 0x46546C67; // "glTF"
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinChunk = 0x004E4942;

    public static GlbMesh Read(string path) => Read(File.ReadAllBytes(path));

    public static GlbMesh Read(byte[] data)
    {
        if (data.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
        {
            throw new InvalidDataException("Keine .glb-Datei.");
        }

        ReadOnlyMemory<byte> json = default, bin = default;
        for (var offset = 12; offset + 8 <= data.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            if (offset + 8 + length > data.Length)
            {
                throw new InvalidDataException("Die .glb-Datei ist abgeschnitten.");
            }

            var chunk = new ReadOnlyMemory<byte>(data, offset + 8, length);
            if (type == JsonChunk)
            {
                json = chunk;
            }
            else if (type == BinChunk)
            {
                bin = chunk;
            }

            offset += 8 + length;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var positions = new List<float>();
        var indices = new List<int>();
        foreach (var mesh in root.GetProperty("meshes").EnumerateArray())
        {
            foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
            {
                if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4)
                {
                    continue; // nur Dreiecke
                }

                var first = positions.Count / 3;
                var points = Accessor(root, bin.Span, primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32(), out var count, out _);
                positions.AddRange(points);
                if (primitive.TryGetProperty("indices", out var indexAccessor))
                {
                    foreach (var index in Accessor(root, bin.Span, indexAccessor.GetInt32(), out _, out _))
                    {
                        indices.Add(first + (int)index);
                    }
                }
                else
                {
                    indices.AddRange(Enumerable.Range(first, count));
                }
            }
        }

        if (indices.Any(i => i < 0 || i >= positions.Count / 3))
        {
            throw new InvalidDataException("Die .glb-Datei verweist auf Punkte, die es nicht gibt.");
        }

        return new GlbMesh([.. positions], [.. indices]);
    }

    private static float[] Accessor(JsonElement root, ReadOnlySpan<byte> bin, int number, out int count, out int width)
    {
        var accessor = root.GetProperty("accessors")[number];
        count = accessor.GetProperty("count").GetInt32();
        width = accessor.GetProperty("type").GetString() switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            var other => throw new InvalidDataException($"Typ {other} wird nicht gelesen."),
        };
        var component = accessor.GetProperty("componentType").GetInt32();
        var size = component switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => throw new InvalidDataException($"Zahlentyp {component} wird nicht gelesen."),
        };
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        var start = (view.TryGetProperty("byteOffset", out var viewOffset) ? viewOffset.GetInt32() : 0)
            + (accessor.TryGetProperty("byteOffset", out var accessorOffset) ? accessorOffset.GetInt32() : 0);
        var stride = view.TryGetProperty("byteStride", out var strideValue) ? strideValue.GetInt32() : size * width;
        if (count < 0 || start < 0 || (count > 0 && start + ((long)(count - 1) * stride) + (size * width) > bin.Length))
        {
            throw new InvalidDataException("Die Daten der .glb-Datei passen nicht zusammen.");
        }

        var values = new float[count * width];
        for (var i = 0; i < count; i++)
        {
            for (var c = 0; c < width; c++)
            {
                var at = bin[(start + (i * stride) + (c * size))..];
                values[(i * width) + c] = component switch
                {
                    5126 => BinaryPrimitives.ReadSingleLittleEndian(at),
                    5125 => BinaryPrimitives.ReadUInt32LittleEndian(at),
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(at),
                    5122 => BinaryPrimitives.ReadInt16LittleEndian(at),
                    5121 => at[0],
                    _ => (sbyte)at[0],
                };
            }
        }

        return values;
    }
}
