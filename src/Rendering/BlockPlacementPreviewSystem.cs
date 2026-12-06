#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace ArcanumLib.Rendering;

/// <summary>Result of planning a client-side block placement preview ghost.</summary>
public readonly record struct BlockPlacementPreviewPlan(Block Block, BlockPos Position, bool CanPlace);

/// <summary>
/// Optional custom preview provider for mods with specialized placement rules (e.g. walkways, wall-mounted lamps,
/// custom doors). Standard multiblock structures (<see cref="BlockBehaviorMultiblock"/>) do not need a provider —
/// simply call <see cref="BlockPlacementPreviewSystem.RegisterMultiblockDomain"/> on client startup.
/// </summary>
public interface IBlockPlacementPreviewProvider
{
    bool CanPreview(Block heldBlock);

    /// <summary>Return <c>null</c> to hide the ghost for the current aim/target.</summary>
    BlockPlacementPreviewPlan? PlanPreview(
        ICoreClientAPI capi,
        IClientPlayer player,
        BlockSelection sel,
        Block heldBlock,
        ItemStack heldStack);

    /// <summary>Optional extra integer folded into the replan cache key (e.g. tool/placement mode).</summary>
    int GetStateKey(IClientPlayer player, Block heldBlock) => 0;

    /// <summary>
    /// Optional dynamic refresh interval in milliseconds:
    /// <c>0</c> = replan only when target/facing/state key changes;
    /// <c>&lt; 0</c> = replan every frame;
    /// <c>&gt; 0</c> = replan at least every N ms.
    /// </summary>
    int DynamicRefreshMs(Block heldBlock) => 0;
}

/// <summary>
/// Shared client-side ModSystem rendering translucent 3D placement ghosts (green when placeable, red when blocked)
/// for registered multiblock domains and custom <see cref="IBlockPlacementPreviewProvider"/>s.
/// </summary>
public sealed class BlockPlacementPreviewSystem : ModSystem, IRenderer
{
    public double RenderOrder => 0.5;
    public int RenderRange => 64;

    private ICoreClientAPI? _capi;
    private readonly HashSet<string> _multiblockDomains = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IBlockPlacementPreviewProvider> _providers = new();
    private readonly Dictionary<int, MultiTextureMeshRef> _meshes = new();
    private readonly Matrixf _mv = new();

