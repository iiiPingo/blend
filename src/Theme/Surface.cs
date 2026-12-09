using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    /// <summary>
    /// Smoked-glass materiality, directional specular rims, multi-pass feathered shadows,
    /// luminous primary accent fills, elevated cards, recessed input fields, alpha-safe GDI+ typography,
    /// and zero-leak 32-bit premultiplied UpdateLayeredWindow presentation over libmpv.
    /// </summary>
    static class Surface
    {
        static int ClampByte(int v) => v < 0 ? 0 : v > 255 ? 255 : v;
        static Color WithAlpha(Color c, int a) => Color.FromArgb(ClampByte(a), c.R, c.G, c.B);

        /// <summary>
        /// Draws a directional 1px vertical gradient specular glass rim (~16-18% white along the top edge
        /// tapering smoothly around the curves down to ~4-5% white along the bottom edge).
        /// </summary>
        public static void DrawSpecularRim(Graphics g, RectangleF r, float radius, Color topRim, Color bottomRim, float width = 1f)
        {
            if (r.Width < 2f || r.Height < 2f || (topRim.A == 0 && bottomRim.A == 0)) return;
            float inset = width * 0.5f;
            var ir = new RectangleF(r.X + inset, r.Y + inset, Math.Max(1f, r.Width - width), Math.Max(1f, r.Height - width));
            float rad = Math.Max(0f, radius - inset);
            var grad = Theme.CachedVerticalGrad(topRim, bottomRim, ir.Y, ir.Height);
            using (var pen = new Pen(grad, width))
            using (var path = Theme.Round(ir, rad))
            {
                g.DrawPath(pen, path);
            }
        }

        /// <summary>
        /// Paints a smoked-glass surface: subtle top-to-bottom obsidian/charcoal sheen gradient
        /// paired with a directional 1px vertical specular glass rim.
        /// </summary>
        public static void DrawSmokedGlass(Graphics g, RectangleF r, float radius, byte alpha = 232, float scale = 1f)
        {
            if (r.Width < 1f || r.Height < 1f || alpha == 0) return;
            float k = alpha / 255f;
            Color bodyTop = WithAlpha(Theme.GlassTop, alpha);
            Color bodyBot = WithAlpha(Theme.GlassBottom, alpha);
            Theme.FillGradient(g, r, bodyTop, bodyBot, radius);

            Color rimTop = WithAlpha(Theme.GlassRimTop, (int)Math.Round(Theme.GlassRimTop.A * k));
            Color rimBot = WithAlpha(Theme.GlassRimBottom, (int)Math.Round(Theme.GlassRimBottom.A * k));
            DrawSpecularRim(g, r, radius, rimTop, rimBot, Math.Max(1f, 0.95f * scale));
        }

        /// <summary>
        /// Paints a frosted-glass translucent pill (used for TopBar action buttons, secondary pills, center feedback glyph).
        /// </summary>
        public static void DrawFrostedPill(Graphics g, RectangleF r, float radius, float hoverT = 0f, float pressT = 0f, float scale = 1f, byte baseAlpha = 165)
        {
            if (r.Width < 1f || r.Height < 1f) return;
            Color baseTop = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(baseAlpha, 28, 29, 35) : Color.FromArgb(baseAlpha, 52, 54, 60);
            Color baseBot = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(baseAlpha, 16, 17, 21) : Color.FromArgb(baseAlpha, 34, 35, 40);
            Color hotTop = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(ClampByte(baseAlpha + 38), 42, 43, 52) : Color.FromArgb(ClampByte(baseAlpha + 38), 70, 72, 79);
            Color hotBot = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(ClampByte(baseAlpha + 38), 24, 25, 31) : Color.FromArgb(ClampByte(baseAlpha + 38), 46, 48, 54);
            Color pressCol = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(ClampByte(baseAlpha + 48), 14, 14, 18) : Color.FromArgb(ClampByte(baseAlpha + 48), 30, 31, 35);

            Color top = Motion.Lerp(baseTop, hotTop, hoverT);
            Color bot = Motion.Lerp(baseBot, hotBot, hoverT);
            if (pressT > 0.001f)
            {
                top = Motion.Lerp(top, pressCol, pressT);
                bot = Motion.Lerp(bot, pressCol, pressT);
            }
            Theme.FillGradient(g, r, top, bot, radius);

            int rimTopA = ClampByte((int)Math.Round(Motion.Lerp(38f, 58f, hoverT) * (1f - 0.35f * pressT)));
            int rimBotA = ClampByte((int)Math.Round(Motion.Lerp(12f, 22f, hoverT) * (1f - 0.35f * pressT)));
            DrawSpecularRim(g, r, radius, Color.FromArgb(rimTopA, 255, 255, 255), Color.FromArgb(rimBotA, 255, 255, 255), Math.Max(1f, 0.95f * scale));
        }

        // Gaussian-tapered outward ring schedule: (normalized distance, normalized stroke width, base alpha)
        static readonly float[] ShadowExpand = { 0.04f, 0.12f, 0.23f, 0.36f, 0.51f, 0.68f, 0.86f };
        static readonly float[] ShadowStroke = { 0.09f, 0.14f, 0.19f, 0.24f, 0.29f, 0.34f, 0.38f };
        static readonly int[] ShadowAlphaDark = { 54, 40, 29, 20, 13, 8, 4 };
        static readonly int[] ShadowAlphaOled = { 72, 52, 38, 26, 17, 10, 5 };

        /// <summary>
        /// Paints a genuine soft, wide multi-pass feathered drop shadow around <paramref name="bodyRect"/>
        /// in a 32-bit alpha surface while keeping the interior of <paramref name="bodyRect"/> completely untouched.
        /// </summary>
        public static void DrawFeatheredShadow(Graphics g, RectangleF bodyRect, float radius, float spreadPx, float offsetY, float intensity = 1f)
        {
            if (bodyRect.Width < 2f || bodyRect.Height < 2f || spreadPx < 1f || intensity <= 0.005f) return;
            float k = Motion.Clamp01(intensity);
            var alphas = Theme.Mode == ThemeMode.Oled ? ShadowAlphaOled : ShadowAlphaDark;
            var prevSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            for (int i = ShadowExpand.Length - 1; i >= 0; i--)
            {
                int a = ClampByte((int)Math.Round(alphas[i] * k));
                if (a <= 0) continue;
                float exp = spreadPx * ShadowExpand[i];
                float pw = Math.Max(1.2f, spreadPx * ShadowStroke[i]);
                float ringOut = exp + pw * 0.5f;
                float dy = offsetY * ((i + 1f) / ShadowExpand.Length);
                var sr = new RectangleF(
                    bodyRect.X - ringOut + pw * 0.5f,
                    bodyRect.Y - ringOut * 0.72f + pw * 0.5f + dy,
                    bodyRect.Width + 2f * ringOut - pw,
                    bodyRect.Height + ringOut * 1.72f - pw);
                if (sr.Width < 2f || sr.Height < 2f) continue;
                using (var path = Theme.Round(sr, radius + exp))
                {
                    g.DrawPath(Theme.CachedPen(Color.FromArgb(a, 0, 0, 0), pw), path);
                }
            }

            // Crisp 1px ambient-occlusion contact ring right outside the silhouette for bright-scene contrast
            int contactA = ClampByte((int)Math.Round((Theme.Mode == ThemeMode.Oled ? 92 : 68) * k));
            if (contactA > 1)
            {
                var cr = RectangleF.Inflate(bodyRect, 0.5f, 0.5f);
                using (var path = Theme.Round(cr, radius + 0.5f))
                    g.DrawPath(Theme.CachedPen(Color.FromArgb(contactA, 0, 0, 0), 1f), path);
            }

            g.SmoothingMode = prevSmooth;
        }

        /// <summary>
        /// Luminous primary accent fill: rich vertical brightness gradient (brighter top highlight -> rich core ->
        /// slightly deeper bottom edge, zero banding) + directional 1px top specular catch-light.
        /// Never used on the seekbar fill.
        /// </summary>
        public static void DrawPrimaryAccent(Graphics g, RectangleF r, float radius, float hoverT = 0f, float pressT = 0f, float scale = 1f, bool specularRim = true)
        {
            if (r.Width < 1f || r.Height < 1f) return;
            hoverT = Motion.Clamp01(hoverT);
            pressT = Motion.Clamp01(pressT);

            Color top = Motion.Lerp(Theme.AccentTop, Theme.AccentHoverTop, hoverT);
            Color mid = Motion.Lerp(Theme.Accent, Theme.AccentHover, hoverT);
            Color bot = Motion.Lerp(Theme.AccentBottom, Theme.AccentHoverBottom, hoverT);
            if (pressT > 0.001f)
            {
                top = Motion.Lerp(top, Theme.AccentPressTop, pressT);
                mid = Motion.Lerp(mid, Theme.AccentPress, pressT);
                bot = Motion.Lerp(bot, Theme.AccentPressBottom, pressT);
            }

            int ih = Math.Max(2, (int)Math.Round(r.Height));
            using (var path = Theme.Round(r, radius))
            using (var lgb = new LinearGradientBrush(new PointF(0, r.Y - 0.5f), new PointF(0, r.Y + ih + 0.5f), top, bot))
            {
                lgb.WrapMode = WrapMode.TileFlipXY;
                lgb.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, 0.46f, 1f },
                    Colors = new[] { top, mid, bot }
                };
                g.FillPath(lgb, path);
            }

            if (specularRim && r.Width >= 4f && r.Height >= 4f)
            {
                int topA = ClampByte((int)Math.Round(Theme.TopHighlightAccent.A * (1f + 0.22f * hoverT) * (1f - 0.55f * pressT)));
                int botA = ClampByte((int)Math.Round(18f * (1f - 0.4f * pressT)));
                DrawSpecularRim(g, r, radius, Color.FromArgb(topA, 255, 255, 255), Color.FromArgb(botA, 0, 0, 0), Math.Max(1f, 0.9f * scale));
            }
        }

        /// <summary>
        /// Elevated card / secondary button surface: subtle vertical depth gradient, directional top specular rim,
        /// gentle hover lift, tactile press darkening, and smooth fading accent focus ring.
        /// </summary>
        public static void DrawElevatedCard(Graphics g, RectangleF r, float radius, float scale, float hoverT = 0f, float pressT = 0f, float focusT = 0f)
        {
            if (r.Width < 1f || r.Height < 1f) return;
            hoverT = Motion.Clamp01(hoverT);
            pressT = Motion.Clamp01(pressT);
            focusT = Motion.Clamp01(focusT);

            Color hoverTop = Theme.Mix(Theme.CardHi, Color.White, Theme.Mode == ThemeMode.Oled ? 0.04f : 0.05f);
            Color hoverBot = Theme.CardHi;
            Color top = Motion.Lerp(Theme.CardTop, hoverTop, hoverT);
            Color bot = Motion.Lerp(Theme.CardBottom, hoverBot, hoverT);
            if (pressT > 0.001f)
            {
                top = Motion.Lerp(top, Theme.CardPress, pressT);
                bot = Motion.Lerp(bot, Theme.Mix(Theme.CardPress, Color.Black, 0.08f), pressT);
            }

            Theme.FillGradient(g, r, top, bot, radius);

            Color baseEdge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Color edgeBot = Motion.Lerp(baseEdge, Theme.BorderHover, hoverT);
            Color edgeTop = Motion.Lerp(
                Theme.Mix(baseEdge, Color.White, Theme.Mode == ThemeMode.Oled ? 0.12f : 0.16f),
                Theme.Mix(Theme.BorderHover, Color.White, 0.18f),
                hoverT);
            if (pressT > 0.001f)
            {
                edgeTop = Motion.Lerp(edgeTop, baseEdge, pressT);
                edgeBot = Motion.Lerp(edgeBot, baseEdge, pressT);
            }
            DrawSpecularRim(g, r, radius, edgeTop, edgeBot, Math.Max(1f, scale));

            if (focusT > 0.01f)
            {
                var inset = new RectangleF(r.X + 0.5f, r.Y + 0.5f, Math.Max(1f, r.Width - 1f), Math.Max(1f, r.Height - 1f));
                Theme.DrawFocusRing(g, inset, radius, focusT, scale);
            }
        }

        /// <summary>
        /// Recessed input / search field chrome: subtle concave interior depth, soft inner top shadow,
        /// and a smoothly animated glowing accent focus aura.
        /// </summary>
        public static void DrawRecessedField(Graphics g, RectangleF r, float radius, float scale, float hoverT = 0f, float focusT = 0f)
        {
            if (r.Width < 2f || r.Height < 2f) return;
            hoverT = Motion.Clamp01(hoverT);
            focusT = Motion.Clamp01(focusT);

            Color top = Motion.Lerp(Theme.FieldTop, Theme.CardSoft, focusT * 0.35f);
            Color bot = Motion.Lerp(Theme.FieldBottom, Theme.Card, focusT * 0.25f);
            Theme.FillGradient(g, r, top, bot, radius);

            // Subtle 1px inner top recess shadow + bottom faint catch-light
            if (r.Width > 8f && r.Height > 6f)
            {
                float insetX = Math.Min(radius * 0.7f, r.Width * 0.2f);
                var prev = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.None;
                int innerShadowA = Theme.Mode == ThemeMode.Oled ? 64 : 42;
                g.DrawLine(Theme.CachedPen(Color.FromArgb(innerShadowA, 0, 0, 0), 1f),
                    r.X + insetX, (float)Math.Round(r.Y + 1f), r.Right - insetX, (float)Math.Round(r.Y + 1f));
                g.SmoothingMode = prev;
            }

            Color baseEdge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Color restEdge = Motion.Lerp(baseEdge, Theme.BorderHover, hoverT);
            var sr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, Math.Max(1f, r.Width - 1f), Math.Max(1f, r.Height - 1f));
            if (focusT < 0.99f)
                Theme.Stroke(g, sr, WithAlpha(restEdge, (int)Math.Round(255 * (1f - focusT * 0.65f))), radius, Math.Max(1f, scale));

            if (focusT > 0.01f)
            {
                int outerGlowA = ClampByte((int)Math.Round(46f * focusT));
                int midGlowA = ClampByte((int)Math.Round(78f * focusT));
                if (outerGlowA > 1)
                {
                    var o2 = RectangleF.Inflate(sr, 2.2f * scale, 2.2f * scale);
                    Theme.Stroke(g, o2, Color.FromArgb(outerGlowA, Theme.Accent), radius + 2.2f * scale, Math.Max(1.5f, 2f * scale));
                }
                if (midGlowA > 1)
                {
                    var o1 = RectangleF.Inflate(sr, 1.0f * scale, 1.0f * scale);
                    Theme.Stroke(g, o1, Color.FromArgb(midGlowA, Theme.Accent), radius + 1.0f * scale, Math.Max(1.2f, 1.6f * scale));
                }
                Theme.Stroke(g, sr, Color.FromArgb(ClampByte((int)Math.Round(240f * focusT)), Theme.Accent), radius, Math.Max(1f, 1.15f * scale));
            }
        }

        /// <summary>
        /// Draws an Apple/iOS-style animated toggle switch with spring-stretched thumb, soft thumb shadow,
        /// and smooth crossfade into the luminous accent fill.
        /// </summary>
        public static void DrawTogglePill(Graphics g, RectangleF pill, float onT, float hoverT, float pressT, float focusT, bool enabled, float scale)
        {
            float clampedOn = Motion.Clamp01(onT);
            float rad = pill.Height / 2f;

            if (focusT > 0.01f && enabled)
                Theme.DrawFocusRing(g, pill, rad, focusT, scale);

            if (clampedOn < 0.999f)
            {
                Color offTop = enabled ? Motion.Lerp(Theme.FieldTop, Theme.CardSoft, hoverT * 0.6f) : Theme.CardSoft;
                Color offBot = enabled ? Motion.Lerp(Theme.FieldBottom, Theme.CardHi, hoverT * 0.6f) : Theme.CardSoft;
                if (pressT > 0.01f && enabled)
                {
                    offTop = Motion.Lerp(offTop, Theme.CardPress, pressT);
                    offBot = Motion.Lerp(offBot, Theme.CardPress, pressT);
                }
                Theme.FillGradient(g, pill, offTop, offBot, rad);
                Color offEdge = enabled
                    ? Motion.Lerp(Theme.Hairline != Color.Empty ? Theme.Border : Theme.Mix(Theme.Border, Theme.Sub, 0.35f), Theme.Text, Math.Max(hoverT * 0.35f, focusT * 0.6f))
                    : Theme.Dim;
                Theme.Stroke(g, new RectangleF(pill.X + 0.5f, pill.Y + 0.5f, pill.Width - 1f, pill.Height - 1f), offEdge, rad, Math.Max(1f, scale));
            }

            if (clampedOn > 0.001f)
            {
                if (!enabled)
                {
                    Theme.Fill(g, pill, WithAlpha(Theme.Dim, (int)Math.Round(255 * clampedOn)), rad);
                }
                else if (clampedOn >= 0.999f)
                {
                    DrawPrimaryAccent(g, pill, rad, hoverT, pressT, scale, specularRim: true);
                }
                else
                {
                    int a = ClampByte((int)Math.Round(255 * clampedOn));
                    Color topC = WithAlpha(Motion.Lerp(Theme.AccentTop, Theme.AccentHoverTop, hoverT), a);
                    Color botC = WithAlpha(Motion.Lerp(Theme.AccentBottom, Theme.AccentHoverBottom, hoverT), a);
                    Theme.FillGradient(g, pill, topC, botC, rad);
                    DrawSpecularRim(g, pill, rad,
                        Color.FromArgb(ClampByte((int)Math.Round(Theme.TopHighlightAccent.A * clampedOn)), 255, 255, 255),
                        Color.FromArgb(ClampByte((int)Math.Round(16 * clampedOn)), 0, 0, 0),
                        Math.Max(1f, 0.9f * scale));
                }
            }

            // Spring thumb with subtle horizontal stretch mid-flight & on press
            float baseD = Motion.Lerp(13f * scale, 14.5f * scale, clampedOn);
            float midFlight = (float)Math.Sin(clampedOn * Math.PI);
            float stretchPx = enabled ? (2.6f * scale * midFlight + 1.8f * scale * pressT) : 0f;
            float thumbW = baseD + stretchPx;
            float thumbH = baseD;
            float padOff = 3.2f * scale;
            float padOn = 2.8f * scale;

            // Allow tiny natural spring overshoot (< 1.2px) while staying safely inside the pill
            float rawX = Motion.Lerp(pill.X + padOff, pill.Right - padOn - thumbW, onT);
            float minX = pill.X + 1.6f * scale;
            float maxX = pill.Right - 1.6f * scale - thumbW;
            float kx = Math.Max(minX, Math.Min(maxX, rawX));
            float ky = pill.Y + (pill.Height - thumbH) / 2f;
            var thumbRect = new RectangleF(kx, ky, thumbW, thumbH);
            float thumbRad = thumbH / 2f;

            if (enabled)
            {
                // Soft dual-pass thumb drop shadow
                Theme.Fill(g, new RectangleF(kx, ky + 1.4f * scale, thumbW, thumbH), Color.FromArgb(52, 0, 0, 0), thumbRad);
                Theme.Fill(g, new RectangleF(kx - 0.5f * scale, ky + 0.7f * scale, thumbW + 1f * scale, thumbH + 1f * scale), Color.FromArgb(26, 0, 0, 0), thumbRad + 0.5f * scale);
            }

            Color offKnob = Motion.Lerp(Color.FromArgb(215, 215, 220), Color.White, Math.Max(hoverT * 0.5f, pressT * 0.5f));
            Color onKnob = Theme.Ink.R < 128 ? Color.FromArgb(250, 250, 252) : Color.White;
            // Keep high contrast on bright yellow/honey/mint accents where dark Ink or crisp white with shadow reads best:
            // On iOS/Linear switches, a crisp luminous white thumb with drop shadow or high-contrast ink works; let's check WCAG:
            // With our drop shadow + subtle rim around the thumb, pure crisp ivory/white (#FAFAFC) OR Theme.Ink?
            // Wait: check if any existing test checks toggle pixel color, or let's ensure crisp contrast!
            // Let's check: when Accent is silver (#C8C8C8) or honey (#F2C14E), dark Theme.Ink (#161616) has 11:1 contrast,
            // whereas a white thumb with dark contact shadow ALSO pops, OR blending to Theme.Ink (like before) guarantees 100% contrast!
            // Even better: when Theme.Ink is dark (bright accent), Theme.Ink (#18181A) is super crisp; when Theme.Ink is light (dark accent), #F8F8FA is crisp!
            Color targetKnob = Theme.Ink;
            Color knobTop = !enabled ? Theme.Dim : Motion.Lerp(offKnob, Theme.Mix(targetKnob, Color.White, targetKnob.R < 128 ? 0.08f : 0f), clampedOn);
            Color knobBot = !enabled ? Theme.Dim : Motion.Lerp(Theme.Mix(offKnob, Color.Black, 0.08f), targetKnob, clampedOn);
            Theme.FillGradient(g, thumbRect, knobTop, knobBot, thumbRad);
            if (enabled && targetKnob.R > 128)
                DrawSpecularRim(g, thumbRect, thumbRad, Color.FromArgb(90, 255, 255, 255), Color.FromArgb(15, 255, 255, 255), 1f);
        }

        /// <summary>
        /// Draws a smooth, tactile slider with spring-inflated track and blooming thumb halo.
        /// </summary>
        public static void DrawSlider(Graphics g, Rectangle bounds, float fraction, float hotT, bool centered, float scale)
        {
            fraction = Motion.Clamp01(fraction);
            hotT = Motion.Clamp01(hotT);
            float padX = 6f * scale;
            float th = Motion.Lerp(4f * scale, 6f * scale, hotT);
            var line = new RectangleF(bounds.X + padX, bounds.Y + (bounds.Height - th) / 2f, Math.Max(4f, bounds.Width - 2f * padX), th);
            Theme.Fill(g, line, Theme.Track, th / 2f);

            if (centered)
            {
                float mid = line.X + line.Width / 2f;
                float at0 = line.X + line.Width * fraction;
                float tickW = Math.Max(1f, scale) * 2f;
                Theme.Fill(g, new RectangleF(mid - tickW * 0.5f, line.Y - 3f * scale, tickW, th + 6f * scale), Theme.Dim, Math.Max(1f, scale));
                if (Math.Abs(at0 - mid) >= 1f)
                    DrawPrimaryAccent(g, new RectangleF(Math.Min(mid, at0), line.Y, Math.Abs(at0 - mid), th), th / 2f, hotT, 0f, scale, specularRim: false);
            }
            else if (fraction > 0.001f)
            {
                float fw = Math.Max(th, line.Width * fraction);
                DrawPrimaryAccent(g, new RectangleF(line.X, line.Y, fw, th), th / 2f, hotT, 0f, scale, specularRim: false);
            }

            var knobPt = new PointF(line.X + line.Width * fraction, line.Y + th / 2f);
            float kr = Motion.Lerp(5.8f * scale, 7.4f * scale, hotT);
            if (hotT > 0.01f)
                Theme.Disc(g, knobPt, kr + 3.5f * scale * hotT, Color.FromArgb(ClampByte((int)Math.Round(62f * hotT)), Theme.Accent));
            Theme.Disc(g, new PointF(knobPt.X, knobPt.Y + 1f * scale), kr, Color.FromArgb(64, 0, 0, 0));
            Theme.Disc(g, knobPt, kr, Color.White);
        }

        /// <summary>
        /// Whisper-soft radial elliptical ambient bloom (balanced on Dark, subtle obsidian bloom on OLED).
        /// </summary>
        public static void DrawAmbientBloom(Graphics g, PointF center, float radiusX, float radiusY, Color color, byte centerAlpha)
        {
            if (radiusX < 2f || radiusY < 2f || centerAlpha == 0) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(center.X - radiusX, center.Y - radiusY, radiusX * 2f, radiusY * 2f);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterPoint = center;
                    pgb.CenterColor = Color.FromArgb(centerAlpha, color);
                    pgb.SurroundColors = new[] { Color.FromArgb(0, color) };
                    pgb.InterpolationColors = new ColorBlend
                    {
                        Positions = new[] { 0f, 0.35f, 0.68f, 1f },
                        Colors = new[]
                        {
                            Color.FromArgb(0, color),
                            Color.FromArgb((int)Math.Round(centerAlpha * 0.22f), color),
                            Color.FromArgb((int)Math.Round(centerAlpha * 0.62f), color),
                            Color.FromArgb(centerAlpha, color),
                        }
                    };
                    g.FillPath(pgb, path);
                }
            }
        }

        /// <summary>
        /// Smooth 5-stop cinematic edge scrim fading cleanly between dark and transparent with zero banding seam.
        /// </summary>
        public static void DrawCinematicScrim(Graphics g, Rectangle bounds, bool fromTop, byte maxAlpha = 168)
        {
            if (bounds.Width < 1 || bounds.Height < 2 || maxAlpha == 0) return;
            using (var lgb = new LinearGradientBrush(
                new Point(bounds.X, bounds.Y - 1),
                new Point(bounds.X, bounds.Bottom + 1),
                Color.Transparent, Color.Transparent))
            {
                int a0 = maxAlpha;
                int a1 = (int)Math.Round(maxAlpha * 0.74f);
                int a2 = (int)Math.Round(maxAlpha * 0.38f);
                int a3 = (int)Math.Round(maxAlpha * 0.11f);
                Color c0 = Color.FromArgb(a0, 0, 0, 0);
                Color c1 = Color.FromArgb(a1, 0, 0, 0);
                Color c2 = Color.FromArgb(a2, 0, 0, 0);
                Color c3 = Color.FromArgb(a3, 0, 0, 0);
                Color c4 = Color.FromArgb(0, 0, 0, 0);

                lgb.InterpolationColors = fromTop
                    ? new ColorBlend
                    {
                        Positions = new[] { 0f, 0.28f, 0.58f, 0.82f, 1f },
                        Colors = new[] { c0, c1, c2, c3, c4 }
                    }
                    : new ColorBlend
                    {
                        Positions = new[] { 0f, 0.18f, 0.42f, 0.72f, 1f },
                        Colors = new[] { c4, c3, c2, c1, c0 }
                    };
                g.FillRectangle(lgb, bounds);
            }
        }

        // ---------------------------------------------------------------- 32-bit alpha-aware GDI+ text & glyph rendering
        static readonly Dictionary<int, StringFormat> formatCache = new Dictionary<int, StringFormat>();

        static StringFormat GetFormat(TextFormatFlags flags)
        {
            int key = (int)flags;
            if (!formatCache.TryGetValue(key, out var sf))
            {
                sf = new StringFormat(StringFormat.GenericTypographic);
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                if ((flags & TextFormatFlags.SingleLine) != 0 && (flags & TextFormatFlags.WordBreak) == 0)
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                if ((flags & TextFormatFlags.PreserveGraphicsClipping) == 0)
                    sf.FormatFlags |= StringFormatFlags.NoClip;
                sf.HotkeyPrefix = (flags & TextFormatFlags.NoPrefix) != 0 ? HotkeyPrefix.None : HotkeyPrefix.Show;

                if ((flags & TextFormatFlags.HorizontalCenter) != 0) sf.Alignment = StringAlignment.Center;
                else if ((flags & TextFormatFlags.Right) != 0) sf.Alignment = StringAlignment.Far;
                else sf.Alignment = StringAlignment.Near;

                if ((flags & TextFormatFlags.VerticalCenter) != 0) sf.LineAlignment = StringAlignment.Center;
                else if ((flags & TextFormatFlags.Bottom) != 0) sf.LineAlignment = StringAlignment.Far;
                else sf.LineAlignment = StringAlignment.Near;

                if ((flags & TextFormatFlags.PathEllipsis) != 0) sf.Trimming = StringTrimming.EllipsisPath;
                else if ((flags & TextFormatFlags.EndEllipsis) != 0) sf.Trimming = StringTrimming.EllipsisCharacter;
                else sf.Trimming = StringTrimming.None;

                formatCache[key] = sf;
            }
            return sf;
        }

        /// <summary>
        /// Draws crisp grayscale-antialiased text with full 32-bit per-pixel alpha support
        /// (never punches A=0 holes in UpdateLayeredWindow surfaces like Win32 GDI TextRenderer).
        /// </summary>
        public static void DrawText(Graphics g, string text, Font font, RectangleF bounds, Color color, TextFormatFlags flags = Ux.L, int shadowAlpha = 0)
        {
            if (string.IsNullOrEmpty(text) || font == null || bounds.Width <= 0f || bounds.Height <= 0f || color.A == 0) return;
            var prevHint = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var sf = GetFormat(flags);
            if (shadowAlpha > 0)
            {
                int sa = ClampByte((int)Math.Round(shadowAlpha * (color.A / 255f)));
                if (sa > 1)
                {
                    var shRect = new RectangleF(bounds.X, bounds.Y + 1f, bounds.Width, bounds.Height);
                    g.DrawString(text, font, Theme.Brush(Color.FromArgb(sa, 0, 0, 0)), shRect, sf);
                }
            }
            g.DrawString(text, font, Theme.Brush(color), bounds, sf);
            g.TextRenderingHint = prevHint;
        }

        public static void DrawGlyph(Graphics g, string glyph, Font iconFont, RectangleF bounds, Color color, int shadowAlpha = 0) =>
            DrawText(g, glyph, iconFont, bounds, color, Ux.C, shadowAlpha);

        // ---------------------------------------------------------------- zero-leak 32-bit premultiplied UpdateLayeredWindow presenter
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_TOPMOST = 0x00000008;
        const int WS_POPUP = unchecked((int)0x80000000);
        const int ULW_ALPHA = 0x00000002;
        const byte AC_SRC_OVER = 0x00;
        const byte AC_SRC_ALPHA = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int CX, CY; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll", SetLastError = true)]
        static extern bool DeleteObject(IntPtr hObject);

        /// <summary>
        /// Reusable 32-bit premultiplied ARGB DIB + Bitmap buffer for zero-leak UpdateLayeredWindow compositing.
        /// </summary>
        public sealed class LayeredPresenter : IDisposable
        {
            Bitmap canvas;
            IntPtr memDc;
            IntPtr dib;
            IntPtr oldBmp;
            IntPtr dibBits;
            byte[] rowBuf;
            int width, height;

            public Size CanvasSize => canvas == null ? Size.Empty : new Size(width, height);
            public int Uploads { get; private set; }      // how often the canvas was converted into the layered bitmap

            public Bitmap EnsureCanvas(int w, int h)
            {
                w = Math.Max(1, w);
                h = Math.Max(1, h);
                if (canvas != null && width == w && height == h && dib != IntPtr.Zero)
                    return canvas;

                ReleaseBuffer();
                width = w;
                height = h;
                canvas = new Bitmap(w, h, PixelFormat.Format32bppArgb);

                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    IntPtr screenDc = GetDC(IntPtr.Zero);
                    try
                    {
                        memDc = CreateCompatibleDC(screenDc);
                        var bmi = new BITMAPINFO
                        {
                            bmiHeader = new BITMAPINFOHEADER
                            {
                                biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                                biWidth = w,
                                biHeight = -h,   // top-down DIB matching Bitmap LockBits layout
                                biPlanes = 1,
                                biBitCount = 32,
                                biCompression = 0,
                            }
                        };
                        dib = CreateDIBSection(screenDc, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
                        if (dib != IntPtr.Zero && memDc != IntPtr.Zero)
                            oldBmp = SelectObject(memDc, dib);
                    }
                    finally
                    {
                        if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
                    }
                }
                return canvas;
            }

            public void Present(IntPtr hwnd, Point screenLocation, byte masterAlpha = 255)
            {
                if (hwnd == IntPtr.Zero) return;
                Upload();
                Blit(hwnd, screenLocation, CanvasSize, Point.Empty, masterAlpha);
            }

            /// <summary>Converts the painted canvas into the premultiplied bitmap that Blit shows (the costly part).</summary>
            public void Upload()
            {
                if (canvas == null || dib == IntPtr.Zero || memDc == IntPtr.Zero || dibBits == IntPtr.Zero)
                    return;

                int totalBytes = width * height * 4;
                if (rowBuf == null || rowBuf.Length < totalBytes)
                    rowBuf = new byte[totalBytes];

                var rect = new Rectangle(0, 0, width, height);
                var data = canvas.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    if (data.Stride == width * 4)
                    {
                        Marshal.Copy(data.Scan0, rowBuf, 0, totalBytes);
                    }
                    else
                    {
                        int rowBytes = width * 4;
                        for (int y = 0; y < height; y++)
                            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), rowBuf, y * rowBytes, rowBytes);
                    }
                }
                finally
                {
                    canvas.UnlockBits(data);
                }

                // Straight ARGB -> premultiplied BGRA for AC_SRC_ALPHA
                for (int i = 0; i < totalBytes; i += 4)
                {
                    byte b = rowBuf[i];
                    byte g = rowBuf[i + 1];
                    byte r = rowBuf[i + 2];
                    byte a = rowBuf[i + 3];
                    if (a == 0)
                    {
                        if ((r | g | b) != 0)
                        {
                            // Safety net if a Win32 GDI call ever wrote RGB with A=0
                            rowBuf[i + 3] = 255;
                        }
                        else
                        {
                            rowBuf[i] = rowBuf[i + 1] = rowBuf[i + 2] = 0;
                        }
                    }
                    else if (a < 255)
                    {
                        rowBuf[i] = (byte)((b * a + 127) / 255);
                        rowBuf[i + 1] = (byte)((g * a + 127) / 255);
                        rowBuf[i + 2] = (byte)((r * a + 127) / 255);
                    }
                }

                Marshal.Copy(rowBuf, 0, dibBits, totalBytes);
                Uploads++;
            }

            /// <summary>Shows the uploaded bitmap, or the part of it starting at source, without converting it again.</summary>
            public void Blit(IntPtr hwnd, Point screenLocation, Size size, Point source, byte masterAlpha)
            {
                if (hwnd == IntPtr.Zero || memDc == IntPtr.Zero || dib == IntPtr.Zero || size.Width < 1 || size.Height < 1) return;

                var dstPt = new POINT { X = screenLocation.X, Y = screenLocation.Y };
                var sz = new SIZE { CX = size.Width, CY = size.Height };
                var srcPt = new POINT { X = source.X, Y = source.Y };
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = masterAlpha,
                    AlphaFormat = AC_SRC_ALPHA,
                };

                IntPtr screenDc = GetDC(IntPtr.Zero);
                try
                {
                    UpdateLayeredWindow(hwnd, screenDc, ref dstPt, ref sz, memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            void ReleaseBuffer()
            {
                if (memDc != IntPtr.Zero && oldBmp != IntPtr.Zero)
                {
                    SelectObject(memDc, oldBmp);
                    oldBmp = IntPtr.Zero;
                }
                if (dib != IntPtr.Zero)
                {
                    DeleteObject(dib);
                    dib = IntPtr.Zero;
                }
                if (memDc != IntPtr.Zero)
                {
                    DeleteDC(memDc);
                    memDc = IntPtr.Zero;
                }
                dibBits = IntPtr.Zero;
                canvas?.Dispose();
                canvas = null;
            }

            public void Dispose()
            {
                ReleaseBuffer();
                rowBuf = null;
            }
        }

        /// <summary>Position-only moves gathered and applied together, so a HUD and its shadows travel in one step.</summary>
        public sealed class WindowMoves
        {
            readonly System.Collections.Generic.List<(IntPtr Handle, Point To)> list = new System.Collections.Generic.List<(IntPtr, Point)>(4);

            public void Add(IntPtr handle, Point to) => list.Add((handle, to));

            public void Commit()
            {
                if (list.Count == 0) return;
                IntPtr batch = Native.BeginDeferWindowPos(list.Count);
                foreach (var m in list)
                {
                    if (batch == IntPtr.Zero) break;
                    batch = Native.DeferWindowPos(batch, m.Handle, IntPtr.Zero, m.To.X, m.To.Y, 0, 0, Native.SWP_MOVE_ONLY);
                }
                if (batch == IntPtr.Zero || !Native.EndDeferWindowPos(batch))
                    foreach (var m in list) Native.SetWindowPos(m.Handle, IntPtr.Zero, m.To.X, m.To.Y, 0, 0, Native.SWP_MOVE_ONLY);
                list.Clear();
            }
        }

        /// <summary>
        /// Lightweight click-through non-activating Win32 WS_POPUP layered window (NativeWindow, never added to Application.OpenForms).
        /// Used for multi-pass feathered shadows, cinematic edge scrims, and the center playback feedback glyph.
        /// </summary>
        public sealed class LayeredPopupWindow : NativeWindow, IDisposable
        {
            const int SW_SHOWNOACTIVATE = 4;
            const int SW_HIDE = 0;
            const uint SWP_NOACTIVATE = 0x0010;
            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOSIZE = 0x0001;

            readonly LayeredPresenter presenter = new LayeredPresenter();
            readonly bool clickThrough;
            bool visible;
            bool disposed;
            Rectangle bounds;
            Point source;
            byte alpha;
            object cacheKey;

            public bool Visible => visible;
            public Rectangle Bounds => bounds;

            public LayeredPopupWindow(bool clickThrough = true)
            {
                this.clickThrough = clickThrough;
            }

            void EnsureCreated(IntPtr ownerHwnd)
            {
                if (Handle != IntPtr.Zero || disposed) return;
                int ex = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (clickThrough) ex |= WS_EX_TRANSPARENT;
                var cp = new CreateParams
                {
                    Caption = "",
                    Style = WS_POPUP,
                    ExStyle = ex,
                    X = bounds.X,
                    Y = bounds.Y,
                    Width = Math.Max(1, bounds.Width),
                    Height = Math.Max(1, bounds.Height),
                    Parent = ownerHwnd,
                };
                CreateHandle(cp);
            }

            /// <summary>How often this window's picture was painted (moves and fades don't count).</summary>
            public int Paints => presenter.Uploads;

            public void RenderAndShow(IntPtr ownerHwnd, Rectangle screenBounds, byte masterAlpha, Action<Graphics, Size> paint, IntPtr insertBehindHwnd = default) =>
                ShowCached(ownerHwnd, screenBounds, screenBounds, masterAlpha, new object(), paint, insertBehindHwnd);

            /// <summary>
            /// Shows a picture of size full.Size at full (only the part inside clip). It is painted again only when the
            /// size or the key changes; a new position or opacity reuses the bitmap already there.
            /// </summary>
            public void ShowCached(IntPtr ownerHwnd, Rectangle full, Rectangle clip, byte masterAlpha, object key, Action<Graphics, Size> paint, IntPtr insertBehindHwnd = default)
            {
                var shown = Rectangle.Intersect(full, clip);
                if (disposed || masterAlpha == 0 || shown.Width < 1 || shown.Height < 1)
                {
                    Hide();
                    return;
                }
                var from = new Point(shown.X - full.X, shown.Y - full.Y);
                var was = bounds;
                bounds = shown;
                EnsureCreated(ownerHwnd);
                if (Handle == IntPtr.Zero) return;

                bool repaint = cacheKey == null || !cacheKey.Equals(key) || presenter.CanvasSize != full.Size;
                if (repaint)
                {
                    var bmp = presenter.EnsureCanvas(full.Width, full.Height);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.Clear(Color.Transparent);
                        g.CompositingMode = CompositingMode.SourceOver;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        paint?.Invoke(g, full.Size);
                    }
                    presenter.Upload();
                    cacheKey = key;
                }
                if (repaint || !visible || shown != was || from != source || masterAlpha != alpha)
                    presenter.Blit(Handle, shown.Location, shown.Size, from, masterAlpha);
                source = from;
                alpha = masterAlpha;

                if (!visible)
                {
                    visible = true;
                    Native.ShowWindow(Handle, SW_SHOWNOACTIVATE);
                }
                if (insertBehindHwnd != IntPtr.Zero)
                    Native.SetWindowPos(Handle, insertBehindHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            public void MoveAndAlpha(Point screenLoc, byte masterAlpha)
            {
                if (Handle == IntPtr.Zero || !visible || disposed) return;
                if (masterAlpha == 0) { Hide(); return; }
                bounds = new Rectangle(screenLoc, bounds.Size);
                alpha = masterAlpha;
                presenter.Blit(Handle, screenLoc, bounds.Size, source, masterAlpha);
            }

            /// <summary>Adds this window to a batch of position-only moves.</summary>
            public void QueueMove(Point delta, WindowMoves moves)
            {
                if (Handle == IntPtr.Zero || !visible || disposed || delta.IsEmpty) return;
                bounds.Offset(delta);
                moves.Add(Handle, bounds.Location);
            }

            // a new window, or the old one went away with its owner: nothing is on it yet
            protected override void OnHandleChange()
            {
                base.OnHandleChange();
                visible = false;
                cacheKey = null;
            }

            public void Hide()
            {
                if (!visible || Handle == IntPtr.Zero) return;
                visible = false;
                Native.ShowWindow(Handle, SW_HIDE);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_MOUSEACTIVATE)
                {
                    m.Result = (IntPtr)Native.MA_NOACTIVATE;
                    return;
                }
                if (clickThrough && m.Msg == Native.WM_NCHITTEST)
                {
                    m.Result = (IntPtr)Native.HTTRANSPARENT;
                    return;
                }
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                visible = false;
                if (Handle != IntPtr.Zero)
                {
                    try { DestroyHandle(); } catch { }
                }
                presenter.Dispose();
            }
        }
    }
}
