using System;
using System.Collections.Generic;
using System.Text;
using Cairo;
using ArcanumLib.Gui.Icons;
using ArcanumLib.Gui.Theme;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace ArcanumLib.Gui.Controls
{
    /// <summary>
    /// Cairo-rendered scrollable content element for custom info tabs.
    /// Renders sections with decorative icons, section headers, entry bullets,
    /// and wrapped text — all drawn via Cairo for a polished look.
    /// Decoration is data-driven: the tab data carries a decorPrefix whose
    /// localization keys select which icon style to use.
    /// </summary>
    public class GuiElementCustomTabContent : GuiElement
    {
        private readonly CustomTabData tabData;
        private LoadedTexture contentTexture;
        private double scrollY;
        private double maxScrollY;
        private double totalContentHeight;

        // Layout tokens
        private double PadX => scaled(12.0);
        private double PadTop => scaled(8.0);
        private double EntryGap => scaled(6.0);
        private double TitleSize => Math.Round(scaled(18.0));
        private double IntroSize => Math.Round(scaled(15.0));
        private double NameSize => Math.Round(scaled(16.0));
        private double DescSize => Math.Round(scaled(15.0));
        private double IconSize => scaled(10.0);
        private double DividerPad => scaled(8.0);
        private double LineHeightMul => 1.35;

        /// <summary>
        /// Scrollbar callback set by the composer.
        /// </summary>
        public Action<float>? OnScroll;

        /// <summary>
        /// Optional localization resolver. If set, called to resolve localization keys
        /// (strings containing ':'). If null, falls back to <see cref="Lang.Get" />.
        /// Consumers with custom localization systems should set this.
        /// </summary>
        public static Func<string, string>? Resolver { get; set; }

        /// <summary>Total height of all rendered tab content, used for scrolling.</summary>
        public double TotalContentHeight => totalContentHeight;

        /// <summary>Creates a tab content element bound to the given tab data.</summary>
        /// <param name="capi">The client API instance.</param>
        /// <param name="bounds">The bounds of this element.</param>
        /// <param name="data">Tab metadata and content description.</param>
        public GuiElementCustomTabContent(ICoreClientAPI capi, ElementBounds bounds, CustomTabData data)
            : base(capi, bounds)
        {
            tabData = data;
            contentTexture = new LoadedTexture(capi);
        }

        /// <summary>Composes the static tab background and triggers texture regeneration.</summary>
        /// <param name="ctxStatic">The Cairo context for static composition.</param>
        /// <param name="surfaceStatic">The image surface to draw onto.</param>
        public override void ComposeElements(Context ctxStatic, ImageSurface surfaceStatic)
        {
            RegenerateTexture();
        }

        /// <summary>Sets the vertical scroll position, clamped to the valid range.</summary>
        /// <param name="value">The target scroll offset in pixels.</param>
        public void SetScroll(double value)
        {
            scrollY = Math.Max(0, Math.Min(maxScrollY, value));
        }

        /// <summary>Synchronizes the scrollbar heights with the current content and viewport.</summary>
        /// <param name="sb">The scrollbar to update.</param>
        public void UpdateScrollbar(ArcanumScrollbar sb)
        {
            if (sb == null) return;
            sb.SetHeights((float)Bounds.InnerHeight, (float)totalContentHeight);
        }

        /// <summary>Handles mouse wheel scrolling within the tab content.</summary>
        /// <param name="api">The client API instance.</param>
        /// <param name="args">The mouse wheel event arguments.</param>
        public override void OnMouseWheel(ICoreClientAPI api, MouseWheelEventArgs args)
        {
            if (args.IsHandled) return;
            if (maxScrollY <= 0) return;
            double delta = -args.delta * scaled(20.0);
            double newScroll = scrollY + delta;
            newScroll = Math.Max(0, Math.Min(maxScrollY, newScroll));
            if (Math.Abs(newScroll - scrollY) > 0.1)
            {
                scrollY = newScroll;
                OnScroll?.Invoke((float)(scrollY / Math.Max(1, maxScrollY)));
                args.SetHandled(true);
            }
        }

        private static string ResolveKeyOrText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value ?? "";
            if (Resolver != null && LooksLikeLangKey(value))
                return Resolver(value);
            if (LooksLikeLangKey(value))
            {
                string resolved = Lang.Get(value);
                return string.IsNullOrEmpty(resolved) ? value : resolved;
            }
            return value;
        }

        private static bool LooksLikeLangKey(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.IndexOf(':') > 0;
        }

        private void RegenerateTexture()
        {
            Bounds.CalcWorldBounds();
            int width = Math.Max(1, (int)Bounds.InnerWidth);
            int height = Math.Max(1, (int)Bounds.InnerHeight);

            // First pass: measure total content height
            double measuredHeight = MeasureContent(width);
            totalContentHeight = measuredHeight;
            maxScrollY = Math.Max(0, measuredHeight - height);
            if (scrollY > maxScrollY) scrollY = maxScrollY;

            // Render texture — use a tall surface to fit all content, then clip during render
            // Fill with an opaque background matching the dialog surface so Cairo text
            // antialiasing composites correctly (transparent backgrounds produce ghostly edges).
            int texHeight = Math.Max(height, (int)Math.Ceiling(measuredHeight + scaled(16)));
            using var surface = new ImageSurface(Format.Argb32, width, texHeight);
            using var ctx = new Context(surface);
            var bg = ArcanumGuiTheme.SurfaceBase;
            ctx.SetSourceRGBA(bg.R, bg.G, bg.B, 1.0);
            ctx.Paint();

            DrawContent(ctx, width);

            TryGenerateTexture(surface, ref contentTexture);
        }

        // Use the same Cairo font metrics, dividers and line breaks as the visible pass.
        private double MeasureContent(int width)
        {
            using var surface = new ImageSurface(Format.Argb32, 1, 1);
            using var ctx = new Context(surface);
            return DrawContent(ctx, width);
        }

        private static string StripFontTags(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new StringBuilder();
            bool inTag = false;
            foreach (char c in text)
            {
                if (c == '<') { inTag = true; continue; }
                if (c == '>') { inTag = false; continue; }
                if (!inTag) sb.Append(c);
            }
            return sb.ToString();
        }

        private double DrawContent(Context ctx, int width)
        {
            if (tabData?.sections == null || tabData.sections.Count == 0) return 0;

            double textW = width - PadX * 2;
            double y = PadTop;

            // Resolve decoration
            string? decorPrefix = tabData.decorPrefix;
            bool useIcons = !string.IsNullOrWhiteSpace(decorPrefix);

            for (int sIdx = 0; sIdx < tabData.sections.Count; sIdx++)
            {
                var section = tabData.sections[sIdx];
                if (section == null) continue;

                // Section divider
                if (sIdx > 0)
                {
                    y += DividerPad;
                    CustomTabIconRenderer.DrawSectionDivider(ctx, PadX, y, textW, ArcanumGuiTheme.BorderSilver);
                    y += DividerPad + scaled(4);
                }

                // Section header with icon
                string title = ResolveKeyOrText(section.titleKey);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    double iconCx = PadX + IconSize * 0.5;
                    double iconCy = y + TitleSize * 0.5;

                    if (useIcons)
                        CustomTabIconRenderer.DrawSectionHeaderIcon(ctx, iconCx, iconCy, IconSize, ArcanumGuiTheme.Accent);

                    ctx.SelectFontFace("Sans", FontSlant.Normal, FontWeight.Bold);
                    ctx.SetFontSize(TitleSize);
                    ctx.SetSourceRGBA(
                        ArcanumGuiTheme.AccentBright.R,
                        ArcanumGuiTheme.AccentBright.G,
                        ArcanumGuiTheme.AccentBright.B, 1.0);
                    double textStartX = PadX + (useIcons ? IconSize * 1.6 : 0);
                    y += DrawWrappedText(ctx, title, textStartX, y, textW - (textStartX - PadX), TitleSize);
                }

                // Section intro
                if (!string.IsNullOrWhiteSpace(section.introKey))
                {
                    string intro = ResolveKeyOrText(section.introKey);
                    if (!string.IsNullOrWhiteSpace(intro))
                    {
                        ctx.SelectFontFace("Sans", FontSlant.Normal, FontWeight.Normal);
                        ctx.SetFontSize(IntroSize);
                        ctx.SetSourceRGBA(
                            ArcanumGuiTheme.StatusActive.R,
                            ArcanumGuiTheme.StatusActive.G,
                            ArcanumGuiTheme.StatusActive.B, 1.0);
                        y += DrawWrappedText(ctx, StripFontTags(intro), PadX, y, textW, IntroSize) + scaled(4);
                    }
                }

                y += scaled(2);

                // Entries
                if (section.entries != null)
                {
                    bool first = true;
                    foreach (var entry in section.entries)
                    {
                        if (entry == null) continue;
                        if (!first) y += EntryGap;
                        first = false;

                        string name = ResolveKeyOrText(entry.nameKey);
                        string desc = ResolveKeyOrText(entry.descKey);

                        // Entry bullet/star icon
                        if (useIcons && !string.IsNullOrWhiteSpace(name))
                        {
                            double bulletCx = PadX + IconSize * 0.5;
                            double bulletCy = y + NameSize * 0.55;
                            if (entry.isActive)
                                CustomTabIconRenderer.DrawActiveStar(ctx, bulletCx, bulletCy, IconSize * 0.5, ArcanumGuiTheme.AccentBright);
                            else
                                CustomTabIconRenderer.DrawEntryBullet(ctx, bulletCx, bulletCy, IconSize, ArcanumGuiTheme.Accent);
                        }

                        // Entry name
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            ctx.SelectFontFace("Sans", FontSlant.Normal, FontWeight.Bold);
                            ctx.SetFontSize(NameSize);
                            RGBA nameColor = entry.isActive ? ArcanumGuiTheme.Highlight : ArcanumGuiTheme.TextPrimary;
                            ctx.SetSourceRGBA(nameColor.R, nameColor.G, nameColor.B, 1.0);
                            double nameX = PadX + (useIcons ? IconSize * 1.6 : 0);
                            y += DrawWrappedText(ctx, name, nameX, y, textW - (nameX - PadX), NameSize);
                        }

                        // Entry description (wrapped)
                        if (!string.IsNullOrWhiteSpace(desc))
                        {
                            string cleanDesc = StripFontTags(desc);
                            double descX = PadX + (useIcons ? IconSize * 1.6 : 0) + scaled(4);
                            double descW = textW - (descX - PadX);
                            ctx.SelectFontFace("Sans", FontSlant.Normal, FontWeight.Normal);
                            ctx.SetFontSize(DescSize);
                            ctx.SetSourceRGBA(
                                ArcanumGuiTheme.TextSecondary.R,
                                ArcanumGuiTheme.TextSecondary.G,
                                ArcanumGuiTheme.TextSecondary.B, 1.0);
                            y += DrawWrappedText(ctx, cleanDesc, descX, y, descW, DescSize);
                        }
                    }
                }

                y += scaled(6);
            }
            return Math.Ceiling(y);
        }

        // Cairo's toy text API has no font fallback for a missing check mark.
        private static void DrawLine(Context ctx, string text, double x, double top, double fontSize)
        {
            double baseline = Math.Round(top + fontSize * 0.85);
            x = Math.Round(x);
            int start = 0;
            for (int i = text.IndexOf('✓'); i >= 0; i = text.IndexOf('✓', start))
            {
                var prefix = text.Substring(start, i - start);
                ctx.MoveTo(x, baseline);
                ctx.ShowText(prefix);
                x += ctx.TextExtents(prefix).XAdvance;
                double w = ctx.TextExtents("✓").XAdvance;
                ctx.Save();
                ctx.LineWidth = Math.Max(1.5, fontSize * 0.11);
                ctx.MoveTo(x + w * 0.08, baseline - fontSize * 0.32);
                ctx.LineTo(x + w * 0.38, baseline - fontSize * 0.09);
                ctx.LineTo(x + w * 0.94, baseline - fontSize * 0.68);
                ctx.Stroke();
                ctx.Restore();
                x += w;
                start = i + 1;
            }
            ctx.MoveTo(Math.Round(x), baseline);
            ctx.ShowText(text.Substring(start));
        }

        private double DrawWrappedText(Context ctx, string text, double x, double y, double maxWidth, double fontSize)
        {
            string[] paragraphs = text.Split('\n');
            double lineH = fontSize * LineHeightMul;
            double curY = y;

            foreach (string para in paragraphs)
            {
                string trimmed = para.TrimEnd('\r').Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    curY += lineH * 0.5;
                    continue;
                }

                string[] words = trimmed.Split(' ');
                string current = "";

                foreach (string word in words)
                {
                    string test = string.IsNullOrEmpty(current) ? word : current + " " + word;
                    TextExtents ext = ctx.TextExtents(test);
                    if (ext.Width > maxWidth && !string.IsNullOrEmpty(current))
                    {
                        DrawLine(ctx, current, x, curY, fontSize);
                        curY += lineH;
                        current = word;
                    }
                    else
                    {
                        current = test;
                    }
                }

                if (!string.IsNullOrEmpty(current))
                {
                    DrawLine(ctx, current, x, curY, fontSize);
                    curY += lineH;
                }
            }

            return curY - y;
        }

        // A half-pixel origin makes the GPU blend adjacent glyph pixels on every line.
        internal static (float X, float Y) PixelOrigin(double x, double y, double scroll)
            => ((float)Math.Round(x), (float)Math.Round(y - scroll));

        /// <summary>Renders the cached tab content texture with the current scroll offset.</summary>
        /// <param name="deltaTime">Seconds elapsed since the previous frame.</param>
        public override void RenderInteractiveElements(float deltaTime)
        {
            if (contentTexture == null || contentTexture.TextureId == 0) return;
            var (x, y) = PixelOrigin(Bounds.absX, Bounds.absY, scrollY);
            api.Render.Render2DLoadedTexture(contentTexture, x, y);
        }

        /// <summary>Releases all resources used by the current object.</summary>
        public override void Dispose()
        {
            contentTexture?.Dispose();
            base.Dispose();
        }

        private void TryGenerateTexture(ImageSurface surface, ref LoadedTexture texture)
        {
            if (api?.Render == null) return;
            try
            {
                generateTexture(surface, ref texture);
            }
            catch (Exception ex)
            {
                api?.Logger?.Warning("[GuiElementCustomTabContent] Texture generation failed: {0}", ex.Message);
                texture?.Dispose();
                texture = new LoadedTexture(api);
            }
        }
    }
}
