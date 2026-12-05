using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Blend
{
    // Small custom-drawn dark/OLED colour picker: 2D saturation/value square, hue slider, hex input box, and preview.
    // Zero native white dialogs or controls.
    sealed class ColorPickerForm : Form
    {
        public const int FormWidth = 284, FormHeight = 316;

        float s;
        readonly Color original;
        readonly PickerSurface surface;
        readonly TextBox hexBox;
        readonly Panel hexWrap;
        readonly FlatBtn btnCancel, btnApply;
        Font fHex;
        bool syncHex;

        double hue, sat, val;
        public Color SelectedColor => HsvToRgb(hue, sat, val);

        public ColorPickerForm(float scale, Color initial)
        {
            s = scale;
            original = Color.FromArgb(255, initial.R, initial.G, initial.B);
            RgbToHsv(original, out hue, out sat, out val);

            Text = "Custom accent colour";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(284), S(316));
            KeyPreview = true;

            surface = new PickerSurface(this, s) { Location = Point.Empty, Size = new Size(S(284), S(218)) };
            Controls.Add(surface);

            fHex = Theme.UiSemi(9.75f, s);
            hexWrap = new Panel
            {
                Location = new Point(S(16), S(222)),
                Size = new Size(S(120), S(32)),
                BackColor = Theme.CardSoft,
                Padding = new Padding(S(10), S(7), S(8), S(5)),
            };
            hexWrap.Paint += (o, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var sr = new RectangleF(0.5f, 0.5f, hexWrap.Width - 1, hexWrap.Height - 1);
                Theme.Stroke(e.Graphics, sr, Theme.Border, S(6), Math.Max(1, s));
                float ft = TextInputs.FocusAmount(hexBox);
                if (ft > 0.01f) Theme.DrawFocusRing(e.Graphics, sr, S(6), ft, s);
            };
            hexBox = TextInputs.Enhance(new TextBox
            {
                BorderStyle = BorderStyle.None,
                Dock = DockStyle.Fill,
                BackColor = Theme.CardSoft,
                ForeColor = Theme.Text,
                Font = fHex,
                MaxLength = 7,
                Text = Theme.Hex(original),
            });
            hexBox.GotFocus += (o, e) => hexWrap.Invalidate();
            hexBox.LostFocus += (o, e) => { hexWrap.Invalidate(); UpdateHexText(); };
            hexBox.TextChanged += (o, e) =>
            {
                if (syncHex) return;
                if (Theme.TryHex(hexBox.Text, out var c))
                {
                    RgbToHsv(c, out hue, out sat, out val);
                    surface.InvalidateSv();
                    surface.Invalidate();
                }
            };
            hexWrap.Controls.Add(hexBox);
            Controls.Add(hexWrap);

            btnCancel = new FlatBtn("Cancel", s, false)
            {
                Location = new Point(S(16), S(268)),
                Size = new Size(S(120), S(32)),
            };
            btnCancel.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnCancel);

            btnApply = new FlatBtn("Apply", s, true)
            {
                Location = new Point(S(148), S(268)),
                Size = new Size(S(120), S(32)),
            };
            btnApply.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(btnApply);
        }

        int S(float v) => (int)Math.Round(v * s);
        public float ScaleForTest => s;

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            var oldHex = fHex;
            fHex = Theme.UiSemi(9.75f, s);
            hexBox.Font = fHex;
            oldHex?.Dispose();
            surface.SetScale(s);
            btnCancel.SetScale(s);
            btnApply.SetScale(s);
            LayoutChildren();
            ClientSize = new Size(S(FormWidth), S(FormHeight));
            Invalidate(true);
        }

        void LayoutChildren()
        {
            surface.Bounds = new Rectangle(0, 0, S(FormWidth), S(218));
            hexWrap.Bounds = new Rectangle(S(16), S(222), S(120), S(32));
            hexWrap.Padding = new Padding(S(10), S(7), S(8), S(5));
            btnCancel.Bounds = new Rectangle(S(16), S(268), S(120), S(32));
            btnApply.Bounds = new Rectangle(S(148), S(268), S(120), S(32));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Owner != null) SetScale(Dpi.ForWindow(Handle));
            Theme.ApplyTitleBar(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                SetScale(newScale);
                var target = SizeFromClientSize(new Size(S(FormWidth), S(FormHeight)));
                SetBounds(suggested.X, suggested.Y, target.Width, target.Height);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            if (keyData == Keys.Enter) { DialogResult = DialogResult.OK; Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void UpdateHexText()
        {
            syncHex = true;
            try { hexBox.Text = Theme.Hex(SelectedColor); }
            finally { syncHex = false; }
        }

        // Pure HSV <-> RGB conversions (tested)
        public static Color HsvToRgb(double h, double s, double v)
        {
            h = ((h % 360.0) + 360.0) % 360.0;
            s = Math.Max(0, Math.Min(1, s));
            v = Math.Max(0, Math.Min(1, v));
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(255,
                (int)Math.Round((r + m) * 255),
                (int)Math.Round((g + m) * 255),
                (int)Math.Round((b + m) * 255));
        }

        public static void RgbToHsv(Color col, out double h, out double s, out double v)
        {
            double r = col.R / 255.0, g = col.G / 255.0, b = col.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            v = max;
            s = max <= 1e-9 ? 0 : d / max;
            if (d <= 1e-9) h = 0;
            else if (max == r) h = 60.0 * (((g - b) / d) % 6);
            else if (max == g) h = 60.0 * ((b - r) / d + 2);
            else h = 60.0 * ((r - g) / d + 4);
            if (h < 0) h += 360.0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fHex?.Dispose(); }
            base.Dispose(disposing);
        }

        sealed class PickerSurface : Control
        {
            readonly ColorPickerForm f;
            float s;
            Font fSample;
            Bitmap svBmp, hueBmp;
            double svHue = -1;
            int dragMode; // 0=none, 1=sv, 2=hue

            public PickerSurface(ColorPickerForm form, float scale)
            {
                f = form;
                s = scale;
                fSample = Theme.UiSemi(9.5f, s);
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Bg;
            }

            public void SetScale(float newScale)
            {
                if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
                s = newScale;
                var old = fSample;
                fSample = Theme.UiSemi(9.5f, s);
                old?.Dispose();
                svBmp?.Dispose(); svBmp = null; svHue = -1;
                hueBmp?.Dispose(); hueBmp = null;
                Invalidate();
            }

            int S(float v) => (int)Math.Round(v * s);
            Rectangle SvRect => new Rectangle(S(16), S(16), S(214), S(168));
            Rectangle HueRect => new Rectangle(S(242), S(16), S(26), S(168));
            Rectangle PreviewRect => new Rectangle(S(148), S(196), S(120), S(20));

            public void InvalidateSv() { svHue = -1; }

            void EnsureBitmaps()
            {
                var sr = SvRect;
                if (svBmp == null || svBmp.Width != sr.Width || svBmp.Height != sr.Height || Math.Abs(svHue - f.hue) > 0.2)
                {
                    svBmp?.Dispose();
                    svBmp = new Bitmap(Math.Max(1, sr.Width), Math.Max(1, sr.Height), PixelFormat.Format32bppArgb);
                    svHue = f.hue;
                    for (int y = 0; y < svBmp.Height; y++)
                    {
                        double v = 1.0 - y / (double)Math.Max(1, svBmp.Height - 1);
                        for (int x = 0; x < svBmp.Width; x++)
                        {
                            double sat = x / (double)Math.Max(1, svBmp.Width - 1);
                            svBmp.SetPixel(x, y, HsvToRgb(f.hue, sat, v));
                        }
                    }
                }
                var hr = HueRect;
                if (hueBmp == null || hueBmp.Width != hr.Width || hueBmp.Height != hr.Height)
                {
                    hueBmp?.Dispose();
                    hueBmp = new Bitmap(Math.Max(1, hr.Width), Math.Max(1, hr.Height), PixelFormat.Format32bppArgb);
                    for (int y = 0; y < hueBmp.Height; y++)
                    {
                        double h = 360.0 * y / Math.Max(1, hueBmp.Height - 1);
                        Color c = HsvToRgb(h, 1, 1);
                        for (int x = 0; x < hueBmp.Width; x++) hueBmp.SetPixel(x, y, c);
                    }
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                EnsureBitmaps();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);

                var sr = SvRect;
                using (var clip = Theme.Round(sr, S(6)))
                {
                    var prev = g.Clip;
                    g.SetClip(clip);
                    g.DrawImageUnscaled(svBmp, sr.Location);
                    g.Clip = prev;
                }
                Theme.Stroke(g, sr, Theme.Border, S(6), Math.Max(1, s));

                // SV reticle
                float rx = sr.X + (float)(f.sat * sr.Width);
                float ry = sr.Y + (float)((1.0 - f.val) * sr.Height);
                using (var pOuter = new Pen(Color.Black, Math.Max(2f, 2f * s)))
                using (var pInner = new Pen(Color.White, Math.Max(1.5f, 1.5f * s)))
                {
                    float rad = S(6);
                    g.DrawEllipse(pOuter, rx - rad, ry - rad, rad * 2, rad * 2);
                    g.DrawEllipse(pInner, rx - rad + 1, ry - rad + 1, rad * 2 - 2, rad * 2 - 2);
                }

                // Hue bar
                var hr = HueRect;
                using (var clip = Theme.Round(hr, S(6)))
                {
                    var prev = g.Clip;
                    g.SetClip(clip);
                    g.DrawImageUnscaled(hueBmp, hr.Location);
                    g.Clip = prev;
                }
                Theme.Stroke(g, hr, Theme.Border, S(6), Math.Max(1, s));

                float hy = hr.Y + (float)(f.hue / 360.0 * hr.Height);
                var thumb = new RectangleF(hr.X - S(2), hy - S(3), hr.Width + S(4), S(6));
                Theme.Fill(g, thumb, Color.White, S(3));
                Theme.Stroke(g, thumb, Color.Black, S(3), 1f);

                // Preview strip: old (left) + new (right) with sample "Aa" in ContrastInk
                var pr = PreviewRect;
                var picked = f.SelectedColor;
                int half = pr.Width / 3;
                var oldR = new Rectangle(pr.X, pr.Y, half, pr.Height);
                var newR = new Rectangle(pr.X + half + S(4), pr.Y, pr.Width - half - S(4), pr.Height);
                Theme.Fill(g, oldR, f.original, S(5));
                Theme.Fill(g, newR, picked, S(5));
                TextRenderer.DrawText(g, "Aa", fSample, newR, Theme.ContrastInk(picked), Ux.C);
            }

            void ApplyPoint(Point p)
            {
                if (dragMode == 1)
                {
                    var sr = SvRect;
                    f.sat = Math.Max(0, Math.Min(1, (p.X - sr.X) / (double)Math.Max(1, sr.Width)));
                    f.val = 1.0 - Math.Max(0, Math.Min(1, (p.Y - sr.Y) / (double)Math.Max(1, sr.Height)));
                    f.UpdateHexText();
                    Invalidate();
                }
                else if (dragMode == 2)
                {
                    var hr = HueRect;
                    f.hue = Math.Max(0, Math.Min(359.99, 360.0 * (p.Y - hr.Y) / Math.Max(1, hr.Height)));
                    InvalidateSv();
                    f.UpdateHexText();
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                if (SvRect.Contains(e.Location)) { dragMode = 1; Capture = true; ApplyPoint(e.Location); }
                else if (HueRect.Contains(e.Location)) { dragMode = 2; Capture = true; ApplyPoint(e.Location); }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (dragMode != 0) { ApplyPoint(e.Location); return; }
                Cursor = SvRect.Contains(e.Location) || HueRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (dragMode != 0) { dragMode = 0; Capture = false; }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { svBmp?.Dispose(); hueBmp?.Dispose(); fSample?.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }
}
