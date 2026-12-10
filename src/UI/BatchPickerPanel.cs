using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // The season-pack episode picker that slides over the stream window: "< Back", quick-select pills, one ticked row
    // per episode, and Play selected / Stream & download / Download folder along the bottom.
    sealed class BatchPickerPanel : Control
    {
        float s;
        Font fHeading, fTitle, fBold, fSmall, fArabic;
        readonly SmoothScroller sc;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>(StringComparer.Ordinal);
        List<BatchEpisode> episodes = new List<BatchEpisode>();
        Rectangle listArea;
        string title = "", message = "Reading the file list...";
        int fromEpisode;
        int anchor = -1;
        int hoverRow = -1;
        string hoverKey, pressedKey;
        float slideT = 1f;

        public event Action BackRequested;
        // how, and the row that was clicked (null from the bottom buttons)
        public event Action<DownloadMode, BatchEpisode> Chosen;

        public IReadOnlyList<BatchEpisode> Episodes => episodes;
        public IReadOnlyDictionary<string, Rectangle> HitsForTest { get { DoLayout(); return hits; } }
        public void ClickForTest(string key, bool shift = false) => Activate(key, shift);

        public BatchPickerPanel(float scale)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            s = scale;
            BuildFonts();
            sc = new SmoothScroller(this, () => ContentHeight - listArea.Height)
            {
                S = v => S(v),
                TopInset = () => listArea.Y,
                BottomInset = () => Height - listArea.Bottom,
            };
        }

        int S(float v) => (int)Math.Round(v * s);
        int RowH => S(46);
        int RowStep => RowH + S(5);
        int ContentHeight => episodes.Count * RowStep;

        void BuildFonts()
        {
            var o0 = fHeading; var o1 = fTitle; var o2 = fBold; var o3 = fSmall; var o4 = fArabic;
            fHeading = Theme.UiSemi(12f, s);
            fTitle = Theme.UiSemi(9.75f, s);
            fBold = Theme.UiSemi(9.25f, s);
            fSmall = Theme.Ui(8.5f, s);
            fArabic = Theme.UiSemiArabic(9.75f, s);
            o0?.Dispose(); o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose();
        }

        public void SetScale(float newScale)
        {
            s = newScale;
            BuildFonts();
            DoLayout();
            sc.Fit();
            Invalidate();
        }

        public void ShowLoading(string name)
        {
            title = name ?? "";
            message = "Reading the file list...";
            episodes = new List<BatchEpisode>();
            Invalidate();
        }

        public void ShowMessage(string text)
        {
            message = text;
            episodes = new List<BatchEpisode>();
            Invalidate();
        }

        // nextEpisode > 0: opened from My List, so "From Ep XX" is offered
        public void ShowEpisodes(string name, List<BatchEpisode> list, int nextEpisode)
        {
            title = name ?? "";
            episodes = list ?? new List<BatchEpisode>();
            message = episodes.Count == 0 ? "No video files in this torrent" : null;
            fromEpisode = nextEpisode > 0 && episodes.Any(e => e.Episode >= nextEpisode) ? nextEpisode : 0;
            anchor = -1;
            DoLayout();
            sc.JumpTo(0);
            Invalidate();
        }

        public void SlideIn()
        {
            slideT = 0f;
            Motion.To(this, "slide", 0f, 1f, 170, v => { slideT = v; Invalidate(); }, Motion.EaseOut);
        }

        string FromLabel => "From Ep " + fromEpisode.ToString("00", CultureInfo.InvariantCulture);
        bool AnyChecked => episodes.Any(e => e.Checked);

        void DoLayout()
        {
            hits.Clear();
            int pad = S(16);
            hits["back"] = new Rectangle(pad, S(14), S(74), S(30));
            int pillY = S(60), x = pad, pillH = S(28);
            if (episodes.Count > 0)
            {
                x = AddPill("pill:all", "All episodes", x, pillY, pillH);
                x = AddPill("pill:clear", "Clear", x, pillY, pillH);
                if (fromEpisode > 0) AddPill("pill:from", FromLabel, x, pillY, pillH);
            }
            listArea = new Rectangle(pad, S(100), Math.Max(S(100), Width - pad * 2), Math.Max(S(40), Height - S(100) - S(66)));
            if (episodes.Count > 0)
            {
                int by = Height - S(50), bh = S(34), right = Width - pad;
                right = AddButton("btn:play", "Play selected", right, by, bh);
                right = AddButton("btn:both", "Stream & download", right, by, bh);
                AddButton("btn:folder", "Download folder", right, by, bh);
            }
        }

        int AddPill(string key, string text, int x, int y, int h)
        {
            int w = StreamUi.Measure(text, fSmall) + S(24);
            hits[key] = new Rectangle(x, y, w, h);
            return x + w + S(6);
        }

        int AddButton(string key, string text, int right, int y, int h)
        {
            int w = StreamUi.Measure(text, fBold) + S(26);
            hits[key] = new Rectangle(right - w, y, w, h);
            return right - w - S(8);
        }

        Rectangle RowRect(int i) =>
            new Rectangle(listArea.X, listArea.Y + i * RowStep - sc.Value, listArea.Width - (ContentHeight > listArea.Height ? S(10) : 0), RowH);

        // "row:3" plays it, "check:3" ticks it
        string HitAt(Point p)
        {
            DoLayout();
            foreach (var kv in hits)
                if (kv.Value.Contains(p)) return kv.Key;
            if (episodes.Count == 0 || !listArea.Contains(p)) return null;
            int i = (p.Y - listArea.Y + sc.Value) / RowStep;
            if (i < 0 || i >= episodes.Count || !RowRect(i).Contains(p)) return null;
            return (p.X < RowRect(i).X + S(40) ? "check:" : "row:") + i.ToString(CultureInfo.InvariantCulture);
        }

        void Activate(string key, bool shift)
        {
            if (key == null) return;
            if (key == "back") { BackRequested?.Invoke(); return; }
            if (key == "pill:all") BatchPlan.SelectAll(episodes);
            else if (key == "pill:clear") BatchPlan.Clear(episodes);
            else if (key == "pill:from") BatchPlan.SelectFrom(episodes, fromEpisode);
            else if (key == "btn:play") { if (AnyChecked) Chosen?.Invoke(DownloadMode.StreamOnly, null); }
            else if (key == "btn:both") { if (AnyChecked) Chosen?.Invoke(DownloadMode.StreamAndDownload, null); }
            else if (key == "btn:folder") { if (AnyChecked) Chosen?.Invoke(DownloadMode.DownloadOnly, null); }
            else
            {
                int colon = key.IndexOf(':');
                if (colon < 0 || !int.TryParse(key.Substring(colon + 1), out int i) || i < 0 || i >= episodes.Count) return;
                if (shift)
                {
                    if (anchor < 0 || anchor >= episodes.Count) { anchor = i; episodes[i].Checked = true; }
                    else BatchPlan.SelectRange(episodes, anchor, i, episodes[anchor].Checked);
                }
                else if (key.StartsWith("check:", StringComparison.Ordinal))
                {
                    episodes[i].Checked = !episodes[i].Checked;
                    anchor = i;
                }
                else
                {
                    Chosen?.Invoke(DownloadMode.StreamOnly, episodes[i]);
                    return;
                }
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (sc == null) return;
            DoLayout();
            sc.Fit();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            sc.Wheel(e.Delta, S(72));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) { Cursor = Cursors.Default; return; }
            string key = HitAt(e.Location);
            int row = -1;
            if (key != null && (key.StartsWith("row:", StringComparison.Ordinal) || key.StartsWith("check:", StringComparison.Ordinal)))
                int.TryParse(key.Substring(key.IndexOf(':') + 1), out row);
            Cursor = key != null ? Cursors.Hand : Cursors.Default;
            if (key == hoverKey && row == hoverRow) return;
            hoverKey = key;
            hoverRow = row;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            sc.Leave();
            hoverKey = null;
            hoverRow = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left || sc.MouseDown(e)) return;
            pressedKey = HitAt(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (sc.MouseUp(e)) return;
            string key = pressedKey;
            pressedKey = null;
            Invalidate();
            if (e.Button == MouseButtons.Left && key != null && HitAt(e.Location) == key)
                Activate(key, (ModifierKeys & Keys.Shift) != 0);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            sc.CaptureLost();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            DoLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            float slide = S(18) * (1f - slideT);
            if (slide > 0.1f) g.TranslateTransform(slide, 0);

            var back = hits["back"];
            Theme.Fill(g, back, pressedKey == "back" ? Theme.CardHover : hoverKey == "back" ? Theme.CardHi : Theme.Card, S(8));
            Theme.Stroke(g, new RectangleF(back.X + 0.5f, back.Y + 0.5f, back.Width - 1, back.Height - 1),
                Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
            TextRenderer.DrawText(g, "< Back", fBold, back, Theme.Text, Ux.C);

            var head = new Rectangle(back.Right + S(12), back.Y, Math.Max(S(60), Width - back.Right - S(28)), back.Height);
            TextRenderer.DrawText(g, title, Bidi.HasArabic(title) ? fArabic : fHeading, head, Theme.Text, Ux.L);

            if (episodes.Count == 0)
                TextRenderer.DrawText(g, message ?? "", fTitle, new Rectangle(S(16), S(100), Math.Max(S(60), Width - S(32)), Math.Max(S(40), Height - S(160))), Theme.Sub, Ux.C);
            else
                PaintList(g);

            if (slide > 0.1f) g.ResetTransform();
            if (slideT < 0.999f)
                using (var fade = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1f - slideT)), Theme.Bg)))
                    g.FillRectangle(fade, ClientRectangle);
        }

        void PaintList(Graphics g)
        {
            foreach (var key in new[] { "pill:all", "pill:clear", "pill:from" })
                if (hits.TryGetValue(key, out var pr))
                    StreamUi.DrawStatusPill(g, s, pr, key == "pill:all" ? "All episodes" : key == "pill:clear" ? "Clear" : FromLabel, false, hoverKey == key, fSmall);
            var last = hits.TryGetValue("pill:from", out var fr) ? fr : hits["pill:clear"];
            TextRenderer.DrawText(g, "Shift+Click selects a range", fSmall,
                new Rectangle(last.Right + S(10), last.Y, Math.Max(0, Width - S(16) - last.Right - S(10)), last.Height), Theme.Dim, Ux.R);

            var state = g.Save();
            g.SetClip(listArea, CombineMode.Intersect);
            int first = Math.Max(0, sc.Value / RowStep);
            for (int i = first; i < episodes.Count; i++)
            {
                var r = RowRect(i);
                if (r.Y > listArea.Bottom) break;
                var ep = episodes[i];
                bool hover = hoverRow == i;
                Surface.DrawElevatedCard(g, r, S(8), s, hover ? 1f : 0f, 0f);
                StreamUi.DrawCheckBox(g, s, new Rectangle(r.X + S(12), r.Y + (r.Height - S(18)) / 2, S(18), S(18)), ep.Checked, hoverKey == "check:" + i.ToString(CultureInfo.InvariantCulture));

                var labelR = new Rectangle(r.X + S(42), r.Y, S(66), r.Height);
                TextRenderer.DrawText(g, ep.Label, fBold, labelR, ep.Checked ? Theme.Accent : Theme.Sub, Ux.L);

                string size = DebridClient.FormatFileSize(ep.File.Size);
                int sizeW = S(78);
                TextRenderer.DrawText(g, size, fSmall, new Rectangle(r.Right - S(12) - sizeW, r.Y, sizeW, r.Height), Theme.Dim, Ux.R);

                string name = ep.File.FileName ?? "";
                var nameR = new Rectangle(labelR.Right + S(4), r.Y, Math.Max(0, r.Right - S(20) - sizeW - labelR.Right - S(4)), r.Height);
                TextRenderer.DrawText(g, name, Bidi.HasArabic(name) ? fArabic : fTitle, nameR, ep.Checked ? Theme.Text : Theme.Sub, Ux.L);
            }
            g.Restore(state);
            if (ContentHeight > listArea.Height) sc.DrawBar(g);

            var chosen = episodes.Where(x => x.Checked).ToList();
            string total = DebridClient.FormatFileSize(chosen.Sum(x => x.File.Size));
            string summary = chosen.Count.ToString(CultureInfo.InvariantCulture) + " selected" + (total.Length > 0 ? " · " + total : "");
            var folderR = hits["btn:folder"];
            TextRenderer.DrawText(g, summary, fSmall, new Rectangle(S(16), folderR.Y, Math.Max(0, folderR.X - S(24)), folderR.Height), Theme.Dim, Ux.L);

            DrawAction(g, "btn:folder", "Download folder", false, chosen.Count > 0);
            DrawAction(g, "btn:both", "Stream & download", false, chosen.Count > 0);
            DrawAction(g, "btn:play", "Play selected", true, chosen.Count > 0);
        }

        void DrawAction(Graphics g, string key, string text, bool primary, bool enabled)
        {
            var r = hits[key];
            bool hover = enabled && hoverKey == key, pressed = enabled && pressedKey == key;
            if (primary && enabled)
                Theme.FillAccent(g, r, S(8), hover ? 1f : 0f, pressed ? 1f : 0f, topHighlight: true);
            else
            {
                Theme.Fill(g, r, pressed || hover ? Theme.CardHover : Theme.Card, S(8));
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1),
                    Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
            }
            TextRenderer.DrawText(g, text, fBold, r, !enabled ? Theme.Dim : primary ? Theme.Ink : Theme.Text, Ux.C);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                sc.Dispose();
                fHeading?.Dispose(); fTitle?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fArabic?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
