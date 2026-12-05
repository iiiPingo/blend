using System;
using System.Drawing;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        static void BlendPolish_()
        {
            // ---- Motion easing and lerp
            Ok(Math.Abs(Motion.EaseOut(0f)) < 1e-6f, "EaseOut(0) == 0");
            Ok(Math.Abs(Motion.EaseOut(1f) - 1f) < 1e-6f, "EaseOut(1) == 1");
            Ok(Motion.EaseOut(0.5f) > 0.5f, "EaseOut(0.5) > 0.5 (cubic ease-out)");
            Ok(Math.Abs(Motion.EaseInOut(0f)) < 1e-6f, "EaseInOut(0) == 0");
            Ok(Math.Abs(Motion.EaseInOut(0.5f) - 0.5f) < 1e-6f, "EaseInOut(0.5) == 0.5");
            Ok(Math.Abs(Motion.EaseInOut(1f) - 1f) < 1e-6f, "EaseInOut(1) == 1");
            Ok(Motion.EaseInOut(0.25f) < 0.25f && Motion.EaseInOut(0.75f) > 0.75f, "EaseInOut S-curve");

            Ok(Math.Abs(Motion.Lerp(10f, 20f, 0.25f) - 12.5f) < 1e-5f, "Lerp float");
            var lc = Motion.Lerp(Color.FromArgb(0, 100, 50, 0), Color.FromArgb(200, 200, 150, 100), 0.5f);
            Ok(lc.A == 100 && lc.R == 150 && lc.G == 100 && lc.B == 50, "Lerp Color RGBA");

            // ---- Reduced motion (SPI_GETCLIENTAREAANIMATION = false) snaps instantly with zero timer
            var prevOverride = Motion.AnimationsEnabledOverride;
            try
            {
                Motion.AnimationsEnabledOverride = false;
                var owner = new object();
                float val = 0f;
                bool done = false;
                Motion.To(owner, "x", 0f, 1f, Motion.HoverMs, v => val = v, Motion.EaseOut, () => done = true);
                Ok(Math.Abs(val - 1f) < 1e-5f, "reduced motion snaps value immediately");
                Ok(done, "reduced motion invokes done immediately");
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning, "reduced motion never starts timer");

                // ---- Active animation runs timer and stops cleanly when finished (0% CPU at rest)
                Motion.AnimationsEnabledOverride = true;
                val = 0f;
                done = false;
                Motion.To(owner, "hover", 0f, 1f, 60, v => val = v, Motion.EaseOut, () => done = true);
                Ok(Motion.ActiveCount == 1 && Motion.TimerRunning, "animation starts shared timer");
                Pump(35);
                float mid = val;
                Ok(mid > 0f && mid <= 1f, "animation progresses smoothly (" + mid.ToString("F2") + ")");

                // ---- Mid-way retargeting continues from current value (no jump back to 0 or 1)
                float firstAfterReverse = -1f;
                Motion.To(owner, "hover", 1f, 0f, 60, v => { if (firstAfterReverse < 0f) firstAfterReverse = v; val = v; }, Motion.EaseOut);
                Pump(25);
                Ok(firstAfterReverse <= mid + 0.05f, "mid-way reverse continues from current value without jumping back");
                Pump(120);
                Ok(Math.Abs(val) < 1e-4f, "reversed animation finishes at target 0");
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning, "shared timer stops itself when all animations finish");

                // ---- Repeated Motion.To calls with the same target (e.g. from OnPaint) must NOT reset duration
                float slide = 0f;
                for (int step = 0; step < 6; step++)
                {
                    Motion.To(owner, "slide", slide, 100f, 80, v => slide = v, Motion.EaseInOut);
                    Pump(20);
                }
                Ok(Math.Abs(slide - 100f) < 0.01f && Motion.ActiveCount == 0, "repeated Motion.To with same target finishes on time");
            }
            finally
            {
                Motion.AnimationsEnabledOverride = prevOverride;
            }

            // ---- Theme depth tokens derived from accent & background
            var prevMode = Theme.Mode;
            var prevAccent = Theme.Accent;
            try
            {
                foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
                {
                    Theme.SetMode(mode);
                    Ok(Theme.TopHighlight.A >= 12 && Theme.TopHighlight.A <= 26, mode + " TopHighlight subtle 6-8% white");
                    Ok(Theme.Shadow.A >= 100 && Theme.ShadowSoft.A > 0 && Theme.ShadowSoft.A < Theme.Shadow.A, mode + " Shadow tokens valid");
                    Ok(Theme.CardPress.R < Theme.Card.R || Theme.Card.R == 0, mode + " CardPress slightly darker than Card");
                }
                foreach (var accent in new[] { Theme.DefaultAccent, Color.FromArgb(76, 168, 255), Color.FromArgb(242, 193, 78), Color.FromArgb(120, 40, 180) })
                {
                    Theme.SetAccent(accent);
                    Ok(Theme.AccentTop.R >= Theme.Accent.R && Theme.AccentTop.G >= Theme.Accent.G && Theme.AccentTop.B >= Theme.Accent.B, "AccentTop brighter than Accent");
                    Ok(Theme.AccentBottom.R <= Theme.Accent.R && Theme.AccentBottom.G <= Theme.Accent.G && Theme.AccentBottom.B <= Theme.Accent.B, "AccentBottom deeper than Accent");
                    Ok(Theme.FocusGlow.A > 0 && Theme.FocusGlow.R == accent.R && Theme.FocusGlow.G == accent.G && Theme.FocusGlow.B == accent.B, "FocusGlow derives from Accent");
                    Ok(Theme.KnobGlow.A > 0 && Theme.KnobGlow.R == accent.R && Theme.KnobGlow.G == accent.G && Theme.KnobGlow.B == accent.B, "KnobGlow derives from Accent");
                    // Brush & Pen cache reuse
                    Ok(ReferenceEquals(Theme.Brush(accent), Theme.Brush(accent)), "Theme.Brush caches SolidBrush");
                    Ok(ReferenceEquals(Theme.CachedPen(accent, 1.5f), Theme.CachedPen(accent, 1.5f)), "Theme.CachedPen caches Pen");
                }
            }
            finally
            {
                Theme.SetMode(prevMode);
                Theme.SetAccent(prevAccent);
            }
        }
    }
}
