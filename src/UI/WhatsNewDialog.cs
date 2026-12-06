using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // "Blend X.Y.Z is available": the release notes, Download & update, Later. Drawn by Blend, no native chrome.
    // With an install action it runs the download itself; without one, Download just answers OK to the caller.
    sealed class WhatsNewDialog : Form
    {
        public const int LogicalWidth = 500, LogicalHeight = 470;

        float s;
        readonly ReleaseInfo release;
        readonly string currentVersion;
        readonly Func<Action<int>, CancellationToken, Task> install;
        readonly NotesView notes;
        readonly FlatBtn later, download;
        Font fTitle, fSub, fSmall;
        Rectangle titleRect, subRect, closeRect, cardRect, statusRect;
        bool closeHover;
        CancellationTokenSource work;

        public bool Quiet;                      // shown on its own at startup: never takes the keyboard from the video
        public event Action Updated;            // the new version is in place and started: this one should close
        public string Status { get; private set; }
        bool statusError;

        public WhatsNewDialog(float scale, ReleaseInfo release, string currentVersion, Func<Action<int>, CancellationToken, Task> install)
        {
            s = scale > 0.25f ? scale : Dpi.Primary;
            this.release = release;
            this.currentVersion = currentVersion;
            this.install = install;
            Text = "What's new in Blend";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            notes = new NotesView(s, ReleaseNotes.Parse(release?.Body));
            later = new FlatBtn("Later", s) { BackColor = Theme.Bg };
            download = new FlatBtn("Download & update", s, true) { BackColor = Theme.Bg, Enabled = !string.IsNullOrEmpty(release?.ZipUrl) };
            later.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            download.Click += (o, e) => StartDownload();
            Controls.Add(notes);
            Controls.Add(later);
            Controls.Add(download);
            if (!download.Enabled) Status = "This release has no download yet.";
            BuildFonts();
            Layout_();
        }

        public string Heading => "Blend " + (release?.VersionText ?? "") + " is available";
        public string VersionLine => SettingsForm.FormatDisplayVersion(currentVersion) + "  →  " + (release?.VersionText ?? "");
        public IReadOnlyList<NoteLine> LinesForTest => notes.Lines;
        public Rectangle NotesBoundsForTest => notes.Bounds;
        public Rectangle LaterBoundsForTest => later.Bounds;
        public Rectangle DownloadBoundsForTest => download.Bounds;
        public int NotesScrollForTest => notes.Scroller.Value;
        public int NotesHeightForTest => notes.ContentHeight;
        public void WheelForTest(int delta) => notes.Wheel(delta);
        public void PressDownloadForTest() => StartDownload();

        int S(float v) => (int)Math.Round(v * s);

        void BuildFonts()
        {
            var a = fTitle; var b = fSub; var c = fSmall;
            fTitle = Theme.UiSemi(14f, s);
            fSub = Theme.Ui(9.5f, s);
            fSmall = Theme.Ui(8.75f, s);
            a?.Dispose(); b?.Dispose(); c?.Dispose();
        }

        void Layout_()
        {
            int w = S(LogicalWidth), h = S(LogicalHeight), pad = S(20);
            ClientSize = new Size(w, h);
            closeRect = new Rectangle(w - S(44), S(14), S(30), S(30));
            titleRect = new Rectangle(pad, S(16), closeRect.Left - pad - S(8), S(30));
            subRect = new Rectangle(pad, titleRect.Bottom + S(2), w - 2 * pad, S(20));
            int bh = S(34), by = h - pad - bh;
            download.FitWidth(150, 34);
            later.FitWidth(88, 28);
            download.SetBounds(w - pad - download.Width, by, download.Width, bh);
            later.SetBounds(download.Left - S(8) - later.Width, by, later.Width, bh);
            statusRect = new Rectangle(pad, by, Math.Max(0, later.Left - pad - S(10)), bh);
            cardRect = new Rectangle(pad, subRect.Bottom + S(14), w - 2 * pad, by - S(16) - subRect.Bottom - S(14));
            var inner = Rectangle.Inflate(cardRect, -S(5), -S(5));
            notes.Bounds = inner;
        }

        void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            notes.SetScale(s);
            later.SetScale(s);
            download.SetScale(s);
            Layout_();
            Invalidate(true);
        }

        void SetStatus(string text, bool error)
        {
            Status = text;
            statusError = error;
            if (!IsDisposed) Invalidate(statusRect);
        }

        async void StartDownload()
        {
            if (!download.Enabled) return;
            if (install == null) { DialogResult = DialogResult.OK; Close(); return; }
            if (work != null) return;
            var mine = work = new CancellationTokenSource();
            var ui = SynchronizationContext.Current;
            download.Enabled = false;
            later.Text = "Cancel";
            later.Invalidate();
            SetStatus("Downloading...", false);
            try
            {
                await install(pct => ui?.Post(_ => { if (!IsDisposed && work == mine) SetStatus("Downloading " + pct.ToString(CultureInfo.InvariantCulture) + "%...", false); }, null), mine.Token);
                Updated?.Invoke();
                if (!IsDisposed) Close();
            }
            catch (OperationCanceledException) when (mine.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Crash(ex);
                if (IsDisposed) return;
                work = null;
                download.Enabled = true;
                later.Text = "Later";
                later.Invalidate();
                SetStatus("Update failed. Previous version kept.", true);
            }
        }

        protected override bool ShowWithoutActivation => Quiet;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Color edge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            TextRenderer.DrawText(g, Heading, fTitle, titleRect, Theme.Text, Ux.L);
            TextRenderer.DrawText(g, VersionLine, fSub, subRect, Theme.Sub, Ux.L);
            Theme.Fill(g, cardRect, Theme.Card, S(10));
            Theme.Stroke(g, new RectangleF(cardRect.X + 0.5f, cardRect.Y + 0.5f, cardRect.Width - 1, cardRect.Height - 1), edge, S(10), Math.Max(1, s));
            if (!string.IsNullOrEmpty(Status))
                TextRenderer.DrawText(g, Status, fSmall, statusRect, statusError ? Theme.Red : Theme.Sub, Ux.L);
            if (closeHover) Theme.Fill(g, closeRect, Theme.CardHi, S(7));
            float cx = closeRect.X + closeRect.Width / 2f, cy = closeRect.Y + closeRect.Height / 2f, d = S(4.5f);
            using (var pen = new Pen(closeHover ? Theme.Text : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
            }
            g.SmoothingMode = SmoothingMode.None;
            using (var pen = new Pen(edge)) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool on = closeRect.Contains(e.Location);
            if (on == closeHover) return;
            closeHover = on;
            Cursor = on ? Cursors.Hand : Cursors.Default;
            Invalidate(closeRect);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (closeHover) { closeHover = false; Invalidate(closeRect); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && closeRect.Contains(e.Location)) { DialogResult = DialogResult.Cancel; Close(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            notes.Wheel(e.Delta);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape: DialogResult = DialogResult.Cancel; Close(); return true;
                case Keys.Up: notes.Wheel(120); return true;
                case Keys.Down: notes.Wheel(-120); return true;
                case Keys.PageUp: notes.Wheel(480); return true;
                case Keys.PageDown: notes.Wheel(-480); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Owner != null) SetScale(Dpi.ForWindow(Handle));
            Round();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated) Round();
        }

        void Round() => Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(12));

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                SetScale(newScale);
                Location = new Point(suggested.X, suggested.Y);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            const int WM_NCHITTEST = 0x84, HTCLIENT = 1, HTCAPTION = 2;
            if (m.Msg != WM_NCHITTEST || (int)m.Result != HTCLIENT) return;
            long l = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
            if (p.Y < cardRect.Top && !closeRect.Contains(p)) m.Result = (IntPtr)HTCAPTION;      // drag by the header
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            try { work?.Cancel(); } catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle?.Dispose(); fSub?.Dispose(); fSmall?.Dispose(); fTitle = fSub = fSmall = null; }
            base.Dispose(disposing);
        }

        sealed class NotesView : Control
        {
            float s;
            public readonly List<NoteLine> Lines;
            public readonly SmoothScroller Scroller;
            readonly List<Rectangle> boxes = new List<Rectangle>();
            Font fBody, fHead;
            public int ContentHeight { get; private set; }

            const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

            public NotesView(float scale, List<NoteLine> lines)
            {
                s = scale;
                Lines = lines;
                BackColor = Theme.Card;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BuildFonts();
                Scroller = new SmoothScroller(this, () => ContentHeight - Height) { S = v => S(v) };
            }

            int S(float v) => (int)Math.Round(v * s);

            void BuildFonts()
            {
                var a = fBody; var b = fHead;
                fBody = Theme.Ui(9.5f, s);
                fHead = Theme.UiSemi(10.5f, s);
                a?.Dispose(); b?.Dispose();
            }

            public void SetScale(float newScale)
            {
                s = newScale;
                BuildFonts();
                Measure_();
            }

            public void Wheel(int delta) => Scroller.Wheel(delta, S(56));

            int Indent(NoteLine l) => l.Kind == NoteKind.Bullet ? S(16) + l.Level * S(16) : 0;

            void Measure_()
            {
                boxes.Clear();
                int pad = S(11), y = S(9), width = Math.Max(S(60), Width - pad * 2 - S(6));
                for (int i = 0; i < Lines.Count; i++)
                {
                    var l = Lines[i];
                    if (l.Kind == NoteKind.Gap) { boxes.Add(new Rectangle(pad, y, 0, S(8))); y += S(8); continue; }
                    if (l.Kind == NoteKind.Heading && i > 0 && Lines[i - 1].Kind != NoteKind.Gap) y += S(8);
                    var font = l.Kind == NoteKind.Heading ? fHead : fBody;
                    int w = width - Indent(l);
                    int h = TextRenderer.MeasureText(l.Text, font, new Size(w, int.MaxValue), Wrap).Height;
                    boxes.Add(new Rectangle(pad + Indent(l), y, w, h));
                    y += h + S(l.Kind == NoteKind.Heading ? 7 : 5);
                }
                ContentHeight = y + S(6);
                Scroller?.Fit();
                Invalidate();
            }

            protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Measure_(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(BackColor);
                int off = Scroller.Value;
                for (int i = 0; i < boxes.Count && i < Lines.Count; i++)
                {
                    var l = Lines[i];
                    var r = boxes[i];
                    r.Y -= off;
                    if (l.Kind == NoteKind.Gap || r.Bottom < 0 || r.Top > Height) continue;
                    if (l.Kind == NoteKind.Bullet)
                    {
                        float dot = Math.Max(3f, 4f * s);
                        using (var brush = new SolidBrush(l.Level == 0 ? Theme.Accent : Theme.Dim))
                            g.FillEllipse(brush, r.X - S(11), r.Y + fBody.Height / 2f - dot / 2f, dot, dot);
                    }
                    TextRenderer.DrawText(g, l.Text, l.Kind == NoteKind.Heading ? fHead : fBody, r, l.Kind == NoteKind.Text ? Theme.Sub : Theme.Text, Wrap);
                }
                Scroller.DrawBar(g);
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                Wheel(e.Delta);
                if (e is HandledMouseEventArgs h) h.Handled = true;
            }

            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Scroller.MouseDown(e); }
            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Scroller.MouseMove(e); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Scroller.MouseUp(e); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Scroller.Leave(); }
            protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); Scroller.CaptureLost(); }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { Scroller.Dispose(); fBody?.Dispose(); fHead?.Dispose(); fBody = fHead = null; }
                base.Dispose(disposing);
            }
        }
    }
}
