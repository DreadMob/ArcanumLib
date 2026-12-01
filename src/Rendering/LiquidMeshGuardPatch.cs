using System;
using System.Collections.Concurrent;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Util;
using Vintagestory.Client.NoObf;

namespace ArcanumLib.Rendering;

/// <summary>
/// Guards vanilla <see cref="JsonTesselator.AddJsonModelDataToMesh"/> against a NullReferenceException
/// (JsonTesselator.cs:682) when a block mesh with <see cref="EnumChunkRenderPass.Liquid"/> faces has
/// <c>CustomFloats != null</c> while <c>CustomInts</c> is null or too short. Without this guard the
/// unhandled exception aborts <c>ChunkTesselator.NowProcessChunk</c> and leaves the entire 32×32×32 chunk
/// invisible for every client.
/// </summary>
internal static class LiquidMeshGuardPatch
{
    private const string HarmonyId = "arcanumlib.liquidmeshguard";
    private const int DefaultLiquidCustomInt = 268435456; // 0x10000000 — vanilla fallback in JsonTesselator

    private static readonly ConcurrentDictionary<string, byte> LoggedBlocks = new();
    private static Harmony? _harmony;
    private static ICoreClientAPI? _capi;

    internal static void Apply(ICoreClientAPI capi)
    {
        _capi = capi;
        if (_harmony != null) return;
        _harmony = new Harmony(HarmonyId);
        var target = AccessTools.Method(
            typeof(JsonTesselator),
            nameof(JsonTesselator.AddJsonModelDataToMesh),
            new[]
            {
                typeof(MeshData),
                typeof(int),
                typeof(TCTCache),
                typeof(IMeshPoolSupplier),
                typeof(float[]),
                typeof(IJsonTesselatorHooks),
                typeof(int),
            });
        if (target != null)
        {
            _harmony.Patch(target, prefix: new HarmonyMethod(typeof(LiquidMeshGuardPatch), nameof(Prefix)));
        }
    }

    internal static void Dispose()
    {
        _harmony?.UnpatchAll(HarmonyId);
        _harmony = null;
        _capi = null;
        LoggedBlocks.Clear();
    }

    internal static bool RepairIfNeeded(MeshData? sourceMesh, EnumChunkRenderPass fallbackPass)
    {
        if (sourceMesh?.CustomFloats == null) return false;
        int verts = sourceMesh.VerticesCount;
        if (verts <= 0) return false;

        bool intsBad = sourceMesh.CustomInts?.Values == null || sourceMesh.CustomInts.Values.Length < verts;
        bool floatsBad = sourceMesh.CustomFloats.Values == null || sourceMesh.CustomFloats.Values.Length < verts * 2;
        if (!intsBad && !floatsBad) return false;

        if (!HasLiquidFace(sourceMesh, fallbackPass)) return false;

        if (intsBad)
        {
            var part = new CustomMeshDataPartInt(verts) { Count = verts };
            part.Values.Fill(DefaultLiquidCustomInt);
            if (sourceMesh.CustomInts?.Values is { } prev && prev.Length > 0)
                Array.Copy(prev, part.Values, Math.Min(prev.Length, verts));
            sourceMesh.CustomInts = part;
        }
        if (floatsBad)
        {
            var part = new CustomMeshDataPartFloat(verts * 2) { Count = verts * 2 };
            if (sourceMesh.CustomFloats.Values is { } prev && prev.Length > 0)
                Array.Copy(prev, part.Values, Math.Min(prev.Length, verts * 2));
            sourceMesh.CustomFloats = part;
        }
        return true;
    }

    private static bool HasLiquidFace(MeshData mesh, EnumChunkRenderPass fallbackPass)
    {
        var passes = mesh.RenderPassesAndExtraBits;
        if (passes == null || passes.Length == 0)
            return fallbackPass == EnumChunkRenderPass.Liquid;
        int faces = Math.Min(mesh.XyzFacesCount, passes.Length);
        for (int i = 0; i < faces; i++)
        {
            int p = passes[i];
            if (p >= 1024) p &= 0x3FF;
            if (p == (int)EnumChunkRenderPass.Liquid) return true;
        }
        return false;
    }

    private static void Prefix(MeshData sourceMesh, TCTCache vars)
    {
        if (sourceMesh?.CustomFloats == null) return;
        int verts = sourceMesh.VerticesCount;
        if (sourceMesh.CustomInts?.Values != null && sourceMesh.CustomInts.Values.Length >= verts
            && sourceMesh.CustomFloats.Values != null && sourceMesh.CustomFloats.Values.Length >= verts * 2)
            return;

        if (RepairIfNeeded(sourceMesh, vars?.RenderPass ?? EnumChunkRenderPass.Opaque))
        {
            string code = vars?.block?.Code?.ToShortString() ?? "<unknown>";
            if (LoggedBlocks.TryAdd(code, 0))
            {
                _capi?.Logger?.Warning(
                    "[ArcanumLib] Repaired Liquid mesh missing CustomInts on block '{0}' at {1},{2},{3} (verts={4}) to prevent chunk tesselation crash.",
                    code, vars?.posX ?? 0, vars?.posY ?? 0, vars?.posZ ?? 0, verts);
            }
        }
    }
}
