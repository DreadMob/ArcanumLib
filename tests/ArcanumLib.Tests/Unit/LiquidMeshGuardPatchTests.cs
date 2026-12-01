using ArcanumLib.Rendering;
using Vintagestory.API.Client;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class LiquidMeshGuardPatchTests
{
    [Fact]
    public void Repairs_Liquid_Mesh_Missing_CustomInts()
    {
        var mesh = new MeshData(4, 6);
        mesh.VerticesCount = 4;
        mesh.XyzFacesCount = 1;
        mesh.RenderPassesAndExtraBits = new short[] { (short)EnumChunkRenderPass.Liquid };
        mesh.CustomFloats = new CustomMeshDataPartFloat(8) { Count = 8 };
        mesh.CustomInts = null;

        bool repaired = LiquidMeshGuardPatch.RepairIfNeeded(mesh, EnumChunkRenderPass.Opaque);

        Assert.True(repaired);
        Assert.NotNull(mesh.CustomInts);
        Assert.Equal(4, mesh.CustomInts.Count);
        Assert.All(mesh.CustomInts.Values, v => Assert.Equal(268435456, v));
    }

    [Fact]
    public void Leaves_Healthy_Liquid_Mesh_Untouched()
    {
        var mesh = new MeshData(4, 6);
        mesh.VerticesCount = 4;
        mesh.XyzFacesCount = 1;
        mesh.RenderPassesAndExtraBits = new short[] { (short)EnumChunkRenderPass.Liquid };
        mesh.CustomFloats = new CustomMeshDataPartFloat(8) { Count = 8 };
        mesh.CustomInts = new CustomMeshDataPartInt(4) { Count = 4 };

        bool repaired = LiquidMeshGuardPatch.RepairIfNeeded(mesh, EnumChunkRenderPass.Opaque);

        Assert.False(repaired);
    }

    [Fact]
    public void Ignores_NonLiquid_Mesh()
    {
        var mesh = new MeshData(4, 6);
        mesh.VerticesCount = 4;
        mesh.XyzFacesCount = 1;
        mesh.RenderPassesAndExtraBits = new short[] { (short)EnumChunkRenderPass.Opaque };
        mesh.CustomFloats = new CustomMeshDataPartFloat(8) { Count = 8 };
        mesh.CustomInts = null;

        bool repaired = LiquidMeshGuardPatch.RepairIfNeeded(mesh, EnumChunkRenderPass.Opaque);

        Assert.False(repaired);
        Assert.Null(mesh.CustomInts);
    }
}
