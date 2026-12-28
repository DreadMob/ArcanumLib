using ArcanumLib.Common;
using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ArcanumLib.Hologram;

/// <summary>
/// Renders a single floating hologram above one <see cref="IHologramTextSource" />.
/// </summary>
public class SingleHologramRenderer : IRenderer, IDisposable
{
    /// <summary>Milliseconds between line-of-sight checks for each visible source.</summary>
    public int OcclusionCheckIntervalMs
    {
        get;
        set { ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); field = value; }
    } = 1000;

    private readonly ICoreClientAPI _capi;
    private readonly IHologramTextSource _source;
    private readonly HologramTextureOptions _options;
    private readonly string? _renderKey;
    private readonly Vec3d _worldPos = new();
    private readonly Vec3d _eyePos = new();
    private HologramTexture? _texture;
    private WorldTimer _occlusionTimer;
    private bool _isOccluded;

    /// <summary>Render priority within the Ortho stage.</summary>
    public double RenderOrder => 1.0;

    /// <summary>Recommended cull range for the renderer.</summary>
    public int RenderRange => (int)_source.GetHologramRange();

    /// <summary>
    /// Creates a renderer for the given source and options.
    /// </summary>
    /// <param name="capi">Client API.</param>
    /// <param name="source">The hologram data source.</param>
    /// <param name="options">Texture generation options.</param>
    /// <param name="renderKey">Optional render key. When provided the renderer is registered automatically.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="capi" /> is <see langword="null" />.</exception>
    public SingleHologramRenderer(ICoreClientAPI capi, IHologramTextSource source, HologramTextureOptions options, string? renderKey = null)
    {
        _capi = capi ?? throw new ArgumentNullException(nameof(capi));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _renderKey = renderKey;

        if (!string.IsNullOrEmpty(_renderKey))
            _capi.Event.RegisterRenderer(this, EnumRenderStage.Ortho, _renderKey);
    }

    /// <summary>Renders the hologram for this frame.</summary>
    /// <param name="deltaTime">The delta time value.</param>
    /// <param name="stage">The stage value.</param>
    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (stage != EnumRenderStage.Ortho) return;
        if (_capi?.World?.Player?.Entity?.Pos == null) return;
        if (!_source.IsHologramVisible()) return;

        var playerEntity = _capi.World.Player.Entity;
        var plrPos = playerEntity.Pos;
        var pos = _source.Position;
        _worldPos.Set(pos.X + 0.5, pos.Y + _source.GetHologramHeightOffset(), pos.Z + 0.5);

        double dx = plrPos.X - _worldPos.X;
        double dy = plrPos.Y - _worldPos.Y;
        double dz = plrPos.Z - _worldPos.Z;
        float range = _source.GetHologramRange();
        if (dx * dx + dy * dy + dz * dz > range * range) return;

        var rapi = _capi.Render;
        var screenPos = MatrixToolsd.Project(_worldPos,
            rapi.PerspectiveProjectionMat,
            rapi.PerspectiveViewMat,
            rapi.FrameWidth,
            rapi.FrameHeight);
        if (screenPos.Z < 0.0) return;

        float scale = HologramRenderUtils.ComputeScale((float)screenPos.Z);
        if (_texture != null && _texture.IsValid)
        {
            float cw = scale * _texture.Width;
            float ch = scale * _texture.Height;
            float cx = (float)screenPos.X - cw / 2f;
            float cy = rapi.FrameHeight - (float)screenPos.Y - ch;
            if (cx + cw < 0 || cx > rapi.FrameWidth || cy + ch < 0 || cy > rapi.FrameHeight)
                return;
        }

        if (!_source.IsHologramVisibleThroughWalls())
        {
            long nowMs = _capi.InWorldEllapsedMilliseconds;
            if (_occlusionTimer.TryStart(nowMs, OcclusionCheckIntervalMs))
            {
                _eyePos.Set(plrPos.X, plrPos.Y + playerEntity.LocalEyePos.Y, plrPos.Z);
                _isOccluded = HologramRenderUtils.IsOccluded(_capi, _eyePos, _worldPos, pos);
            }
            if (_isOccluded) return;
        }

        long version = _source.GetHologramVersion();
        if (_texture == null || _texture.Version != version || !_texture.IsValid)
        {
            string? text = _source.GetHologramText();
            if (string.IsNullOrWhiteSpace(text)) return;
            var options = _options.WithSourceColor(_source.GetHologramColor());
            _texture = HologramTextureGenerator.Generate(_capi, text, options, version, _texture);
        }

        if (_texture?.Texture == null || _texture.Texture.TextureId == 0) return;

        float w = scale * _texture.Width;
        float h = scale * _texture.Height;
        float posx = (float)screenPos.X - w / 2f;
        float posy = rapi.FrameHeight - (float)screenPos.Y - h;

        if (posx + w < 0 || posx > rapi.FrameWidth || posy + h < 0 || posy > rapi.FrameHeight)
            return;

        rapi.Render2DTexture(_texture.Texture.TextureId, posx, posy, w, h, 20f);
    }

    /// <summary>Invalidates the cached texture so it is rebuilt on the next frame.</summary>
    public void UpdateSettings()
    {
        _texture?.Dispose();
        _texture = null;
        _occlusionTimer = default;
    }

    /// <summary>Immediately invalidates the cached texture.</summary>
    public void ForceRegen()
    {
        UpdateSettings();
    }

    /// <summary>Disposes the texture and unregisters the renderer when it was registered.</summary>
    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;

        if (!string.IsNullOrEmpty(_renderKey))
            _capi?.Event?.UnregisterRenderer(this, EnumRenderStage.Ortho);
    }
}
