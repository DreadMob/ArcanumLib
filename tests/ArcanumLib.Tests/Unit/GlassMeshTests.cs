using ArcanumLib.Rendering.Glass;
using Vintagestory.API.Client;

namespace ArcanumLib.Tests.Unit;

public class GlassMeshTests
{
    // Match entity tessellation, including joints, damage, mixed quad diagonals and extra pass bits.
    private static MeshData Data(short[] passes, bool multiplePages = false, bool animated = true)
    {
        int n = 4 * passes.Length;
        var mesh = new MeshData(n, passes.Length * 6, withNormals: true).WithRenderpasses();
        if (animated)
        {
            mesh.CustomInts = new CustomMeshDataPartInt(n) { InterleaveSizes = [1], InterleaveOffsets = [0] };
            mesh.CustomFloats = new CustomMeshDataPartFloat(n) { InterleaveSizes = [1], InterleaveOffsets = [0] };
        }
        for (int face = 0; face < passes.Length; face++)
        {
            int b = mesh.VerticesCount;
            mesh.AddRenderPass(passes[face]);
            mesh.AddTextureId(42 + (multiplePages ? face % 2 : 0));
            for (int i = b; i < b + 4; i++)
            {
                mesh.AddVertexWithFlags(i, i + 1, i + 2, i + 3, i + 4, i + 5, i + 6);
                mesh.Normals[i] = i + 7;
                mesh.CustomInts?.Add(i + 8);
                mesh.CustomFloats?.Add(i + 9);
            }
            if ((face & 1) == 0) mesh.AddQuadIndices(b);
            else mesh.AddIndices(b, b + 1, b + 3, b + 1, b + 2, b + 3);
        }
        return mesh;
    }

    private static void Compare(MeshData expected, MeshData actual)
    {
        Assert.Equal(expected.VerticesCount, actual.VerticesCount);
        Assert.Equal(expected.IndicesCount, actual.IndicesCount);
        Assert.Equal(expected.TextureIndicesCount, actual.TextureIndicesCount);
        Assert.Equal(expected.RenderPassCount, actual.RenderPassCount);
        Assert.Equal(expected.TextureIds, actual.TextureIds);
        static void Same<T>(T[] a, T[] b, int n) => Assert.True(a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n)));
        Same(expected.TextureIndices, actual.TextureIndices, expected.TextureIndicesCount);
        Same(expected.xyz, actual.xyz, expected.XyzCount);
        Same(expected.Uv, actual.Uv, expected.UvCount);
        Same(expected.Flags, actual.Flags, expected.VerticesCount);
        Same(expected.Normals, actual.Normals, expected.VerticesCount);
        Same(expected.Rgba, actual.Rgba, expected.RgbaCount);
        Same(expected.Indices, actual.Indices, expected.IndicesCount);
        Assert.Equal(expected.CustomInts?.Count, actual.CustomInts?.Count);
        Assert.Equal(expected.CustomFloats?.Count, actual.CustomFloats?.Count);
        if (expected.CustomInts != null) Same(expected.CustomInts.Values, actual.CustomInts.Values, expected.CustomInts.Count);
        if (expected.CustomFloats != null) Same(expected.CustomFloats.Values, actual.CustomFloats.Values, expected.CustomFloats.Count);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void SplitMatchesFilteredGameMeshes(bool consume, bool multiplePages, bool animated)
    {
        short[] passes = [3, 0, 3 + 1024, -1, 0, 0, 0, 3, 3, 2, 3];
        Check(Data(passes, multiplePages, animated), consume, consume && !multiplePages);
    }

    [Fact]
    public void SingleWindowInTruckBodyReusesInputStorage()
    {
        // Factory Kamaz has 31,868 vertices, with one six-face pane.
        var passes = new short[7967];
        Array.Fill(passes, (short)3, 4408, 6);
        Check(Data(passes), consume: true, reuse: true);
    }

    private static void Check(MeshData input, bool consume, bool reuse)
    {
        var expectedSolid = input.EmptyClone();
        var expectedGlass = input.EmptyClone();
        expectedSolid.AddMeshData(input, i => (input.RenderPassesAndExtraBits[i] & 1023) != 3);
        expectedGlass.AddMeshData(input, i => (input.RenderPassesAndExtraBits[i] & 1023) == 3);
        int before = input.VerticesCount;
        var (solid, glass) = consume ? GlassEntityShapeRenderer.Split(input, consume: true) : GlassEntityShapeRenderer.Split(input);
        Assert.NotNull(glass);
        if (reuse)
        {
            Assert.Same(input, solid);
            Assert.Equal(glass.VerticesCount * 3, glass.xyz.Length);
        }
        else
        {
            Assert.NotSame(input, solid);
            Assert.Equal(before, input.VerticesCount);
        }
        Compare(expectedSolid, solid);
        Compare(expectedGlass, glass);
    }
}