    private Block? _ghostBlock;
    private BlockPos? _ghostPos;
    private bool _ok;
    private string? _key;
    private long _nextDynamicCheck;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        _capi = api;
        api.Event.RegisterRenderer(this, EnumRenderStage.Opaque, "arcanumlib-blockplacementpreview");
    }

    /// <summary>Enables automatic 3D placement ghosts for every <see cref="BlockBehaviorMultiblock"/> block in <paramref name="domain"/>.</summary>
    public void RegisterMultiblockDomain(string domain)
    {
        if (!string.IsNullOrWhiteSpace(domain))
            _multiblockDomains.Add(domain.Trim());
    }

    public void RegisterProvider(IBlockPlacementPreviewProvider provider)
    {
        if (provider != null && !_providers.Contains(provider))
            _providers.Add(provider);
    }

    public void UnregisterProvider(IBlockPlacementPreviewProvider provider)
        => _providers.Remove(provider);

    public bool HandlesBlock(Block block)
    {
        if (block == null) return false;
        for (int i = 0; i < _providers.Count; i++)
        {
            if (_providers[i].CanPreview(block)) return true;
        }
        return IsRegisteredMultiblock(block);
    }

    private bool IsRegisteredMultiblock(Block block)
        => block.Code?.Domain is { Length: > 0 } domain
           && _multiblockDomains.Contains(domain)
           && block.HasBehavior<BlockBehaviorMultiblock>();

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        var capi = _capi;
        if (capi == null) return;
        var player = capi.World.Player;
        var entity = player?.Entity;
        var sel = player?.CurrentBlockSelection;
        var slot = player?.InventoryManager?.ActiveHotbarSlot;
        if (entity == null || sel?.Face == null || slot?.Itemstack == null) { _key = null; return; }

        if (slot.Itemstack.Collectible is not Block heldBlock) { _key = null; return; }

        IBlockPlacementPreviewProvider? provider = null;
        for (int i = 0; i < _providers.Count; i++)
        {
            if (_providers[i].CanPreview(heldBlock)) { provider = _providers[i]; break; }
        }
        if (provider == null && !IsRegisteredMultiblock(heldBlock)) { _key = null; return; }

        int quadrant = (int)Math.Round(entity.Pos.Yaw / (Math.PI / 2)) & 3;
        int extraState = provider?.GetStateKey(player!, heldBlock) ?? 0;
        string key = $"{heldBlock.Id}|{sel.Position}|{sel.Face.Index}|{quadrant}|{entity.Controls.ShiftKey}|{extraState}";

        int refreshMs = provider?.DynamicRefreshMs(heldBlock) ?? 0;
        long now = capi.World.ElapsedMilliseconds;
        bool forceRefresh = refreshMs < 0 || (refreshMs > 0 && now >= _nextDynamicCheck);

        if (forceRefresh || key != _key)
        {
            if (refreshMs > 0) _nextDynamicCheck = now + refreshMs;
            _key = key;
            var plan = provider != null
                ? provider.PlanPreview(capi, player!, sel, heldBlock, slot.Itemstack)
                : PlanDefaultMultiblock(capi, player!, sel, heldBlock, slot.Itemstack);
            if (plan is { } p)
            {
                _ghostBlock = p.Block;
                _ghostPos = p.Position;
                _ok = p.CanPlace;
            }
            else
            {
                _ghostBlock = null;
                _ghostPos = null;
                _ok = false;
            }
        }

        if (_ghostBlock == null || _ghostPos == null) return;
        var mesh = MeshOf(capi, _ghostBlock);
        if (mesh == null) return;

        var rpi = capi.Render;
        var cam = entity.CameraPos;
        rpi.GlToggleBlend(true, EnumBlendMode.Standard);
        var prog = rpi.PreparedStandardShader(_ghostPos.X, _ghostPos.Y, _ghostPos.Z);
        _mv.Identity().Translate((float)(_ghostPos.X - cam.X), (float)(_ghostPos.Y - cam.Y + 0.005), (float)(_ghostPos.Z - cam.Z));
        prog.ModelMatrix = _mv.Values;
        prog.ViewMatrix = rpi.CameraMatrixOriginf;
        prog.ProjectionMatrix = rpi.CurrentProjectionMatrix;
        prog.RgbaTint = _ok ? new Vec4f(0.6f, 1f, 0.6f, 0.45f) : new Vec4f(1f, 0.35f, 0.35f, 0.45f);
        prog.RgbaGlowIn = _ok ? new Vec4f(0.3f, 1f, 0.3f, 0.3f) : new Vec4f(1f, 0.2f, 0.2f, 0.3f);
        prog.ExtraGlow = 40;
        prog.AlphaTest = 0.05f;
        rpi.GLDepthMask(false);
        rpi.RenderMultiTextureMesh(mesh, "tex");
        rpi.GLDepthMask(true);
        prog.Stop();
        rpi.GlToggleBlend(false);
    }

    /// <summary>Computes the target placement position (in-place if replaceable, else adjacent along the aimed face).</summary>
    public static BlockPos ResolveTargetPos(IBlockAccessor ba, BlockSelection sel, Block heldBlock)
    {
        var target = sel.Position.Copy();
        var at = ba.GetBlock(target);
        if (!at.IsReplacableBy(heldBlock))
            target = sel.Position.AddCopy(sel.Face);
        return target;
    }

    /// <summary>
    /// Standard multiblock orientation &amp; placement check supporting <see cref="BlockBehaviorHorizontalAttachable"/>,
    /// <see cref="ILookAwarePlacement"/> (including <c>arcanumlib.FacePlayer</c>), and <c>orientation</c>/<c>side</c>/<c>horizontalorientation</c> variants.
    /// </summary>
    public static BlockPlacementPreviewPlan PlanDefaultMultiblock(
        ICoreClientAPI capi,
        IClientPlayer player,
        BlockSelection sel,
        Block heldBlock,
        ItemStack heldStack)
    {
        var target = ResolveTargetPos(capi.World.BlockAccessor, sel, heldBlock);
        var placement = sel.Clone();
        placement.Position = target;
        placement.DidOffset = !target.Equals(sel.Position);

        Block multiblock = ResolveOrientedVariant(capi, player, sel, placement, heldBlock, heldStack);
        string failureCode = "";
        bool ok = multiblock.CanPlaceBlock(capi.World, player, placement, ref failureCode);
        return new BlockPlacementPreviewPlan(multiblock, target, ok);
    }

    public static Block ResolveOrientedVariant(
        ICoreClientAPI capi,
        IClientPlayer player,
        BlockSelection sel,
        BlockSelection placement,
        Block heldBlock,
        ItemStack heldStack)
    {
        Block resolved = heldBlock;
        if (heldBlock.HasBehavior<BlockBehaviorHorizontalAttachable>() && heldBlock.Variant != null && heldBlock.Variant.ContainsKey("side"))
        {
            string attachSide = sel.Face.IsHorizontal ? sel.Face.Opposite.Code : Block.SuggestedHVOrientation(player, placement)[0].Code;
            if (heldBlock.Variant["side"] != attachSide
                && capi.World.GetBlock(heldBlock.CodeWithVariant("side", attachSide)) is { Id: > 0 } attached)
            {
                resolved = attached;
            }
        }
        else if (heldBlock.BlockBehaviors.OfType<ILookAwarePlacement>().FirstOrDefault() is { } lookAware)
        {
            resolved = lookAware.GetLookAwareBlockVariant(player, heldStack, placement);
        }
        else if (heldBlock.Variant != null && heldBlock.Variant.ContainsKey("orientation"))
        {
            var suggested = Block.SuggestedHVOrientation(player, placement)[0].Opposite.Code;
            if (heldBlock.Variant["orientation"] != suggested
                && capi.World.GetBlock(heldBlock.CodeWithVariant("orientation", suggested)) is { Id: > 0 } oriented)
            {
                resolved = oriented;
            }
        }
        else if (heldBlock.Variant != null && heldBlock.Variant.ContainsKey("side"))
        {
            var suggested = Block.SuggestedHVOrientation(player, placement)[0].Code;
            if (heldBlock.Variant["side"] != suggested
                && capi.World.GetBlock(heldBlock.CodeWithVariant("side", suggested)) is { Id: > 0 } oriented)
            {
                resolved = oriented;
            }
        }
        else if (heldBlock.Variant != null && heldBlock.Variant.ContainsKey("horizontalorientation"))
        {
            var suggested = Block.SuggestedHVOrientation(player, placement)[0].Code;
            if (heldBlock.Variant["horizontalorientation"] != suggested
                && capi.World.GetBlock(heldBlock.CodeWithVariant("horizontalorientation", suggested)) is { Id: > 0 } oriented)
            {
                resolved = oriented;
            }
        }
        return resolved;
    }

    private MultiTextureMeshRef? MeshOf(ICoreClientAPI capi, Block block)
    {
        if (_meshes.TryGetValue(block.Id, out var cached)) return cached;
        capi.Tesselator.TesselateBlock(block, out var mesh);
        if (mesh == null) return null;
        return _meshes[block.Id] = capi.Render.UploadMultiTextureMesh(mesh);
    }

    public override void Dispose()
    {
        _capi?.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
        foreach (var m in _meshes.Values) m.Dispose();
        _meshes.Clear();
        _providers.Clear();
        _multiblockDomains.Clear();
        _capi = null;
        base.Dispose();
    }
}
