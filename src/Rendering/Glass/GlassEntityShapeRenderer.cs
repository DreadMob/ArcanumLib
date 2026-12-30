#nullable enable
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace ArcanumLib.Rendering.Glass;

/// <summary>
/// Entity shape renderer that draws real see-through glass. The vanilla renderer draws a whole entity in
/// one opaque pass: a half-transparent pixel blends but still writes depth, so everything drawn later behind
/// the pane (cab, passengers, other entities, water) is hidden. Shape elements marked
/// <c>"renderPass": 3</c> (Transparent) are split off into their own mesh and drawn after the world's
/// transparent pass, blended, without writing depth, back faces culled. Everything else renders exactly as
/// with the vanilla "Shape" renderer. Entities only: chunk-meshed blocks get the same from the game itself,
/// which sorts faces of an element with <c>"renderPass": 3</c> into its transparent pool.
/// Use from data with <c>"renderer": "ArcanumGlassShape"</c> in the entity's client section.
/// </summary>
public class GlassEntityShapeRenderer : EntityShapeRenderer
{
    /// <summary>Entity renderer class name registered by ArcanumLib on the client.</summary>
    public const string ClassName = "ArcanumGlassShape";

    private const int TransparentPass = (int)EnumChunkRenderPass.Transparent;

    private MultiTextureMeshRef? _glassRef;

    /// <summary>Creates the renderer for <paramref name="entity"/>.</summary>
    public GlassEntityShapeRenderer(Entity entity, ICoreClientAPI api) : base(entity, api) { }

    /// <summary>Glass faces of <paramref name="mesh"/> (null when there are none) and the rest.</summary>
    public static (MeshData solid, MeshData? glass) Split(MeshData mesh) => Split(mesh, consume: false);

    // Only onMeshReady owns the incoming tessellation. Keep the public Split non-mutating.
    internal static (MeshData solid, MeshData? glass) Split(MeshData mesh, bool consume)
    {
        var passes = mesh.RenderPassesAndExtraBits;
        int faces = mesh.VerticesCount / mesh.VerticesPerFace;
        if (passes == null || mesh.RenderPassCount < faces) return (mesh, null);

        int panes = 0;
        for (int i = 0; i < faces; i++) if (IsGlass(passes[i])) panes++;
        if (panes == 0) return (mesh, null);

        if (panes < faces && StandardQuads(mesh, faces))
        {
            var body = consume ? mesh : Allocate(mesh, faces - panes);
            var windows = Allocate(mesh, panes);
            int b = 0, w = 0;
            for (int start = 0; start < faces;)
            {
                bool transparent = IsGlass(passes[start]);
                int end = start + 1;
                while (end < faces && IsGlass(passes[end]) == transparent) end++;
                if (transparent) CopyFaces(mesh, start, windows, ref w, end - start);
                else CopyFaces(mesh, start, body, ref b, end - start);
                start = end;
            }
            Finish(body, b);
            Finish(windows, w);
            return (body, windows);
        }

        var solid = mesh.EmptyClone();
        solid.AddMeshData(mesh, i => !IsGlass(passes[i]));
        var glass = mesh.EmptyClone();
        glass.AddMeshData(mesh, i => IsGlass(passes[i]));
        return (solid, glass);
    }

    // Single atlas page, four vertices per face, optional joint and damage channels.
    // Leave other layouts and texture remapping to the game's filtered AddMeshData.
    private static bool StandardQuads(MeshData m, int faces)
    {
        static bool Scalar<T>(CustomMeshDataPart<T>? part, int count) where T : struct =>
            part == null || (part.Count == count && part.InterleaveSizes is [1] &&
                part.InterleaveStride == 0 && part.InterleaveOffsets is null or [0] &&
                !part.Instanced && part.BaseOffset == 0 && part.StaticDraw);
        return m.VerticesPerFace == 4 && m.IndicesPerFace == 6 &&
            m.VerticesCount == 4 * faces && m.IndicesCount == 6 * faces &&
            m.TextureIds is { Length: 1 } && m.TextureIndicesCount == faces &&
            m.Uv != null && m.Rgba != null && m.Flags != null &&
            !m.XyzInstanced && !m.UvInstanced && !m.RgbaInstanced && !m.FlagsInstanced && !m.IndicesInstanced &&
            m.XyzOffset == 0 && m.UvOffset == 0 && m.RgbaOffset == 0 && m.FlagsOffset == 0 &&
            m.NormalsOffset == 0 && m.IndicesOffset == 0 && m.mode == default &&
            m.CustomShorts == null && m.CustomBytes == null &&
            Scalar(m.CustomInts, m.VerticesCount) && Scalar(m.CustomFloats, m.VerticesCount);
    }

    private static MeshData Allocate(MeshData source, int faces)
    {
        int n = 4 * faces;
        var result = new MeshData(n, 6 * faces, withNormals: source.Normals != null)
            { TextureIds = [source.TextureIds[0]] };
        if (source.CustomInts is { } ints)
            result.CustomInts = new CustomMeshDataPartInt(n)
                { InterleaveSizes = [1], InterleaveOffsets = ints.InterleaveOffsets == null ? null : [0] };
        if (source.CustomFloats is { } floats)
            result.CustomFloats = new CustomMeshDataPartFloat(n)
                { InterleaveSizes = [1], InterleaveOffsets = floats.InterleaveOffsets == null ? null : [0] };
        return result;
    }

