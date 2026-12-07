using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Floating smoked-glass stacked audio lanes drawer anchored cleanly right above the edit dock.
    // Displays embedded & external audio layers with waveform level lines, interactive area-level envelope,
    // crisp Mute/Solo pills, base gain badge (scroll/drag/double-click), external drag-to-offset clip bar,
    // and "+ Add audio" action. All edits batch cleanly into EditHistory.
    sealed class AudioLanesDrawer : Form
    {
        float s;
        readonly EditTimeline timeline;
        readonly EditHistory history;
        readonly HintWindow hint;
        readonly SmoothScroller sc;
        readonly PopupChrome chrome = new PopupChrome();
        Font fTitle, fBold, fBody, fSmall, fGlyph;

        readonly Dictionary<string, float[]> waveforms = new Dictionary<string, float[]>(StringComparer.Ordinal);
        readonly Dictionary<string, float> wfAlpha = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly HashSet<string> scanningLayers = new HashSet<string>(StringComparer.Ordinal);
        readonly List<AudioLaneRowRects> laneRects = new List<AudioLaneRowRects>();

        Rectangle addBtnRect, resetBtnRect, closeBtnRect;
        Rectangle barAnchorScreen;
        Point restLoc;
        bool closing;
        double positionSec, durationSec;

        const int SlidePx = 11;
        const int WM_DPICHANGED = 0x02E0;

        string hoverKey, pressedKey;
        int hoverLane = -1, hoverEnvPt = -1;
        double hoverEnvTime, hoverEnvGain = EditAudio.DefaultGain;
        bool hoverEnvActive;

        // Active drag state
        enum DragMode { None, EnvelopePoint, GainBadge, ExternalOffset }
        DragMode dragMode;
        int dragLane = -1;
        AudioEnvelopePoint dragEnvRef;
        int dragStartX, dragStartY;
        double dragStartVal;

        public event Action AudioChanged;
        public event Action AddAudioRequested;
        public event Action<string> RemoveLayerRequested;
        public event Action DrawerClosed;

        public bool Dragging => dragMode != DragMode.None;
        public bool IsClosingOrDisposed => closing || IsDisposed;

        public AudioLanesDrawer(float scale, EditTimeline timeline, EditHistory history)
        {
            s = scale;
            this.timeline = timeline;
            this.history = history ?? new EditHistory(timeline);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            BuildFonts();
            hint = new HintWindow(scale);
            sc = new SmoothScroller(this, () => ContentH - ListRect().Height) { S = v => S(v) };
            ClientSize = new Size(S(640), AudioLaneLayout.ComputeDrawerHeight(LayerCount, s));
        }

        int S(float v) => (int)Math.Round(v * s);
        int LayerCount => timeline?.Audio?.Layers?.Count ?? 0;
        int HeaderH => AudioLaneLayout.HeaderHeight(s);
        int ContentH => AudioLaneLayout.ComputeContentHeight(LayerCount, s);
        Rectangle ListRect() => new Rectangle(S(8), HeaderH, Math.Max(S(240), Width - S(16)), Math.Max(AudioLaneLayout.LaneHeight(s), Height - HeaderH - AudioLaneLayout.BottomPad(s)));

        void BuildFonts()
        {
            var o1 = fTitle; var o2 = fBold; var o3 = fBody; var o4 = fSmall; var o5 = fGlyph;
            fTitle = Theme.UiSemi(10f, s);
            fBold = Theme.UiSemi(8.5f, s);
            fBody = Theme.Ui(8.75f, s);
            fSmall = Theme.Ui(8f, s);
            fGlyph = Theme.Icons(8.5f, s);
            o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose();
        }

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            hint.SetScale(s);
            if (!barAnchorScreen.IsEmpty) Reposition(barAnchorScreen, animateHeight: false);
            Invalidate();
        }

        public void SetPlayback(double posSec, double durSec)
        {
            bool changed = Math.Abs(positionSec - posSec) > 0.02 || Math.Abs(durationSec - durSec) > 0.05;
            positionSec = posSec;
            durationSec = durSec;
            if (changed && Visible && !closing) Invalidate();
        }

        public void SetLayerScanning(string layerId, bool scanning)
        {
            if (string.IsNullOrEmpty(layerId)) return;
            if (scanning) scanningLayers.Add(layerId);
            else scanningLayers.Remove(layerId);
            if (Visible && !closing) Invalidate();
        }

        public void SetWaveform(string layerId, float[] peaks)
        {
            if (string.IsNullOrEmpty(layerId)) return;
            scanningLayers.Remove(layerId);
            waveforms[layerId] = peaks ?? new float[0];
            if (peaks != null && peaks.Length > 0)
            {
                if (!Motion.AnimationsEnabled || !Visible)
                {
                    wfAlpha[layerId] = 1f;
                    Invalidate();
                }
                else
                {
                    float cur = wfAlpha.TryGetValue(layerId, out float a) ? a : 0f;
                    Motion.To(this, "wf:" + layerId, cur, 1f, 260, v => { wfAlpha[layerId] = v; Invalidate(); }, Motion.EaseOutQuint, allowHidden: true);
                }
            }
            else
            {
                wfAlpha[layerId] = 0f;
                Invalidate();
            }
        }

        public void ClearWaveforms()
        {
            waveforms.Clear();
            wfAlpha.Clear();
            scanningLayers.Clear();
            Invalidate();
        }

        public void Retheme()
        {
            BackColor = Theme.Bg;
            if (IsHandleCreated)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(12));
            Invalidate();
        }

        public void RefreshView(bool animateHeight = true)
        {
            if (IsClosingOrDisposed) return;
            if (!barAnchorScreen.IsEmpty) Reposition(barAnchorScreen, animateHeight);
            sc.Fit();
            Invalidate();
        }

        public void OpenAbove(Form ownerForm, Rectangle barBoundsScreen)
        {
            if (IsDisposed) return;
            closing = false;
            barAnchorScreen = barBoundsScreen;
            SetScale(Dpi.ForRect(barBoundsScreen));
            var wa = Screen.FromRectangle(barBoundsScreen).WorkingArea;
            var target = AudioLaneLayout.ComputeDrawerBounds(barBoundsScreen, wa, LayerCount, s);
            restLoc = target.Location;
            ClientSize = target.Size;
            sc.Fit();
            if (ownerForm != null && !ownerForm.IsDisposed) Owner = ownerForm;

            if (!Visible)
            {
                Opacity = Motion.AnimationsEnabled ? 0.01 : 1.0;
                Location = new Point(restLoc.X, restLoc.Y + (Motion.AnimationsEnabled ? SlidePx : 0));
                Show(ownerForm);
                Motion.To(this, "open", 0f, 1f, Motion.PopupMs, v =>
                {
                    if (IsDisposed || closing) return;
                    Opacity = Math.Max(0.01, v);
                    Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(SlidePx * (1f - v)));
                }, Motion.EaseOutQuint, allowHidden: true);
            }
            else
            {
                Location = restLoc;
                Opacity = 1.0;
                Invalidate();
            }
        }

        public void Reposition(Rectangle barBoundsScreen, bool animateHeight = false)
        {
            if (IsClosingOrDisposed || barBoundsScreen.IsEmpty) return;
            barAnchorScreen = barBoundsScreen;
            var wa = Screen.FromRectangle(barBoundsScreen).WorkingArea;
            var target = AudioLaneLayout.ComputeDrawerBounds(barBoundsScreen, wa, LayerCount, s);
            restLoc = target.Location;

            if (!animateHeight || !Visible || !Motion.AnimationsEnabled || target.Height == Height)
            {
                Motion.Cancel(this, "hglide");
                Bounds = target;
                sc.Fit();
                SyncChrome();
                return;
            }

            int startH = Height;
            int endH = target.Height;
            int bottomY = target.Bottom;
            Motion.To(this, "hglide", startH, endH, 180, v =>
            {
                if (IsDisposed || closing) return;
                int h = Math.Max(HeaderH + AudioLaneLayout.LaneHeight(s), (int)Math.Round(v));
                Bounds = new Rectangle(target.X, bottomY - h, target.Width, h);
                sc.Fit();
                Invalidate();
            }, Motion.EaseOutQuint, allowHidden: true);
        }

        public void CloseDrawer(bool instant = false)
        {
            if (closing || IsDisposed) return;
            closing = true;
            CancelActiveDrag(commit: true);
            hint.Cancel();
            Motion.Cancel(this, "open");
            Motion.Cancel(this, "hglide");
            if (!instant && Visible && Motion.AnimationsEnabled)
            {
                float startOp = (float)Opacity;
                Motion.To(this, "close", 0f, 1f, 130, v =>
                {
                    if (IsDisposed) return;
                    Opacity = Math.Max(0.01, startOp * (1f - v));
                    if (!restLoc.IsEmpty) Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(SlidePx * v));
                }, Motion.EaseOutQuint, () =>
                {
                    if (!IsDisposed) Close();
                }, allowHidden: true);
                return;
            }
            Close();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(12));
        }

        void SyncChrome() => chrome.Sync(this, s, S(12));
        protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); SyncChrome(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) SyncChrome(); else chrome.Hide(); }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            SyncChrome();
            if (IsHandleCreated && !Theme.IsWin11)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(12));
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            chrome.Hide();
            DrawerClosed?.Invoke();
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                if (newDpi >= 96) SetScale(newDpi / 96f);
                return;
            }
            base.WndProc(ref m);
        }

        // ---------------------------------------------------------------- layout & hit testing
        void ComputeLayout()
        {
            laneRects.Clear();
            int pad = S(10);
            int closeW = S(22), closeH = S(22);
            closeBtnRect = new Rectangle(Width - pad - closeW, (HeaderH - closeH) / 2, closeW, closeH);
            int addW = TextRenderer.MeasureText("+ Add audio", fBold, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(20);
            int addH = S(22);
            addBtnRect = new Rectangle(closeBtnRect.Left - S(6) - addW, (HeaderH - addH) / 2, addW, addH);
            if (timeline?.Audio?.HasCustomAudioEdits == true)
            {
                int resW = TextRenderer.MeasureText("Reset", fBold, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(18);
                resetBtnRect = new Rectangle(addBtnRect.Left - S(6) - resW, (HeaderH - addH) / 2, resW, addH);
            }
            else
            {
                resetBtnRect = Rectangle.Empty;
            }

            var lr = ListRect();
            bool hasBar = ContentH > lr.Height;
            var layers = timeline?.Audio?.Layers;
            if (layers == null) return;
            for (int i = 0; i < layers.Count; i++)
            {
                laneRects.Add(AudioLaneLayout.ComputeLaneRects(lr, i, sc.Value, hasBar, layers[i], durationSec, s));
            }
        }

        string HitAt(Point p, out int laneIdx, out int envPtIdx)
        {
            ComputeLayout();
            laneIdx = -1;
            envPtIdx = -1;
            if (closeBtnRect.Contains(p)) return "close";
            if (addBtnRect.Contains(p)) return "add";
            if (!resetBtnRect.IsEmpty && resetBtnRect.Contains(p)) return "reset";

            var lr = ListRect();
            if (!lr.Contains(p)) return null;

            var layers = timeline?.Audio?.Layers;
            if (layers == null) return null;
            for (int i = 0; i < laneRects.Count && i < layers.Count; i++)
            {
                var r = laneRects[i];
                if (!r.Row.Contains(p)) continue;
                laneIdx = i;
                var layer = layers[i];
                if (!r.Remove.IsEmpty && r.Remove.Contains(p)) return "rem:" + i;
                if (r.Mute.Contains(p)) return "mute:" + i;
                if (r.Solo.Contains(p)) return "solo:" + i;
                if (r.Gain.Contains(p)) return "gain:" + i;

                if (r.Track.Contains(p) && durationSec > 0)
                {
                    var hit = AudioEnvelopeMath.HitTest(p, r.Track, r.Track, null, null, layer, durationSec, s, allowEnvelope: true);
                    if (hit.Kind == TimelineHitKind.EnvelopePoint) { envPtIdx = hit.PointIndex; return "envpt:" + i; }
                    if (hit.Kind == TimelineHitKind.EnvelopeLine) return "envline:" + i;
                    if (layer.Kind == AudioLayerKind.External && !r.ClipBar.IsEmpty && r.ClipBar.Contains(p))
                        return "offset:" + i;
                    return "track:" + i;
                }
                return "row:" + i;
            }
            return null;
        }

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            ComputeLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);

            var surface = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float rad = S(12f);
            Theme.Fill(g, surface, Theme.MenuBack, rad);
            Theme.FillGradient(g, surface, Color.FromArgb(242, Theme.GlassTop), Color.FromArgb(242, Theme.GlassBottom), rad);

            // Header
            int pad = S(12);
            string title = LayerCount == 1 ? "Audio layer" : "Audio layers (" + LayerCount + ")";
            int headerRight = !resetBtnRect.IsEmpty ? resetBtnRect.Left : addBtnRect.Left;
            TextRenderer.DrawText(g, title, fTitle, new Rectangle(pad, 0, Math.Max(S(80), headerRight - pad - S(8)), HeaderH), Theme.Text, Ux.L | TextFormatFlags.PreserveGraphicsClipping);

            // Subtle "Reset" pill (shown only when custom audio edits exist)
            if (!resetBtnRect.IsEmpty)
            {
                float rH = hoverKey == "reset" ? 1f : 0f;
                float rP = pressedKey == "reset" ? 1f : 0f;
                var rbr = new RectangleF(resetBtnRect.X, resetBtnRect.Y + rP * 0.8f * s, resetBtnRect.Width, resetBtnRect.Height);
                Surface.DrawFrostedPill(g, rbr, rbr.Height / 2f, rH, rP, s, baseAlpha: 155);
                Surface.DrawText(g, "Reset", fBold, rbr, hoverKey == "reset" ? Theme.Text : Theme.Sub, Ux.C | TextFormatFlags.PreserveGraphicsClipping);
            }

            // "+ Add audio" pill
            float addH = hoverKey == "add" ? 1f : 0f;
            float addP = pressedKey == "add" ? 1f : 0f;
            var abr = new RectangleF(addBtnRect.X, addBtnRect.Y + addP * 0.8f * s, addBtnRect.Width, addBtnRect.Height);
            Surface.DrawFrostedPill(g, abr, abr.Height / 2f, addH, addP, s, baseAlpha: 185);
            Surface.DrawText(g, "+ Add audio", fBold, abr, Theme.Text, Ux.C | TextFormatFlags.PreserveGraphicsClipping);

            // Close button
            bool closeHot = hoverKey == "close";
            if (closeHot) Theme.Fill(g, closeBtnRect, Theme.CardHi, S(6));
            Theme.Glyph(g, Theme.GClose, fGlyph, closeBtnRect, closeHot ? Theme.Text : Theme.Sub);

            // Lanes list
            var lr = ListRect();
            g.SetClip(lr);
            var layers = timeline?.Audio?.Layers;
            bool anySolo = layers != null && layers.Any(l => l.Solo);
            if (layers != null)
            {
                for (int i = 0; i < laneRects.Count && i < layers.Count; i++)
                {
                    var r = laneRects[i];
                    if (r.Row.Bottom < lr.Y || r.Row.Top > lr.Bottom) continue;
                    PaintLane(g, i, layers[i], r, anySolo);
                }
            }
            sc.DrawBar(g);
            g.ResetClip();

            Surface.DrawSpecularRim(g, surface, rad, Theme.GlassRimTop, Theme.GlassRimBottom, Math.Max(1f, s));
        }

        void PaintLane(Graphics g, int idx, AudioLayer layer, AudioLaneRowRects r, bool anySolo)
        {
            bool effectiveMuted = layer.Muted || (anySolo && !layer.Solo);
            bool rowHot = hoverLane == idx;

            // Row card fill
            Color cardBg = rowHot ? Color.FromArgb(175, Theme.CardHi) : Color.FromArgb(145, Theme.CardSoft);
            Theme.Fill(g, r.Row, cardBg, S(7));
            if (rowHot)
                Surface.DrawSpecularRim(g, r.Row, S(7), Color.FromArgb(42, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 1f);

            // Label chip
            string label = string.IsNullOrWhiteSpace(layer.DisplayName) ? ("Audio " + (idx + 1)) : layer.DisplayName;
            Color labelCol = effectiveMuted ? Theme.Dim : Theme.Text;
            TextRenderer.DrawText(g, label, fBold, r.Label, labelCol, Ux.L | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping);

            // External remove button
            if (!r.Remove.IsEmpty)
            {
                bool rHot = hoverKey == "rem:" + idx;
                if (rHot) Theme.Fill(g, r.Remove, Color.FromArgb(75, Theme.Red), S(4));
                Theme.Glyph(g, Theme.GClose, fGlyph, r.Remove, rHot ? Theme.Red : Theme.Dim);
            }

            // Mute 'M' pill
            DrawToggleChip(g, r.Mute, "M", "mute:" + idx, active: layer.Muted, activeColor: Theme.Red);
            // Solo 'S' pill
            DrawToggleChip(g, r.Solo, "S", "solo:" + idx, active: layer.Solo, activeColor: Theme.Accent);

            // Base gain badge (100%)
            int pct = (int)Math.Round(EditAudio.ClampGain(layer.Gain) * 100.0);
            bool gHot = hoverKey == "gain:" + idx || (dragMode == DragMode.GainBadge && dragLane == idx);
            bool gCustom = Math.Abs(layer.Gain - EditAudio.DefaultGain) > 0.005;
            Theme.Fill(g, r.Gain, gHot ? Theme.CardHi : gCustom ? Theme.AccentSoft : Theme.Card, S(4));
            TextRenderer.DrawText(g, pct + "%", fSmall, r.Gain, gCustom ? Theme.Accent : gHot ? Theme.Text : Theme.Sub, Ux.C | TextFormatFlags.PreserveGraphicsClipping);

            // Track waveform & envelope area
            var tr = new RectangleF(r.Track.X, r.Track.Y, r.Track.Width, r.Track.Height);
            Theme.Fill(g, tr, Color.FromArgb(Theme.Mode == ThemeMode.Oled ? 210 : 175, Theme.Bg), S(5));
            Theme.Stroke(g, new RectangleF(tr.X + 0.5f, tr.Y + 0.5f, tr.Width - 1f, tr.Height - 1f), Color.FromArgb(32, 255, 255, 255), S(5), 1f);

            RectangleF waveArea = tr;
            if (layer.Kind == AudioLayerKind.External && !r.ClipBar.IsEmpty)
            {
                bool offHot = hoverKey == "offset:" + idx || (dragMode == DragMode.ExternalOffset && dragLane == idx);
                Color clipFill = effectiveMuted
                    ? Color.FromArgb(40, Theme.Dim)
                    : Color.FromArgb(offHot ? 74 : 48, Theme.Accent);
                Theme.Fill(g, r.ClipBar, clipFill, S(4));
                Theme.Stroke(g, r.ClipBar, Color.FromArgb(offHot ? 210 : 120, effectiveMuted ? Theme.Dim : Theme.Accent), S(4), Math.Max(1f, s));
                waveArea = r.ClipBar;
            }

            // Waveform lines
            float midY = tr.Y + tr.Height * 0.5f;
            float[] peaks = null;
            if (!string.IsNullOrEmpty(layer.Id)) waveforms.TryGetValue(layer.Id, out peaks);
            float alpha = !string.IsNullOrEmpty(layer.Id) && wfAlpha.TryGetValue(layer.Id, out float wa) ? wa : 1f;
            if (peaks != null && peaks.Length > 0 && alpha > 0.01f && waveArea.Width >= 4f)
            {
                float step = Math.Max(2f * s, 2.3f * s);
                int bars = Math.Max(1, (int)Math.Floor(waveArea.Width / step));
                float barW = Math.Max(1f, 1.2f * s);
                float maxHalfH = Math.Max(2f, waveArea.Height * 0.42f);
                int barA = (int)Math.Round((effectiveMuted ? 34 : 110) * alpha);
                Color barCol = layer.Kind == AudioLayerKind.External
                    ? Color.FromArgb(Math.Max(1, Math.Min(255, barA)), Theme.Accent)
                    : Color.FromArgb(Math.Max(1, Math.Min(255, barA)), 238, 242, 248);
                using (var pen = new Pen(barCol, barW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    for (int i = 0; i < bars; i++)
                    {
                        float x = waveArea.X + (i + 0.5f) * (waveArea.Width / bars);
                        int pIdx = Math.Max(0, Math.Min(peaks.Length - 1, (int)((i / (double)bars) * peaks.Length)));
                        float amp = Math.Max(0.05f, peaks[pIdx]);
                        float halfH = Math.Max(1f, amp * maxHalfH);
                        g.DrawLine(pen, x, midY - halfH, x, midY + halfH);
                    }
                }
            }
            else if (!string.IsNullOrEmpty(layer.Id) && scanningLayers.Contains(layer.Id))
            {
                using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f))
                    g.DrawLine(pen, waveArea.X + S(2), midY, waveArea.Right - S(2), midY);
            }

            // Envelope line across track
            if (durationSec > 0 && tr.Width > 6f)
            {
                float pad = Math.Max(2f, 2f * s);
                var pts = new List<PointF>(layer.Envelope.Count + 2);
                pts.Add(new PointF(tr.X, AudioEnvelopeMath.GainToY(layer.EvaluateGain(0), tr, pad)));
                for (int i = 0; i < layer.Envelope.Count; i++)
                {
                    var ep = layer.Envelope[i];
                    pts.Add(new PointF(AudioEnvelopeMath.TimeToX(ep.TimeSec, durationSec, tr), AudioEnvelopeMath.GainToY(ep.Gain, tr, pad)));
                }
                pts.Add(new PointF(tr.Right, AudioEnvelopeMath.GainToY(layer.EvaluateGain(durationSec), tr, pad)));

                bool hotEnv = (hoverKey == "envline:" + idx || hoverKey == "envpt:" + idx) || (dragMode == DragMode.EnvelopePoint && dragLane == idx);
                Color lineCol = effectiveMuted
                    ? Color.FromArgb(70, Theme.Dim)
                    : hotEnv
                        ? Color.White
                        : layer.HasEnvelopeEdits
                            ? Color.FromArgb(225, Theme.Accent)
                            : Color.FromArgb(120, 225, 230, 240);

                if (pts.Count >= 2)
                {
                    using (var pen = new Pen(lineCol, Math.Max(1.2f, (hotEnv ? 1.8f : 1.3f) * s)) { LineJoin = LineJoin.Round })
                        g.DrawLines(pen, pts.ToArray());
                }

                for (int i = 0; i < layer.Envelope.Count; i++)
                {
                    var ep = layer.Envelope[i];
                    var pt = new PointF(AudioEnvelopeMath.TimeToX(ep.TimeSec, durationSec, tr), AudioEnvelopeMath.GainToY(ep.Gain, tr, pad));
                    bool isHot = (dragMode == DragMode.EnvelopePoint && dragLane == idx && dragEnvRef == ep) ||
                                 (hoverKey == "envpt:" + idx && hoverEnvPt == i);
                    float pr = (isHot ? 4.2f : 3.0f) * s;
                    if (isHot) Theme.Disc(g, pt, pr + 3f * s, Color.FromArgb(88, Theme.Accent));
                    Theme.Disc(g, pt, pr + 0.8f * s, Color.FromArgb(165, 10, 10, 14));
                    Theme.Disc(g, pt, pr, isHot ? Color.White : Theme.Accent);
                }

                if (hoverKey == "envline:" + idx && dragMode == DragMode.None && hoverEnvActive)
                {
                    var hp = new PointF(AudioEnvelopeMath.TimeToX(hoverEnvTime, durationSec, tr), AudioEnvelopeMath.GainToY(hoverEnvGain, tr, pad));
                    Theme.Disc(g, hp, 5.8f * s, Color.FromArgb(72, Theme.Accent));
                    Theme.Disc(g, hp, 2.8f * s, Color.White);
                }

                // Live playhead cursor synced with main timeline
                float phX = AudioEnvelopeMath.TimeToX(positionSec, durationSec, tr);
                using (var phPen = new Pen(Color.FromArgb(180, Theme.Text), Math.Max(1f, 1.2f * s)))
                    g.DrawLine(phPen, phX, tr.Y + 1f, phX, tr.Bottom - 1f);
            }
        }

        void DrawToggleChip(Graphics g, Rectangle r, string text, string key, bool active, Color activeColor)
        {
            bool hot = hoverKey == key;
            bool down = pressedKey == key;
            var rr = down ? new Rectangle(r.X, r.Y + 1, r.Width, r.Height) : r;
            Color bg = active ? Color.FromArgb(hot ? 96 : 64, activeColor) : hot ? Theme.CardHi : Theme.Card;
            Color fg = active ? activeColor : hot ? Theme.Text : Theme.Sub;
            Theme.Fill(g, rr, bg, S(4));
            if (active) Theme.Stroke(g, rr, Color.FromArgb(160, activeColor), S(4), 1f);
            TextRenderer.DrawText(g, text, fBold, rr, fg, Ux.C | TextFormatFlags.PreserveGraphicsClipping);
        }

        // ---------------------------------------------------------------- mouse interaction
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            string h = HitAt(e.Location, out int laneIdx, out _);
            if (h != null && h.StartsWith("gain:") && laneIdx >= 0 && laneIdx < LayerCount)
            {
                var layer = timeline.Audio.Layers[laneIdx];
                double step = e.Delta > 0 ? 0.05 : -0.05;
                double next = EditAudio.ClampGain(Math.Round((layer.Gain + step) * 20.0) / 20.0);
                if (Math.Abs(next - EditAudio.DefaultGain) <= 0.025) next = EditAudio.DefaultGain;
                if (history.Do("Audio volume", () => timeline.Audio.SetGain(layer.Id, next)))
                {
                    AudioChanged?.Invoke();
                    Invalidate();
                }
                return;
            }
            sc.Wheel(e.Delta, AudioLaneLayout.LaneHeight(s));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            hint.Cancel();
            if (sc.MouseDown(e)) return;

            string h = HitAt(e.Location, out int laneIdx, out int ptIdx);
            if (e.Button == MouseButtons.Right)
            {
                if (h != null && h.StartsWith("envpt:") && laneIdx >= 0 && laneIdx < LayerCount && ptIdx >= 0)
                {
                    var layer = timeline.Audio.Layers[laneIdx];
                    if (history.Do("Remove audio point", () => layer.RemovePoint(ptIdx)))
                    {
                        AudioChanged?.Invoke();
                        Invalidate();
                    }
                }
                return;
            }
            if (e.Button != MouseButtons.Left || h == null) return;

            pressedKey = h;
            if (laneIdx >= 0 && laneIdx < LayerCount)
            {
                var layer = timeline.Audio.Layers[laneIdx];
                var r = laneRects[laneIdx];
                if (h.StartsWith("envpt:") || h.StartsWith("envline:"))
                {
                    StartEnvelopeDrag(laneIdx, layer, r.Track, e.Location, h.StartsWith("envpt:") ? ptIdx : -1);
                    return;
                }
                if (h.StartsWith("gain:"))
                {
                    dragMode = DragMode.GainBadge;
                    dragLane = laneIdx;
                    dragStartX = e.X;
                    dragStartY = e.Y;
                    dragStartVal = layer.Gain;
                    history.Begin("Audio volume");
                    Capture = true;
                    Invalidate();
                    return;
                }
                if (h.StartsWith("offset:") && layer.Kind == AudioLayerKind.External)
                {
                    dragMode = DragMode.ExternalOffset;
                    dragLane = laneIdx;
                    dragStartX = e.X;
                    dragStartVal = layer.StartOffsetSec;
                    history.Begin("Move audio layer");
                    Capture = true;
                    Invalidate();
                    return;
                }
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragMode != DragMode.None)
            {
                UpdateActiveDrag(e.Location);
                return;
            }
            if (sc.MouseMove(e)) return;

            string h = HitAt(e.Location, out int laneIdx, out int ptIdx);
            hoverKey = h;
            hoverLane = laneIdx;
            hoverEnvPt = ptIdx;

            if (h != null && (h.StartsWith("envpt:") || h.StartsWith("envline:")) && laneIdx >= 0 && laneIdx < LayerCount && durationSec > 0)
            {
                var layer = timeline.Audio.Layers[laneIdx];
                var tr = laneRects[laneIdx].Track;
                hoverEnvActive = true;
                if (ptIdx >= 0 && ptIdx < layer.Envelope.Count)
                {
                    hoverEnvTime = layer.Envelope[ptIdx].TimeSec;
                    hoverEnvGain = layer.Envelope[ptIdx].Gain;
                }
                else
                {
                    hoverEnvTime = AudioEnvelopeMath.XToTime(e.X, durationSec, tr);
                    hoverEnvGain = layer.EvaluateGain(hoverEnvTime);
                }
                hint.Point(this, new Rectangle(e.X - S(6), tr.Y, S(12), tr.Height), AudioEnvelopeMath.FormatTooltip(hoverEnvTime, hoverEnvGain), true);
            }
            else
            {
                hoverEnvActive = false;
                if (h == "add") hint.Point(this, addBtnRect, "Add external audio (.mp3, .wav, .m4a, .flac)", true);
                else if (h == "reset") hint.Point(this, resetBtnRect, "Reset all audio edits for this video", true);
                else if (h != null && h.StartsWith("mute:") && laneIdx >= 0) hint.Point(this, laneRects[laneIdx].Mute, "Mute this layer", true);
                else if (h != null && h.StartsWith("solo:") && laneIdx >= 0) hint.Point(this, laneRects[laneIdx].Solo, "Solo this layer", true);
                else if (h != null && h.StartsWith("gain:") && laneIdx >= 0) hint.Point(this, laneRects[laneIdx].Gain, "Drag or scroll to adjust volume (double-click resets)", true);
                else if (h != null && h.StartsWith("offset:") && laneIdx >= 0) hint.Point(this, Rectangle.Round(laneRects[laneIdx].ClipBar), "Drag horizontally to shift start time", true);
                else hint.Cancel();
            }

            Cursor = h == null ? Cursors.Default
                : h.StartsWith("envpt:") ? Cursors.SizeNS
                : h.StartsWith("offset:") || h.StartsWith("gain:") ? Cursors.SizeWE
                : Cursors.Hand;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragMode != DragMode.None)
            {
                CancelActiveDrag(commit: true);
                pressedKey = null;
                Invalidate();
                return;
            }
            if (sc.MouseUp(e)) return;

            string was = pressedKey;
            pressedKey = null;
            if (e.Button == MouseButtons.Left && was != null)
            {
                string now = HitAt(e.Location, out int laneIdx, out _);
                if (was == now) HandleClick(was, laneIdx);
            }
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            string h = HitAt(e.Location, out int laneIdx, out _);
            if (laneIdx < 0 || laneIdx >= LayerCount) return;
            var layer = timeline.Audio.Layers[laneIdx];
            if (h != null && (h.StartsWith("envpt:") || h.StartsWith("envline:")))
            {
                if (history.Do("Reset audio levels", () => layer.ResetEnvelope()))
                {
                    AudioChanged?.Invoke();
                    Invalidate();
                }
            }
            else if (h != null && h.StartsWith("gain:"))
            {
                if (history.Do("Reset volume", () => timeline.Audio.SetGain(layer.Id, EditAudio.DefaultGain)))
                {
                    AudioChanged?.Invoke();
                    Invalidate();
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            sc.Leave();
            hint.Cancel();
            if (dragMode == DragMode.None)
            {
                hoverKey = null;
                hoverLane = -1;
                hoverEnvPt = -1;
                hoverEnvActive = false;
                Invalidate();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && dragMode != DragMode.None)
            {
                CancelActiveDrag(commit: true);
                pressedKey = null;
                Invalidate();
            }
        }

        void HandleClick(string key, int laneIdx)
        {
            if (key == "close") { CloseDrawer(); return; }
            if (key == "add") { AddAudioRequested?.Invoke(); return; }
            if (key == "reset")
            {
                if (history.Do("Reset audio", () => timeline.Audio.ResetAllEdits()))
                {
                    AudioChanged?.Invoke();
                    RefreshView(animateHeight: true);
                }
                return;
            }
            if (laneIdx < 0 || laneIdx >= LayerCount) return;
            var layer = timeline.Audio.Layers[laneIdx];
            if (key.StartsWith("mute:"))
            {
                if (history.Do(layer.Muted ? "Unmute layer" : "Mute layer", () => timeline.Audio.SetMuted(layer.Id, !layer.Muted)))
                    AudioChanged?.Invoke();
            }
            else if (key.StartsWith("solo:"))
            {
                if (history.Do(layer.Solo ? "Unsolo layer" : "Solo layer", () => timeline.Audio.SetSolo(layer.Id, !layer.Solo)))
                    AudioChanged?.Invoke();
            }
            else if (key.StartsWith("rem:"))
            {
                RemoveLayerRequested?.Invoke(layer.Id);
            }
        }

        void StartEnvelopeDrag(int laneIdx, AudioLayer layer, Rectangle track, Point p, int existingIdx)
        {
            float pad = Math.Max(2f, 2f * s);
            history.Begin("Audio levels");
            if (existingIdx >= 0 && existingIdx < layer.Envelope.Count)
            {
                dragEnvRef = layer.Envelope[existingIdx];
            }
            else
            {
                double t = AudioEnvelopeMath.XToTime(p.X, durationSec, track);
                double g = AudioEnvelopeMath.YToGain(p.Y, track, pad, softSnap: true);
                layer.AddOrUpdatePoint(t, g, mergeToleranceSec: 0.01);
                dragEnvRef = layer.Envelope.OrderBy(pt => Math.Abs(pt.TimeSec - t)).FirstOrDefault();
                AudioChanged?.Invoke();
            }
            dragMode = DragMode.EnvelopePoint;
            dragLane = laneIdx;
            Capture = true;
            if (dragEnvRef != null)
            {
                hoverEnvTime = dragEnvRef.TimeSec;
                hoverEnvGain = dragEnvRef.Gain;
                hoverEnvActive = true;
                hint.Point(this, new Rectangle(p.X - S(6), track.Y, S(12), track.Height), AudioEnvelopeMath.FormatTooltip(hoverEnvTime, hoverEnvGain), true);
            }
            Invalidate();
        }

        void UpdateActiveDrag(Point p)
        {
            if (dragLane < 0 || dragLane >= LayerCount || dragLane >= laneRects.Count) return;
            var layer = timeline.Audio.Layers[dragLane];
            var r = laneRects[dragLane];

            if (dragMode == DragMode.EnvelopePoint && dragEnvRef != null && durationSec > 0)
            {
                float pad = Math.Max(2f, 2f * s);
                double t = AudioEnvelopeMath.XToTime(p.X, durationSec, r.Track);
                double g = AudioEnvelopeMath.YToGain(p.Y, r.Track, pad, softSnap: true);
                dragEnvRef.TimeSec = Math.Max(0, Math.Min(durationSec, t));
                dragEnvRef.Gain = g;
                layer.Envelope.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
                hoverEnvTime = dragEnvRef.TimeSec;
                hoverEnvGain = dragEnvRef.Gain;
                hint.Point(this, new Rectangle(Math.Max(r.Track.X, Math.Min(r.Track.Right, p.X)) - S(6), r.Track.Y, S(12), r.Track.Height),
                    AudioEnvelopeMath.FormatTooltip(hoverEnvTime, hoverEnvGain), true);
                AudioChanged?.Invoke();
                Invalidate();
            }
            else if (dragMode == DragMode.GainBadge)
            {
                double delta = ((p.X - dragStartX) - (p.Y - dragStartY)) / (double)Math.Max(60, S(90));
                double g = EditAudio.ClampGain(dragStartVal + delta);
                if (Math.Abs(g - EditAudio.DefaultGain) <= 0.04) g = EditAudio.DefaultGain;
                if (timeline.Audio.SetGain(layer.Id, g))
                {
                    AudioChanged?.Invoke();
                    Invalidate();
                }
            }
            else if (dragMode == DragMode.ExternalOffset && durationSec > 0 && r.Track.Width > 10)
            {
                double dt = (p.X - dragStartX) / (double)r.Track.Width * durationSec;
                double next = Math.Max(0, Math.Min(Math.Max(0, durationSec - 0.1), dragStartVal + dt));
                if (timeline.Audio.SetOffset(layer.Id, next))
                {
                    hint.Point(this, new Rectangle(Math.Max(r.Track.X, Math.Min(r.Track.Right, p.X)) - S(6), r.Track.Y, S(12), r.Track.Height),
                        "Offset " + BottomBar.Time(next), true);
                    AudioChanged?.Invoke();
                    Invalidate();
                }
            }
        }

        void CancelActiveDrag(bool commit)
        {
            if (dragMode == DragMode.None) return;
            dragMode = DragMode.None;
            dragLane = -1;
            dragEnvRef = null;
            Capture = false;
            hint.Cancel();
            if (commit)
            {
                if (history.End()) AudioChanged?.Invoke();
            }
            else
            {
                history.End();
            }
        }

        // Test helpers for direct lane envelope interaction without touching real UI/AppData
        internal Rectangle GetLaneTrackRectForTest(int laneIndex)
        {
            ComputeLayout();
            return laneIndex >= 0 && laneIndex < laneRects.Count ? laneRects[laneIndex].Track : Rectangle.Empty;
        }

        internal void SimulateEnvelopeAddAndDragForTest(Point downPt, Point movePt)
        {
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, downPt.X, downPt.Y, 0));
            OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, movePt.X, movePt.Y, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, movePt.X, movePt.Y, 0));
        }

        internal void SimulateRightClickForTest(Point pt) =>
            OnMouseDown(new MouseEventArgs(MouseButtons.Right, 1, pt.X, pt.Y, 0));

        internal void SimulateResetClickForTest()
        {
            ComputeLayout();
            if (!resetBtnRect.IsEmpty) HandleClick("reset", -1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                sc.Dispose();
                chrome.Dispose();
                hint.Dispose();
                fTitle?.Dispose(); fBold?.Dispose(); fBody?.Dispose(); fSmall?.Dispose(); fGlyph?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
