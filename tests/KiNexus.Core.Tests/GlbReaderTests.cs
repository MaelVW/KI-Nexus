using System.Text;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tests;

public sealed class GlbReaderTests
{
    [Fact]
    public void Read_GetsTrianglesWithIndices()
    {
        var bin = new List<byte>();
        foreach (var value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1 })
        {
            bin.AddRange(BitConverter.GetBytes(value));
        }

        foreach (var index in new ushort[] { 0, 1, 2, 0, 2, 3 })
        {
            bin.AddRange(BitConverter.GetBytes(index));
        }

        var json = """
            {"asset":{"version":"2.0"},"buffers":[{"byteLength":60}],
             "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":48},{"buffer":0,"byteOffset":48,"byteLength":12}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":6,"type":"SCALAR"}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1}]}]}
            """;
        var jsonBytes = Encoding.UTF8.GetBytes(json).ToList();
        while (jsonBytes.Count % 4 != 0)
        {
            jsonBytes.Add((byte)' ');
        }

        var file = new List<byte>();
        file.AddRange(BitConverter.GetBytes(0x46546C67u));
        file.AddRange(BitConverter.GetBytes(2u));
        file.AddRange(BitConverter.GetBytes((uint)(12 + 8 + jsonBytes.Count + 8 + bin.Count)));
        file.AddRange(BitConverter.GetBytes((uint)jsonBytes.Count));
        file.AddRange(BitConverter.GetBytes(0x4E4F534Au));
        file.AddRange(jsonBytes);
        file.AddRange(BitConverter.GetBytes((uint)bin.Count));
        file.AddRange(BitConverter.GetBytes(0x004E4942u));
        file.AddRange(bin);

        var mesh = GlbReader.Read([.. file]);

        Assert.Equal(12, mesh.Positions.Length);
        Assert.Equal([0, 1, 2, 0, 2, 3], mesh.Indices);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(1f, mesh.Positions[3]);
    }

    [Fact]
    public void Read_RejectsOtherFiles() => Assert.Throws<InvalidDataException>(() => GlbReader.Read(Encoding.UTF8.GetBytes("kein glb, nur Text hier")));
}