    private static void CopyFaces(MeshData src, int first, MeshData dst, ref int written, int count)
    {
        int from = 4 * first, to = 4 * written, n = 4 * count;
        written += count;
        if (src == dst && from == to) return;
        // A window may be just six of several thousand faces. Shift entire runs towards
        // the front. Array.Copy handles the overlap and indices are read before overwrite.
        Array.Copy(src.xyz, from * 3, dst.xyz, to * 3, n * 3);
        Array.Copy(src.Uv, from * 2, dst.Uv, to * 2, n * 2);
        Array.Copy(src.Rgba, from * 4, dst.Rgba, to * 4, n * 4);
        Array.Copy(src.Flags, from, dst.Flags, to, n);
        if (src.Normals != null) Array.Copy(src.Normals, from, dst.Normals, to, n);
        if (src.CustomInts != null) Array.Copy(src.CustomInts.Values, from, dst.CustomInts.Values, to, n);
        if (src.CustomFloats != null) Array.Copy(src.CustomFloats.Values, from, dst.CustomFloats.Values, to, n);
        int start = 6 * first, target = 6 * (written - count);
        for (int i = 0; i < 6 * count; i++) dst.Indices[target + i] = src.Indices[start + i] + (to - from);
    }

    private static void Finish(MeshData mesh, int faces)
    {
        mesh.VerticesCount = 4 * faces;
        mesh.IndicesCount = 6 * faces;
        mesh.TextureIndicesCount = faces; // all zero, one atlas page
        if (mesh.CustomInts != null) mesh.CustomInts.Count = mesh.VerticesCount;
        if (mesh.CustomFloats != null) mesh.CustomFloats.Count = mesh.VerticesCount;
        // Match filtered AddMeshData, which discards per-face tessellator metadata.
        mesh.RenderPassCount = mesh.XyzFacesCount = mesh.ColorMapIdsCount = mesh.NormalsCount = 0;
    }

    // the low bits hold the pass; +1024 marks DisableRandomDrawOffset
    private static bool IsGlass(short pass) => (pass & 0x3ff) == TransparentPass;

    /// <inheritdoc />
    protected override void onMeshReady(MeshData meshData)
    {
        var (solid, glass) = Split(meshData, consume: true);
        _glassRef?.Dispose();
        _glassRef = null;
        if (glass != null && glass.VerticesCount > 0 && !capi.IsShuttingDown)
            _glassRef = capi.Render.UploadMultiTextureMesh(glass);
        base.onMeshReady(solid);
    }

    /// <inheritdoc />
    public override void DoRender3DAfterOIT(float dt, bool isShadowPass)
    {
        base.DoRender3DAfterOIT(dt, isShadowPass);
        // glass casts no shadow
        if (isShadowPass || isSpectator || _glassRef == null) return;
        var animator = entity.AnimManager?.Animator;
        if (animator == null) return;

        var render = capi.Render;
        var prog = render.GetEngineShader(EnumShaderProgram.Entityanimated);
        prog.Use();
        // the same uniforms the game sets for its batched entity pass (SystemRenderEntities)
        prog.Uniform("rgbaAmbientIn", render.AmbientColor);
        prog.Uniform("rgbaFogIn", render.FogColor);
        prog.Uniform("fogMinIn", render.FogMin);
        prog.Uniform("fogDensityIn", render.FogDensity);
        prog.UniformMatrix("projectionMatrix", render.CurrentProjectionMatrix);
        prog.Uniform("alphaTest", 0.01f);
        prog.Uniform("lightPosition", capi.Render.ShaderUniforms.LightPosition3D);
        prog.Uniform("rgbaLightIn", lightrgbs);
        prog.Uniform("extraGlow", entity.Properties.Client.GlowLevel);
        prog.UniformMatrix("modelMatrix", ModelMat);
        prog.UniformMatrix("viewMatrix", render.CameraMatrixOriginf);
        prog.Uniform("addRenderFlags", AddRenderFlags);
        prog.Uniform("windWaveIntensity", (float)WindWaveIntensity);
        prog.Uniform("entityId", (int)entity.EntityId);
        prog.Uniform("glitchFlicker", 0);
        prog.Uniform("glitchEffectStrength", 0f);
        prog.Uniform("frostAlpha", 0f);
        prog.Uniform("waterWaveCounter", render.ShaderUniforms.WaterWaveCounter);
        prog.Uniform("renderColor", ColorUtil.WhiteArgbVec);
        prog.UBOs["Animation"].Update(animator.Matrices, 0, animator.MaxJointId * 16 * 4);

        render.GlToggleBlend(true, EnumBlendMode.Standard);
        render.GlEnableCullFace();
        render.GLDepthMask(false);
        render.RenderMultiTextureMesh(_glassRef, "entityTex", 0);
        render.GLDepthMask(true);
        render.GlDisableCullFace();
        prog.Stop();
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        base.Dispose();
        _glassRef?.Dispose();
        _glassRef = null;
    }
}
