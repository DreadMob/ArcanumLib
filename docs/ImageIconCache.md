---
layout: default
title: ImageIconCache
parent: "Arcanum GUI Toolkit"
nav_order: 2
---

# ImageIconCache

## What is it for?

`ImageIconCache` loads and caches icon `ImageSurface` instances from the Vintage Story asset pipeline. It supports PNG, JPEG, GIF, BMP, ICO, WBMP, WebP, HEIF, DNG, KTX, PKM and ASTC through `SkiaSharp.SKCodec`. It converts decoded images into a Cairo-compatible ARGB32 surface, applies alpha pre-multiplication, and removes near-transparent noise pixels so icons render correctly with `Context.Paint`.

## When to use it

- Display PNG, JPEG, GIF, BMP, ICO, WebP, HEIF, and other `SKCodec` formats in a GUI without converting them to the texture atlas.
- Clip an icon to a circle, hexagon, or diamond.
- Avoid first-render stalls by preloading frequently shown icons.
- Safely release cached surfaces when the client world is unloaded.

## Quick example

```csharp
using ArcanumLib.Gui.Icons;
using ArcanumLib.Gui.Theme;
using Cairo;

static bool DrawBadge(Context ctx)
    => ImageIconCache.TryDrawIcon(
        ctx: ctx,
        assetPath: "mydomain:textures/icons/myicon.webp",
        cx: 50.0,
        cy: 50.0,
        radius: 32.0,
        color: new RGBA(1.0, 1.0, 1.0, 1.0),
        fit: IconFit.Circle,
        tint: false);
```

## API overview

| Parameter | Type | Description |
|-----------|------|-------------|
| `ctx` | `Cairo.Context` | The Cairo context to draw into. |
| `assetPath` | `string` | Vintage Story asset path, e.g. `domain:path/to/icon`. |
| `cx` | `double` | Center X of the icon area. |
| `cy` | `double` | Center Y of the icon area. |
| `radius` | `double` | Half-size of the square area the icon fits into. |
| `color` | `RGBA` | Tint or overlay color. |
| `fit` | `IconFit` | `None`, `Circle`, `Hexagon` or `Diamond` clipping shape. |
| `tint` | `bool` | If `true`, the image is masked with the given color. If `false`, the image is painted directly and alpha is applied. |

`TryDrawIcon` returns false when an asset is unavailable. Use `ImageIconCache.Preload(path)` to load a known asset before drawing. Use `ImageIconCache.Evict(path)` to release one image or allow an immediate retry after an asset reload.

## Missing assets

ArcanumLib initializes the shared cache at client startup and disposes it on world unload. Use it on the render thread. Disposing this cache from a dialog would affect other mods too.

By default, the cache remembers up to 1024 missing paths and waits 60 seconds before retrying. The oldest misses leave first. This limit applies only to misses. A client host that controls the shared policy can call `ImageIconCache.Init(capi, missingRetryMs: 15000, maxMissing: 256)`. Zero delay disables suppression. Capacity must be positive. Calling `Init(capi)` again for the same client preserves that policy.

### `IconFit`

```csharp
public enum IconFit
{
    None,    // draw inside the square without clipping
    Circle,  // clip to a circle
    Hexagon, // clip to a regular hexagon
    Diamond  // clip to a diamond (square rotated 45 degrees)
}
```
