using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Custom-drawn Dark/OLED export & video shrinker window: matches SettingsForm's card language, handles lossless
    // cut/merge, permanent crop/rotate, target MB / CRF compression, GPU probe/fallback and cancelable progress.
    sealed class EditExportForm : Form
    {
        public const int FormWidth = 600, FormHeight = 740, FooterHeight = 112;

        float s;
        readonly Settings st;
        readonly string sourcePath;
        readonly EditTimeline timeline;
        readonly EditAudio editAudio;
        readonly MediaInfo info;
        readonly double[] keyframes;
        readonly Func<Task<string>> ensureFfmpeg;
        readonly Func<string, CancellationToken, Task<MediaInfo>> probeTemp;
        readonly Func<string, double, Task<CropRect?>> detectBlackBars;
        readonly Func<string, bool> clipboardFileSink;
        readonly Action unloadOriginal;
        readonly Action<SafeReplaceResult, List<EditSegment>> onSaved;
        readonly Action onSaveFailedAfterUnload;
        readonly OriginalsVault originalsVault;
        readonly Func<EditRecipe> captureRecipe;
        readonly string replaceTargetPath;
        readonly string existingVaultEntryId;
        readonly CropRect? editCropRect;
        readonly VideoExporter exporter = new VideoExporter();
        Rectangle keepOrigRect;
        bool hoverKeepOrig;

        readonly Surface surface;
        readonly Panel footer;
        readonly FlatBtn btnExport, btnSave, btnCancel, btnExtra, btnClip, btnClipSize;
        PopupMenu clipSizeMenu;
        string copyTarget;                      // what "Copy file" puts on the clipboard
        readonly TextBox tbCustomMb, tbCropW, tbCropH, tbCropX, tbCropY;
        Font fTitle, fBody, fSmall, fBold, fInput;

        ExportMode mode = ExportMode.LosslessCopy;
        bool autoDefaultedMode;
        CropChoice cropChoice = CropChoice.None;
        CropRect? blackBarCrop;
        CropRect customCrop;
        int rotateDeg;
        ResolutionCap resCap;
        double targetMb = 25;
        bool customMbActive;
        int crf = 22;
        EncoderChoice encoder;
        bool copyClipboard, muteAudio;
        string exportFolder;
        readonly Size frame;                    // the picture ffmpeg filters see: stored size turned by the file's rotation
        string[] detectedGpu = new string[0];
        bool gpuProbed;

        bool busy, syncInputs, savedInPlace;
        double progressFrac = -1;
        string statusText = "Ready", errorText, lastOutputPath;
        CancellationTokenSource exportCts;

        public EditExportForm(
            float scale,
            Settings settings,
            string sourcePath,
            EditTimeline timeline,
            MediaInfo mediaInfo,
            double[] keyframes,
            CropRect? activeBlackBars,
            int currentRotation,
            Func<Task<string>> ensureFfmpeg,
            Func<string, double, Task<CropRect?>> detectBlackBars,
            Func<string, bool> clipboardFileSink,
            CropRect? initialEditCrop = null,
            Func<string, CancellationToken, Task<MediaInfo>> probeTemp = null,
            Action unloadOriginal = null,
            Action<SafeReplaceResult, List<EditSegment>> onSaved = null,
            Action onSaveFailedAfterUnload = null,
            EditAudio editAudio = null,
            OriginalsVault originalsVault = null,
            Func<EditRecipe> captureRecipe = null,
            string replaceTargetPath = null,
            string existingVaultEntryId = null)
        {
            s = scale;
            st = settings;
            this.sourcePath = sourcePath;
            this.timeline = timeline;
            this.editAudio = editAudio ?? timeline?.Audio;
            info = mediaInfo ?? new MediaInfo { Path = sourcePath };
            this.keyframes = keyframes ?? new double[0];
            blackBarCrop = activeBlackBars;
            editCropRect = initialEditCrop;
            this.ensureFfmpeg = ensureFfmpeg;
            this.probeTemp = probeTemp;
            this.detectBlackBars = detectBlackBars;
            this.clipboardFileSink = clipboardFileSink ?? VideoExporter.CopyFileToClipboard;
            this.unloadOriginal = unloadOriginal;
            this.onSaved = onSaved;
            this.onSaveFailedAfterUnload = onSaveFailedAfterUnload;
            this.originalsVault = originalsVault;
            this.captureRecipe = captureRecipe;
            this.replaceTargetPath = replaceTargetPath;
            this.existingVaultEntryId = existingVaultEntryId;

            rotateDeg = MediaProbe.NormalizeRotation(currentRotation);
            frame = EditCrop.FrameSize(info.Width, info.Height, info.SourceRotation);
            if (initialEditCrop.HasValue)
            {
                cropChoice = CropChoice.Custom;
                customCrop = EditCrop.ClampEven(initialEditCrop.Value, frame.Width, frame.Height);
            }
            else if (activeBlackBars.HasValue)
            {
                cropChoice = CropChoice.BlackBars;
                customCrop = activeBlackBars.Value;
            }
            else customCrop = new CropRect(Math.Max(2, frame.Width), Math.Max(2, frame.Height), 0, 0);
            resCap = ParseCap(st.ExportResCap);
            targetMb = Math.Max(1, st.ExportTargetMb);
            customMbActive = targetMb != 10 && targetMb != 25 && targetMb != 50;
            encoder = ParseEncoder(st.ExportEncoder);
            copyClipboard = st.ExportCopyFile;
            exportFolder = st.ExportFolder ?? "";
            if (!timeline.IsTrimmed && !initialEditCrop.HasValue && !activeBlackBars.HasValue && rotateDeg == 0 && (this.editAudio == null || !this.editAudio.HasCustomAudioEdits))
            {
                mode = ExportMode.TargetSize;   // opened directly to shrink when nothing is cut/cropped yet
                autoDefaultedMode = true;
            }

            Text = "Export and shrink";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(FormWidth), S(FormHeight));
            KeyPreview = true;

            BuildFonts();

            tbCustomMb = MakeInput(targetMb.ToString("0.#", CultureInfo.InvariantCulture));
            tbCropW = MakeInput(customCrop.W.ToString());
            tbCropH = MakeInput(customCrop.H.ToString());
            tbCropX = MakeInput(customCrop.X.ToString());
            tbCropY = MakeInput(customCrop.Y.ToString());
            tbCustomMb.TextChanged += (o, e) => { if (!syncInputs && double.TryParse(tbCustomMb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) { targetMb = Math.Min(4096, v); autoDefaultedMode = false; st.ExportTargetMb = (int)Math.Round(targetMb); UpdateSaveEnabled(); surface.Invalidate(); } };
            void SyncCropFromBoxes()
            {
                if (syncInputs) return;
                if (int.TryParse(tbCropW.Text, out int w) && int.TryParse(tbCropH.Text, out int h) &&
                    int.TryParse(tbCropX.Text, out int x) && int.TryParse(tbCropY.Text, out int y) && w > 2 && h > 2 && x >= 0 && y >= 0)
                {
                    customCrop = new CropRect(w, h, x, y);
                    UpdateSaveEnabled();
                    surface.Invalidate();
                }
            }
            tbCropW.TextChanged += (o, e) => SyncCropFromBoxes();
            tbCropH.TextChanged += (o, e) => SyncCropFromBoxes();
            tbCropX.TextChanged += (o, e) => SyncCropFromBoxes();
            tbCropY.TextChanged += (o, e) => SyncCropFromBoxes();

            surface = new Surface(this) { Dock = DockStyle.Fill };
            footer = new Panel { Dock = DockStyle.Bottom, Height = S(FooterHeight), BackColor = Theme.Bar };
            footer.Paint += PaintFooter;
            footer.MouseMove += FooterMouseMove;
            footer.MouseLeave += (o, e) => { if (hoverKeepOrig) { hoverKeepOrig = false; footer.Cursor = Cursors.Default; footer.Invalidate(); } };
            footer.MouseUp += FooterMouseUp;

            btnExport = new FlatBtn("Export", s, true) { Width = S(104), Height = S(32) };
            btnSave = new FlatBtn("Save", s, false) { Width = S(80), Height = S(32) };
            btnCancel = new FlatBtn("Close", s, false) { Width = S(76), Height = S(32) };
            btnExtra = new FlatBtn("Copy file", s, false) { Width = S(88), Height = S(32), Visible = false };
            btnClip = new FlatBtn("Copy clip", s, false) { Width = S(90), Height = S(32) };
            btnClipSize = new DropBtn(ClipMath.Label(st.ClipSizeMb), s) { Width = S(90), Height = S(32) };

            btnExport.Click += (o, e) => Log.Safe(StartExportAsync);
            btnSave.Click += (o, e) => Log.Safe(StartSaveAsync);
            btnCancel.Click += (o, e) => { if (busy) exportCts?.Cancel(); else Close(); };
            btnExtra.Click += (o, e) =>
            {
                if (!string.IsNullOrEmpty(copyTarget) && File.Exists(copyTarget) && clipboardFileSink(copyTarget))
                {
                    statusText = "Copied file to clipboard";
                    errorText = null;
                    footer.Invalidate();
                }
            };

            btnClip.Click += (o, e) => Log.Safe(StartCopyClipAsync);
            btnClipSize.Click += (o, e) => Log.Safe(OpenClipSizeMenu);

            footer.Controls.Add(btnClipSize);
            footer.Controls.Add(btnClip);
            footer.Controls.Add(btnExport);
            footer.Controls.Add(btnSave);
            footer.Controls.Add(btnCancel);
            footer.Controls.Add(btnExtra);
            footer.Resize += (o, e) => LayoutFooterButtons();
            surface.Controls.AddRange(new Control[] { tbCustomMb, tbCropW, tbCropH, tbCropX, tbCropY });
            Controls.Add(surface);
            Controls.Add(footer);
            LayoutFooterButtons();
            SyncInputs();
            UpdateSaveEnabled();
        }

        int S(float v) => (int)Math.Round(v * s);
        public float ScaleForTest => s;

        void BuildFonts()
        {
            var oTitle = fTitle; var oBody = fBody; var oSmall = fSmall; var oBold = fBold; var oInput = fInput;
            fTitle = Theme.UiSemi(12f, s);
            fBody = Theme.Ui(9.5f, s);
            fSmall = Theme.Ui(8.5f, s);
            fBold = Theme.UiSemi(9.25f, s);
            fInput = Theme.UiSemi(9.25f, s);
            if (tbCustomMb != null)
            {
                tbCustomMb.Font = fInput;
                tbCropW.Font = fInput;
                tbCropH.Font = fInput;
                tbCropX.Font = fInput;
                tbCropY.Font = fInput;
            }
            oTitle?.Dispose(); oBody?.Dispose(); oSmall?.Dispose(); oBold?.Dispose(); oInput?.Dispose();
        }

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            footer.Height = S(FooterHeight);
            btnExport.SetScale(s); btnExport.Size = new Size(S(104), S(32));
            btnSave.SetScale(s); btnSave.Size = new Size(S(80), S(32));
            btnCancel.SetScale(s); btnCancel.Size = new Size(S(76), S(32));
            btnExtra.SetScale(s); btnExtra.Size = new Size(S(88), S(32));
            btnClip.SetScale(s); btnClip.Size = new Size(S(90), S(32));
            btnClipSize.SetScale(s); btnClipSize.Size = new Size(S(90), S(32));
            clipSizeMenu?.CloseMenu();
            surface.SetScale(s);
            ClientSize = new Size(S(FormWidth), S(FormHeight));
            LayoutFooterButtons();
            surface.RelayoutAfterScale();
            footer.Invalidate();
        }

        public ExportMode Mode { get => mode; set { mode = value; autoDefaultedMode = false; UpdateSaveEnabled(); surface.Invalidate(); } }
        public void SetModeForTest(ExportMode m) { mode = m; autoDefaultedMode = false; SyncInputs(); UpdateSaveEnabled(); surface.Invalidate(); }
        public void SetDetectedGpuForTest(params string[] gpus) { detectedGpu = gpus ?? new string[0]; gpuProbed = true; surface.Invalidate(); }
        public IReadOnlyDictionary<string, Rectangle> Hits => surface.Hits;
        public bool Exported => lastOutputPath != null;          // a file was written (the editor then closes)
        public bool SavedInPlace => savedInPlace;
        public bool SaveEnabledForTest => btnSave.Enabled;
        public bool HasEdits =>
            (timeline != null && timeline.IsTrimmed)
            || ActiveCrop().HasValue
            || MediaProbe.NormalizeRotation(rotateDeg) != 0
            || resCap != ResolutionCap.Original
            || muteAudio
            || (editAudio != null && editAudio.HasCustomAudioEdits)
            || (mode != ExportMode.LosslessCopy && !autoDefaultedMode);
        public bool MuteAudio { get => muteAudio; set { muteAudio = value && info.HasAudio; UpdateSaveEnabled(); surface.Invalidate(); } }
        public void Press(string key) => surface.Press(key);

        void UpdateSaveEnabled()
        {
            if (btnSave == null) return;
            // after an in-place Save the parts no longer match the file, so there is nothing right to cut a clip from
            btnClip.Enabled = btnClipSize.Enabled = !busy && !savedInPlace && !string.IsNullOrEmpty(sourcePath);
            bool hasKept = timeline == null || timeline.Segments.Count == 0 || timeline.KeptCount > 0;
            btnSave.Enabled = !busy && !string.IsNullOrEmpty(sourcePath) && HasEdits && hasKept;
        }

        TextBox MakeInput(string text) => TextInputs.Enhance(new TextBox
        {
            Text = text,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.CardSoft,
            ForeColor = Theme.Text,
            Font = fInput,
            Visible = false,
            TextAlign = HorizontalAlignment.Left,
        });

        void LayoutFooterButtons()
        {
            int y = S(44), right = footer.Width - S(16);
            btnExport.Location = new Point(right - btnExport.Width, y);
            btnSave.Location = new Point(btnExport.Left - S(8) - btnSave.Width, y);
            btnClip.Location = new Point(btnSave.Left - S(8) - btnClip.Width, y);
            btnClipSize.Location = new Point(btnClip.Left - S(4) - btnClipSize.Width, y);
            btnCancel.Location = new Point(S(16), y);
            btnExtra.Location = new Point(btnCancel.Right + S(8), y);

            int toggleW = S(196), toggleH = S(22);
            keepOrigRect = new Rectangle(Math.Max(S(16), right - toggleW), S(82), toggleW, toggleH);
        }

        void FooterMouseMove(object sender, MouseEventArgs e)
        {
            bool hot = !busy && keepOrigRect.Contains(e.Location);
            if (hot != hoverKeepOrig)
            {
                hoverKeepOrig = hot;
                footer.Cursor = hot ? Cursors.Hand : Cursors.Default;
                footer.Invalidate();
            }
        }

        void FooterMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !busy && keepOrigRect.Contains(e.Location))
                ToggleKeepOriginal();
        }

        void ToggleKeepOriginal()
        {
            st.KeepOriginalOnSave = !st.KeepOriginalOnSave;
            st.Save();
            footer.Invalidate();
        }

        public bool KeepOriginalForTest => st.KeepOriginalOnSave;
        public void ToggleKeepOriginalForTest() => ToggleKeepOriginal();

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
                LayoutFooterButtons();
                surface.RelayoutAfterScale();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            await ProbeHardwareAsync();
        }

        async Task ProbeHardwareAsync()
        {
            if (gpuProbed || ensureFfmpeg == null) return;
            try
            {
                string exe = await ensureFfmpeg();
                if (IsDisposed) return;
                detectedGpu = await Task.Run(() => VideoExporter.ProbeGpuEncoders(exe));
                gpuProbed = true;
                if (!IsDisposed) surface.Invalidate();
            }
            catch { }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (busy) exportCts?.Cancel(); else Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) exportCts?.Cancel();
            clipSizeMenu?.CloseMenu();
            base.OnFormClosing(e);
        }

        CropRect? ActiveCrop() => cropChoice == CropChoice.BlackBars ? blackBarCrop : cropChoice == CropChoice.Custom ? (CropRect?)customCrop : null;

        public ExportRequest BuildRequest()
        {
            var kept = timeline?.Kept ?? new List<EditSegment>();
            var req = new ExportRequest
            {
                SourcePath = sourcePath,
                Mode = mode,
                Segments = kept,
                SourceDuration = timeline?.TotalDuration > 0 ? timeline.TotalDuration : info.Duration,
                SourceWidth = frame.Width,
                SourceHeight = frame.Height,
                HasAudio = info.HasVideo ? info.HasAudio : true,
                MuteAudio = muteAudio,
                Audio = editAudio,
                Crop = ActiveCrop(),
                RotateDegrees = rotateDeg,
                ResolutionCap = resCap,
                TargetMb = targetMb,
                Crf = crf,
                Encoder = encoder,
                TwoPass = true,
                CopyToClipboard = copyClipboard,
            };
            bool reenc = FfmpegArgs.RequiresReencode(req);
            string nameSource = !string.IsNullOrEmpty(replaceTargetPath) ? replaceTargetPath : sourcePath;
            string ext = OutputNamer.DefaultExtension(req.Mode, nameSource, reenc);
            req.OutputPath = OutputNamer.FreePath(nameSource, exportFolder, OutputNamer.Tag(req), ext);
            return req;
        }

        void SyncInputs()
        {
            syncInputs = true;
            tbCustomMb.Text = targetMb.ToString("0.#", CultureInfo.InvariantCulture);
            tbCropW.Text = customCrop.W.ToString();
            tbCropH.Text = customCrop.H.ToString();
            tbCropX.Text = customCrop.X.ToString();
            tbCropY.Text = customCrop.Y.ToString();
            syncInputs = false;
        }

        async void StartExportAsync()
        {
            if (busy) return;
            var req = BuildRequest();
            if (req.Segments.Count == 0 && timeline != null && timeline.Segments.Count > 0)
            {
                errorText = "No kept segments selected. Mark at least one segment to keep.";
                footer.Invalidate();
                return;
            }

            errorText = null;
            lastOutputPath = null;
            btnExtra.Visible = false;
            busy = true;
            progressFrac = 0;
            statusText = "Preparing ffmpeg...";
            btnExport.Enabled = false;
            btnSave.Enabled = false;
            btnClip.Enabled = btnClipSize.Enabled = false;
            btnCancel.Text = "Cancel";
            surface.Invalidate();
            footer.Invalidate();

            exportCts?.Dispose();
            exportCts = new CancellationTokenSource();
            var ct = exportCts.Token;

            try
            {
                string ffmpeg = await ensureFfmpeg();
                if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
                    throw new InvalidOperationException("ffmpeg isn't ready yet.");
                if (!gpuProbed)
                {
                    detectedGpu = await Task.Run(() => VideoExporter.ProbeGpuEncoders(ffmpeg), ct);
                    gpuProbed = true;
                }

                var result = await exporter.ExportAsync(ffmpeg, req, detectedGpu, p =>
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        progressFrac = p.Fraction;
                        string spd = double.IsNaN(p.Speed) ? "" : "  ·  " + p.Speed.ToString("0.0", CultureInfo.InvariantCulture) + "x";
                        string eta = FfmpegProgress.FormatEta(p.EtaSeconds);
                        if (eta.Length > 0) eta = "  ·  " + eta;
                        string pct = p.Fraction >= 0 && p.Fraction < 1 ? " " + (int)Math.Round(p.Fraction * 100) + "%" : "";
                        statusText = p.Phase + pct + spd + eta;
                        footer.Invalidate();
                    }));
                }, clipboardFileSink, ct);

                if (IsDisposed) return;
                if (result.Canceled)
                {
                    statusText = "Canceled";
                    progressFrac = -1;
                }
                else if (result.Ok)
                {
                    lastOutputPath = copyTarget = result.OutputPath;
                    string extra = result.CopiedToClipboard ? " · Copied to clipboard" : "";
                    if (result.UsedFallback) extra += " (used CPU x264 fallback)";
                    statusText = "Saved " + Path.GetFileName(result.OutputPath) + " (" + FfmpegProgress.FormatBytes(result.OutputBytes) + ")" + extra;
                    progressFrac = 1;
                    btnExtra.Visible = true;
                }
                else
                {
                    errorText = result.Error ?? "Export failed";
                    statusText = "Export failed";
                    progressFrac = -1;
                }
            }
            catch (OperationCanceledException) { statusText = "Canceled"; progressFrac = -1; }
            catch (Exception ex) { Log.Crash(ex); errorText = ex.Message; statusText = "Export failed"; progressFrac = -1; }
            finally
            {
                if (!IsDisposed)
                {
                    busy = false;
                    btnExport.Enabled = true;
                    UpdateSaveEnabled();
                    btnCancel.Text = "Close";
                    surface.Invalidate();
                    footer.Invalidate();
                }
            }
        }

        async void StartSaveAsync()
        {
            if (busy || !HasEdits) return;
            var req = BuildRequest();
            if (req.Segments.Count == 0 && timeline != null && timeline.Segments.Count > 0)
            {
                errorText = "No kept segments selected. Mark at least one segment to keep.";
                footer.Invalidate();
                return;
            }

            errorText = null;
            lastOutputPath = null;
            savedInPlace = false;
            btnExtra.Visible = false;
            busy = true;
            progressFrac = 0;
            statusText = "Preparing ffmpeg...";
            btnExport.Enabled = false;
            btnSave.Enabled = false;
            btnClip.Enabled = btnClipSize.Enabled = false;
            btnCancel.Text = "Cancel";
            surface.Invalidate();
            footer.Invalidate();

            exportCts?.Dispose();
            exportCts = new CancellationTokenSource();
            var ct = exportCts.Token;
            var keptSnapshot = req.Segments.Select(seg => seg.Clone()).ToList();

            try
            {
                string ffmpeg = await ensureFfmpeg();
                if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
                    throw new InvalidOperationException("ffmpeg isn't ready yet.");
                if (!gpuProbed)
                {
                    detectedGpu = await Task.Run(() => VideoExporter.ProbeGpuEncoders(ffmpeg), ct);
                    gpuProbed = true;
                }

                Action<ExportProgress> reportProgress = p =>
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        progressFrac = p.Fraction;
                        string spd = double.IsNaN(p.Speed) ? "" : "  ·  " + p.Speed.ToString("0.0", CultureInfo.InvariantCulture) + "x";
                        string eta = FfmpegProgress.FormatEta(p.EtaSeconds);
                        if (eta.Length > 0) eta = "  ·  " + eta;
                        string pct = p.Fraction >= 0 && p.Fraction < 1 ? " " + (int)Math.Round(p.Fraction * 100) + "%" : "";
                        statusText = p.Phase + pct + spd + eta;
                        footer.Invalidate();
                    }));
                };

                Action<string> reportStatus = msg =>
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        statusText = msg;
                        footer.Invalidate();
                    }));
                };

                string ffDir = Path.GetDirectoryName(ffmpeg);
                string ffprobe = string.IsNullOrEmpty(ffDir) ? null : Path.Combine(ffDir, "ffprobe.exe");

                // a lossless save is checked against the source keyframes; read them now if the editor didn't have them yet
                if (!FfmpegArgs.RequiresReencode(req))
                {
                    req.Keyframes = keyframes;
                    if (keyframes.Length == 0 && !string.IsNullOrEmpty(ffprobe) && File.Exists(ffprobe))
                    {
                        statusText = "Reading keyframes...";
                        footer.Invalidate();
                        req.Keyframes = await new MediaProber(() => Task.FromResult(ffprobe)).ProbeKeyframesAsync(sourcePath, ct);
                    }
                }

                Func<string, CancellationToken, Task<MediaInfo>> proberFn = probeTemp ?? (async (path, token) =>
                {
                    if (string.IsNullOrEmpty(ffprobe) || !File.Exists(ffprobe)) return null;
                    var p = new MediaProber(() => Task.FromResult(ffprobe));
                    return await p.ProbeInfoAsync(path, token);
                });

                EditRecipe recipe = null;
                try { recipe = captureRecipe?.Invoke(); } catch { }

                var result = await SafeReplace.ExecuteAsync(
                    req,
                    (tempReq, token) => exporter.ExportAsync(ffmpeg, tempReq, detectedGpu, reportProgress, null, token),
                    proberFn,
                    unloadOriginal,
                    Native.SendToRecycleBin,
                    File.Move,
                    clipboardFileSink,
                    reportStatus,
                    ct,
                    keepOriginalInVault: st.KeepOriginalOnSave,
                    originalsVault: originalsVault,
                    originalsMaxGb: st.OriginalsVaultMaxGb,
                    editRecipe: recipe,
                    replaceTargetPath: replaceTargetPath,
                    existingVaultEntryId: existingVaultEntryId);

                if (IsDisposed) return;
                if (result.Canceled)
                {
                    if (result.UnloadedOriginal) onSaveFailedAfterUnload?.Invoke();
                    statusText = "Canceled";
                    progressFrac = -1;
                }
                else if (result.Ok)
                {
                    lastOutputPath = copyTarget = result.FinalPath;
                    savedInPlace = true;
                    string extra = result.ExtensionChanged ? " as " + Path.GetFileName(result.FinalPath) : "";
                    if (result.CopiedToClipboard) extra += " · Copied to clipboard";
                    if (result.UsedFallback) extra += " (used CPU x264 fallback)";
                    if (!string.IsNullOrEmpty(result.BackupLeft)) extra += " · old copy kept as " + Path.GetFileName(result.BackupLeft);
                    statusText = (result.OriginalKept ? "Saved (original kept)" : "Saved") + extra;
                    progressFrac = 1;
                    btnExtra.Visible = true;
                    onSaved?.Invoke(result, keptSnapshot);
                }
                else
                {
                    if (result.UnloadedOriginal) onSaveFailedAfterUnload?.Invoke();
                    errorText = result.Error ?? "Save failed";
                    statusText = "Save failed";
                    progressFrac = -1;
                }
            }
            catch (OperationCanceledException) { statusText = "Canceled"; progressFrac = -1; }
            catch (Exception ex) { Log.Crash(ex); errorText = ex.Message; statusText = "Save failed"; progressFrac = -1; }
            finally
            {
                if (!IsDisposed)
                {
                    busy = false;
                    btnExport.Enabled = true;
                    UpdateSaveEnabled();
                    btnCancel.Text = "Close";
                    surface.Invalidate();
                    footer.Invalidate();
                }
            }
        }

        // ---------------------------------------------------------------- copy clip
        public List<PopupItem> ClipSizeItems()
        {
            var items = new List<PopupItem> { PopupItem.Header("Clip size") };
            foreach (int preset in ClipMath.Presets)
            {
                int mb = preset;
                items.Add(new PopupItem
                {
                    Text = ClipMath.Label(mb),
                    Detail = mb == ClipMath.Original ? "no limit" : null,
                    Selected = st.ClipSizeMb == mb,
                    Click = () => SetClipSize(mb),
                });
            }
            return items;
        }

        void SetClipSize(int mb)
        {
            st.ClipSizeMb = mb;
            st.Save();
            if (IsDisposed) return;
            btnClipSize.Text = ClipMath.Label(st.ClipSizeMb);
            btnClipSize.Invalidate();
        }

        void OpenClipSizeMenu()
        {
            if (busy || PopupMenu.ShouldSwallowTrigger(footer, "clipsize")) return;
            clipSizeMenu = new PopupMenu(s, ClipSizeItems(), 9, S(150)) { PreferAbove = true };
            clipSizeMenu.OpenAt(footer, btnClipSize.Bounds, "clipsize");
        }

        // the edit as Export would write it, aimed at an .mp4 under the picked size
        public ExportRequest BuildClipRequest(out ClipBudget budget)
        {
            budget = null;
            var req = BuildRequest();
            req.CopyToClipboard = false;
            req.ForClip = true;
            if (st.ClipSizeMb == ClipMath.Original)
            {
                if (req.Mode == ExportMode.TargetSize) req.Mode = ExportMode.LosslessCopy;
            }
            else
            {
                req.Mode = ExportMode.TargetSize;
                req.TargetMb = st.ClipSizeMb;
                budget = ClipMath.Budget(req.OutputDuration, st.ClipSizeMb, req.KeepsAudio, SourceKbps());
                if (budget.Ok)
                {
                    req.Budget = budget.Bitrate;
                    req.ResolutionCap = ClipMath.Tighter(req.ResolutionCap, budget.Cap);
                }
            }
            // H.264 needs even sides
            if (FfmpegArgs.RequiresReencode(req) && !req.Crop.HasValue && frame.Width > 2 && frame.Height > 2 && ((frame.Width | frame.Height) & 1) != 0)
                req.Crop = new CropRect(frame.Width & ~1, frame.Height & ~1, 0, 0);
            return req;
        }

        double SourceKbps() => info.SizeBytes > 0 && info.Duration > 0 ? info.SizeBytes * 8.0 / info.Duration / 1000.0 : 0;

        async void StartCopyClipAsync() => await CopyClipAsync();

        public async Task CopyClipAsync()
        {
            if (busy || savedInPlace) return;
            string outPath = null;
            bool keep = false;
            try
            {
                var req = BuildClipRequest(out ClipBudget budget);
                string refuse = req.Segments.Count == 0 && timeline != null && timeline.Segments.Count > 0
                    ? "No kept segments selected. Mark at least one segment to keep."
                    : budget?.Error;
                if (refuse != null)
                {
                    errorText = refuse;
                    progressFrac = -1;
                    footer.Invalidate();
                    return;
                }

                errorText = null;
                btnExtra.Visible = false;
                busy = true;
                progressFrac = 0;
                statusText = "Preparing ffmpeg...";
                btnExport.Enabled = false;
                btnSave.Enabled = false;
                btnClip.Enabled = btnClipSize.Enabled = false;
                btnCancel.Text = "Cancel";
                surface.Invalidate();
                footer.Invalidate();

                exportCts?.Dispose();
                exportCts = new CancellationTokenSource();
                var ct = exportCts.Token;

                string ffmpeg = await ensureFfmpeg();
                if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg))
                    throw new InvalidOperationException("ffmpeg isn't ready yet.");
                if (!gpuProbed)
                {
                    detectedGpu = await Task.Run(() => VideoExporter.ProbeGpuEncoders(ffmpeg), ct);
                    gpuProbed = true;
                }
                ct.ThrowIfCancellationRequested();

                ClipFiles.Cleanup(Paths.Clips, ClipFiles.ClipboardFiles(), DateTime.UtcNow);
                outPath = ClipFiles.Reserve(Paths.Clips, sourcePath);
                if (outPath == null) throw new IOException("Couldn't create the clip in the temp folder.");
                req.OutputPath = outPath;

                double shrink = 1;
                for (int attempt = 1; ; attempt++)
                {
                    var result = await exporter.ExportAsync(ffmpeg, req, detectedGpu, ReportProgress, null, ct);
                    if (IsDisposed) return;
                    if (result.Canceled || ct.IsCancellationRequested) { statusText = "Canceled"; progressFrac = -1; return; }
                    if (!result.Ok)
                    {
                        // some sources can't be copied into .mp4 as they are
                        if (attempt == 1 && !FfmpegArgs.RequiresReencode(req)) { req.Mode = ExportMode.Quality; req.Crf = 18; continue; }
                        ClipFailed(result.Error ?? "Export failed");
                        return;
                    }
                    if (budget != null && result.OutputBytes > budget.LimitBytes)
                    {
                        // came out over the limit: aim lower and let x264's two passes hit it
                        shrink *= budget.TargetBytes / (double)result.OutputBytes * 0.97;
                        budget = ClipMath.Budget(req.OutputDuration, st.ClipSizeMb, req.KeepsAudio, SourceKbps(), shrink);
                        if (attempt >= 3 || !budget.Ok)
                        {
                            ClipFailed("Couldn't get the clip under " + ClipMath.Label(st.ClipSizeMb) + ". Trim it shorter or pick a bigger size.");
                            return;
                        }
                        req.Budget = budget.Bitrate;
                        req.Encoder = EncoderChoice.X264;
                        continue;
                    }

                    keep = true;
                    progressFrac = 1;
                    if (clipboardFileSink(outPath)) statusText = "Copied to clipboard (" + ClipMath.SizeText(result.OutputBytes) + ")";
                    else
                    {
                        statusText = "Clip ready";
                        errorText = "The clipboard is busy. Press Copy file to try again.";
                        copyTarget = outPath;
                        btnExtra.Visible = true;
                    }
                    return;
                }
            }
            catch (OperationCanceledException) { statusText = "Canceled"; progressFrac = -1; }
            catch (Exception ex) { Log.Crash(ex); ClipFailed(ex.Message); }
            finally
            {
                if (!keep) ClipFiles.Delete(outPath);
                if (!IsDisposed && busy)
                {
                    busy = false;
                    btnExport.Enabled = true;
                    UpdateSaveEnabled();
                    btnCancel.Text = "Close";
                    surface.Invalidate();
                    footer.Invalidate();
                }
            }
        }

        void ClipFailed(string why)
        {
            errorText = why;
            statusText = "Clip not copied";
            progressFrac = -1;
        }

        void ReportProgress(ExportProgress p)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || !busy) return;
                    progressFrac = p.Fraction;
                    string spd = double.IsNaN(p.Speed) ? "" : "  ·  " + p.Speed.ToString("0.0", CultureInfo.InvariantCulture) + "x";
                    string eta = FfmpegProgress.FormatEta(p.EtaSeconds);
                    if (eta.Length > 0) eta = "  ·  " + eta;
                    string pct = p.Fraction >= 0 && p.Fraction < 1 ? " " + (int)Math.Round(p.Fraction * 100) + "%" : "";
                    statusText = p.Phase + pct + spd + eta;
                    footer.Invalidate();
                }));
            }
            catch (InvalidOperationException) { }      // the window went away mid-report
        }

        public VideoExporter ExporterForTest => exporter;
        public string StatusForTest => errorText ?? statusText;
        public Rectangle[] FooterButtonsForTest => new[] { btnCancel.Bounds, btnExtra.Bounds, btnClipSize.Bounds, btnClip.Bounds, btnSave.Bounds, btnExport.Bounds };

        async void PickBlackBarsAsync()
        {
            cropChoice = CropChoice.BlackBars;
            if (!blackBarCrop.HasValue && detectBlackBars != null && !string.IsNullOrEmpty(sourcePath))
            {
                statusText = "Detecting black bars...";
                footer.Invalidate();
                try
                {
                    blackBarCrop = await detectBlackBars(sourcePath, timeline?.TotalDuration ?? info.Duration);
                    statusText = blackBarCrop.HasValue ? "Detected crop " + blackBarCrop.Value.ToMpv() : "No black bars found";
                }
                catch { statusText = "Couldn't detect black bars"; }
                footer.Invalidate();
            }
            UpdateSaveEnabled();
            surface.Invalidate();
        }

        void PaintFooter(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bar);
            using (var p = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border))
                g.DrawLine(p, 0, 0, footer.Width, 0);

            var barRect = new RectangleF(S(16), S(9), footer.Width - S(32), S(4));
            Theme.Fill(g, barRect, Theme.Track, S(2));
            if (progressFrac > 0)
                Theme.Fill(g, new RectangleF(barRect.X, barRect.Y, (float)(barRect.Width * Math.Min(1, progressFrac)), barRect.Height), Theme.Accent, S(2));

            string msg = errorText ?? statusText;
            Color col = errorText != null ? Theme.Red : progressFrac >= 1 ? Theme.Accent : Theme.Sub;
            TextRenderer.DrawText(g, msg, fSmall, new Rectangle(S(16), S(17), Math.Max(S(60), footer.Width - S(32)), S(24)), col, Ux.L);

            if (keepOrigRect.Width > 0 && keepOrigRect.Height > 0)
            {
                var pill = new RectangleF(keepOrigRect.X, keepOrigRect.Y + S(2), S(34), S(18));
                Blend.Surface.DrawTogglePill(g, pill, st.KeepOriginalOnSave ? 1f : 0f, hoverKeepOrig && !busy ? 1f : 0f, 0f, 0f, !busy, s);
                Color lblCol = busy ? Theme.Dim : (st.KeepOriginalOnSave || hoverKeepOrig ? Theme.Text : Theme.Sub);
                TextRenderer.DrawText(g, "Keep original for undo", fSmall,
                    new Rectangle(keepOrigRect.X + S(42), keepOrigRect.Y, Math.Max(S(40), keepOrigRect.Width - S(42)), keepOrigRect.Height),
                    lblCol, Ux.L);
            }
        }

        static ResolutionCap ParseCap(int c) => c == 1080 ? ResolutionCap.P1080 : c == 720 ? ResolutionCap.P720 : c == 480 ? ResolutionCap.P480 : ResolutionCap.Original;
        static EncoderChoice ParseEncoder(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "nvenc": return EncoderChoice.Nvenc;
                case "qsv": return EncoderChoice.Qsv;
                case "amf": return EncoderChoice.Amf;
                case "x264": return EncoderChoice.X264;
                default: return EncoderChoice.Auto;
            }
        }
        static string EncoderKey(EncoderChoice c) => c == EncoderChoice.Nvenc ? "nvenc" : c == EncoderChoice.Qsv ? "qsv" : c == EncoderChoice.Amf ? "amf" : c == EncoderChoice.X264 ? "x264" : "auto";

        // a FlatBtn with a small chevron: opens the dark popup instead of a native combo box
        sealed class DropBtn : FlatBtn
        {
            public DropBtn(string text, float scale) : base(text, scale, false) { }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float x = Width - S(12), y = Height / 2f, d = S(3);
                using (var p = new Pen(Enabled ? Theme.Sub : Theme.Dim, Math.Max(1f, 1.3f * s)))
                    g.DrawLines(p, new[] { new PointF(x - d, y - d / 2), new PointF(x, y + d / 2), new PointF(x + d, y - d / 2) });
            }
        }

        // ---------------------------------------------------------------- custom-drawn card list surface
        sealed class Surface : Control
        {
            readonly EditExportForm f;
            float s;
            readonly SmoothScroller sc;
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
            string hover;
            int contentH;

            public Surface(EditExportForm owner)
            {
                f = owner; s = owner.s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                sc = new SmoothScroller(this, () => contentH - Height) { S = v => S(v) };
            }

            int S(float v) => (int)Math.Round(v * s);
            public void SetScale(float newScale) { s = newScale; }
            public void RelayoutAfterScale() { PaintLayout(null); sc.Fit(); Invalidate(); }
            public IReadOnlyDictionary<string, Rectangle> Hits { get { PaintLayout(null); return hits; } }

            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(48)); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover != null) { hover = null; Invalidate(); } }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (sc.MouseDown(e)) return; }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (sc.MouseMove(e)) return;
                string h = hits.FirstOrDefault(kv => kv.Value.Contains(e.Location)).Key;
                if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (sc.MouseUp(e)) return;
                if (e.Button == MouseButtons.Left && hits.FirstOrDefault(kv => kv.Value.Contains(e.Location)).Key is string h) Press(h);
            }

            public void Press(string key)
            {
                if (f.busy) return;
                switch (key)
                {
                    case "mode:copy": f.mode = ExportMode.LosslessCopy; f.autoDefaultedMode = false; break;
                    case "mode:size": f.mode = ExportMode.TargetSize; f.autoDefaultedMode = false; break;
                    case "mode:crf": f.mode = ExportMode.Quality; f.autoDefaultedMode = false; break;
                    case "crop:none": f.cropChoice = CropChoice.None; break;
                    case "crop:bars": f.PickBlackBarsAsync(); return;
                    case "crop:custom": f.cropChoice = CropChoice.Custom; break;
                    case "rot:0": f.rotateDeg = 0; break;
                    case "rot:90": f.rotateDeg = 90; break;
                    case "rot:180": f.rotateDeg = 180; break;
                    case "rot:270": f.rotateDeg = 270; break;
                    case "cap:0": f.resCap = ResolutionCap.Original; f.st.ExportResCap = 0; break;
                    case "cap:1080": f.resCap = ResolutionCap.P1080; f.st.ExportResCap = 1080; break;
                    case "cap:720": f.resCap = ResolutionCap.P720; f.st.ExportResCap = 720; break;
                    case "cap:480": f.resCap = ResolutionCap.P480; f.st.ExportResCap = 480; break;
                    case "mb:10": f.targetMb = 10; f.customMbActive = false; f.autoDefaultedMode = false; f.st.ExportTargetMb = 10; f.SyncInputs(); break;
                    case "mb:25": f.targetMb = 25; f.customMbActive = false; f.autoDefaultedMode = false; f.st.ExportTargetMb = 25; f.SyncInputs(); break;
                    case "mb:50": f.targetMb = 50; f.customMbActive = false; f.autoDefaultedMode = false; f.st.ExportTargetMb = 50; f.SyncInputs(); break;
                    case "mb:custom": f.customMbActive = true; f.autoDefaultedMode = false; f.UpdateSaveEnabled(); Invalidate(); f.tbCustomMb.Focus(); return;
                    case "crf:18": f.crf = 18; f.autoDefaultedMode = false; break;
                    case "crf:22": f.crf = 22; f.autoDefaultedMode = false; break;
                    case "crf:26": f.crf = 26; f.autoDefaultedMode = false; break;
                    case "enc:auto": f.encoder = EncoderChoice.Auto; f.st.ExportEncoder = "auto"; break;
                    case "enc:nvenc": f.encoder = EncoderChoice.Nvenc; f.st.ExportEncoder = "nvenc"; break;
                    case "enc:qsv": f.encoder = EncoderChoice.Qsv; f.st.ExportEncoder = "qsv"; break;
                    case "enc:amf": f.encoder = EncoderChoice.Amf; f.st.ExportEncoder = "amf"; break;
                    case "enc:x264": f.encoder = EncoderChoice.X264; f.st.ExportEncoder = "x264"; break;
                    case "copyclip": f.copyClipboard = !f.copyClipboard; f.st.ExportCopyFile = f.copyClipboard; break;
                    case "mute": if (f.info.HasAudio) f.muteAudio = !f.muteAudio; break;
                    case "folder":
                        if (FolderPicker.Pick(f, "Choose export folder", f.exportFolder) is string picked) { f.exportFolder = picked; f.st.ExportFolder = picked; }
                        break;
                    case "folderreset": f.exportFolder = ""; f.st.ExportFolder = ""; break;
                }
                f.st.Save();
                f.UpdateSaveEnabled();
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(Theme.Bg);
                PaintLayout(e.Graphics);
                sc.DrawBar(e.Graphics);
            }

            void PaintLayout(Graphics g)
            {
                hits.Clear();
                var req = f.BuildRequest();
                bool reencode = FfmpegArgs.RequiresReencode(req);
                int pad = S(16), w = Width - pad * 2 - S(8);
                int y = S(14) - sc.Value;

                f.tbCustomMb.Visible = false;
                f.tbCropW.Visible = f.tbCropH.Visible = f.tbCropX.Visible = f.tbCropY.Visible = false;

                // Card 1: Clip summary
                var kept = req.Segments;
                string segText = f.timeline.IsTrimmed
                    ? (kept.Count + (kept.Count == 1 ? " part · " : " parts merged · ") + BottomBar.Time(req.OutputDuration))
                    : ("Full video · " + BottomBar.Time(req.OutputDuration));
                var editCropLocal = f.editCropRect;
                var customCropLocal = f.customCrop;
                string cropNote = editCropLocal.HasValue ? " · Permanent crop " + customCropLocal.W + "x" + customCropLocal.H : "";
                string streamText = (f.info.Width > 0 ? f.info.Width + "x" + f.info.Height + " · " : "") +
                    (!string.IsNullOrEmpty(f.info.VideoCodec) ? f.info.VideoCodec : "video") +
                    (f.info.HasAudio ? " · " + (f.info.AudioCodec ?? "audio") : " · no audio") +
                    (f.info.SizeBytes > 0 ? " · " + FfmpegProgress.FormatBytes(f.info.SizeBytes) : "") + cropNote;

                string kfWarn = null;
                if (!reencode && kept.Count > 0 && f.keyframes.Length > 0 && kept[0].Start > 0.05)
                {
                    var d = EditTimeline.PrecedingKeyframeDelta(kept[0].Start, f.keyframes);
                    if (d.HasValue && d.Value > 0.35)
                        kfWarn = "Start is " + d.Value.ToString("0.0", CultureInfo.InvariantCulture) + "s past a keyframe (copy cuts from nearest keyframe).";
                }
                string audioNote = req.HasCustomAudio ? f.editAudio.SummaryText(kept) : null;
                int extraLines = (kfWarn != null ? 1 : 0) + (audioNote != null ? 1 : 0);
                int c1H = S(62 + extraLines * 20);
                Card(g, pad, y, w, c1H, () =>
                {
                    if (g == null) return;
                    TextRenderer.DrawText(g, Path.GetFileName(f.sourcePath ?? "Video"), f.fTitle, new Rectangle(pad + S(14), y + S(9), w - S(28), S(22)), Theme.Text, Ux.L);
                    TextRenderer.DrawText(g, segText + "   |   " + streamText, f.fSmall, new Rectangle(pad + S(14), y + S(33), w - S(28), S(20)), Theme.Sub, Ux.L);
                    int ny = y + S(54);
                    if (audioNote != null)
                    {
                        TextRenderer.DrawText(g, audioNote, f.fSmall, new Rectangle(pad + S(14), ny, w - S(28), S(20)), Theme.Accent, Ux.L);
                        ny += S(20);
                    }
                    if (kfWarn != null) TextRenderer.DrawText(g, kfWarn, f.fSmall, new Rectangle(pad + S(14), ny, w - S(28), S(20)), Theme.Accent, Ux.L);
                });
                y += c1H + S(8);

                // Card 2: What to do
                int c2H = S(90);
                Card(g, pad, y, w, c2H, () =>
                {
                    Title(g, pad, y, "Export mode", reencode ? "Re-encode" : "Lossless");
                    SegmentsRow(g, pad + S(14), y + S(33), w - S(28), new[]
                    {
                        ("mode:copy", "Lossless Cut", f.mode == ExportMode.LosslessCopy),
                        ("mode:size", "Shrink Size", f.mode == ExportMode.TargetSize),
                        ("mode:crf", "Quality", f.mode == ExportMode.Quality),
                    });
                    string note = f.mode == ExportMode.LosslessCopy
                        ? (reencode ? "Crop or resize is on, so frames will re-encode cleanly." : f.muteAudio ? "Fast stream copy with zero quality loss, without the audio." : req.HasCustomAudio ? "Fast video copy with custom audio levels re-encoded to AAC." : "Fast stream copy with zero quality loss (rotation uses metadata).")
                        : f.mode == ExportMode.TargetSize ? "Two-pass CPU or VBR GPU compression sized to fit your MB target."
                        : "Balanced H.264 quality encode without a hard MB limit.";
                    if (g != null) TextRenderer.DrawText(g, note, f.fSmall, new Rectangle(pad + S(14), y + S(66), w - S(28), S(20)), Theme.Dim, Ux.L);
                });
                y += c2H + S(8);

                // Card 3: Crop & rotate
                bool showCustomCrop = f.cropChoice == CropChoice.Custom;
                int c3H = S(showCustomCrop ? 142 : 106);
                Card(g, pad, y, w, c3H, () =>
                {
                    var editCropVal = f.editCropRect;
                string cropTag = f.ActiveCrop() is CropRect cr
                    ? (f.cropChoice == CropChoice.Custom && editCropVal.HasValue ? "Permanent crop " + cr.W + "x" + cr.H : cr.ToMpv())
                    : f.rotateDeg != 0 ? (reencode ? "Pixel rotate" : "Lossless rotate") : "Off";
                    Title(g, pad, y, "Crop and rotate", cropTag);
                    SegmentsRow(g, pad + S(14), y + S(32), w - S(28), new[]
                    {
                        ("crop:none", "No crop", f.cropChoice == CropChoice.None),
                        ("crop:bars", "Black bars", f.cropChoice == CropChoice.BlackBars),
                        ("crop:custom", "Custom crop", f.cropChoice == CropChoice.Custom),
                    });
                    SegmentsRow(g, pad + S(14), y + S(68), w - S(28), new[]
                    {
                        ("rot:0", "0°", f.rotateDeg == 0),
                        ("rot:90", "90°", f.rotateDeg == 90),
                        ("rot:180", "180°", f.rotateDeg == 180),
                        ("rot:270", "270°", f.rotateDeg == 270),
                    });
                    if (showCustomCrop)
                    {
                        int iy = y + S(104), ix = pad + S(14), bw = (w - S(28) - S(24)) / 4;
                        InputField(g, f.tbCropW, ix, iy, bw, "W");
                        InputField(g, f.tbCropH, ix + bw + S(8), iy, bw, "H");
                        InputField(g, f.tbCropX, ix + (bw + S(8)) * 2, iy, bw, "X");
                        InputField(g, f.tbCropY, ix + (bw + S(8)) * 3, iy, bw, "Y");
                    }
                });
                y += c3H + S(8);

                // Card 4: Compression / size / encoder (shown whenever re-encoding)
                if (reencode)
                {
                    var br = f.mode == ExportMode.TargetSize ? BitrateMath.Calculate(req.OutputDuration, f.targetMb, req.HasAudio) : null;
                    bool hasWarn = br?.Warning != null;
                    int rows = (f.mode == ExportMode.TargetSize ? 3 : f.mode == ExportMode.Quality ? 2 : 1) + 1;
                    int c4H = S(32 + rows * 36 + (hasWarn ? 32 : 8));
                    string gpuSummary = f.detectedGpu.Length > 0 ? string.Join(", ", f.detectedGpu.Select(VideoExporter.EncoderLabel)) + " ready" : "CPU x264";
                    Card(g, pad, y, w, c4H, () =>
                    {
                        Title(g, pad, y, f.mode == ExportMode.TargetSize ? "Shrink target and encoder" : "Encoding options", gpuSummary);
                        int ry = y + S(32);
                        SegmentsRow(g, pad + S(14), ry, w - S(28), new[]
                        {
                            ("cap:0", "Original res", f.resCap == ResolutionCap.Original),
                            ("cap:1080", "1080p", f.resCap == ResolutionCap.P1080),
                            ("cap:720", "720p", f.resCap == ResolutionCap.P720),
                            ("cap:480", "480p", f.resCap == ResolutionCap.P480),
                        });
                        ry += S(36);
                        if (f.mode == ExportMode.TargetSize)
                        {
                            int segW = w - S(28) - S(90);
                            SegmentsRow(g, pad + S(14), ry, segW, new[]
                            {
                                ("mb:10", "10 MB", !f.customMbActive && (int)f.targetMb == 10),
                                ("mb:25", "25 MB", !f.customMbActive && (int)f.targetMb == 25),
                                ("mb:50", "50 MB", !f.customMbActive && (int)f.targetMb == 50),
                                ("mb:custom", "Custom", f.customMbActive),
                            });
                            InputField(g, f.tbCustomMb, pad + S(14) + segW + S(8), ry, S(82), "MB");
                            ry += S(36);
                            if (g != null)
                            {
                                string budget = "~" + br.VideoKbps + " kbps video" + (br.AudioKbps > 0 ? " + " + br.AudioKbps + " kbps audio" : f.muteAudio ? ", no audio, so it all goes to the picture" : "");
                                TextRenderer.DrawText(g, br.Warning ?? budget, f.fSmall, new Rectangle(pad + S(14), ry, w - S(28), S(24)),
                                    br.IsTooSmall ? Theme.Red : br.IsTight ? Theme.Accent : Theme.Sub, Ux.L);
                            }
                            ry += S(hasWarn ? 30 : 24);
                        }
                        else if (f.mode == ExportMode.Quality)
                        {
                            SegmentsRow(g, pad + S(14), ry, w - S(28), new[]
                            {
                                ("crf:18", "High (18)", f.crf == 18),
                                ("crf:22", "Balanced (22)", f.crf == 22),
                                ("crf:26", "Compact (26)", f.crf == 26),
                            });
                            ry += S(36);
                        }
                        SegmentsRow(g, pad + S(14), ry, w - S(28), new[]
                        {
                            ("enc:auto", "Auto", f.encoder == EncoderChoice.Auto),
                            ("enc:nvenc", "NVENC", f.encoder == EncoderChoice.Nvenc),
                            ("enc:qsv", "QSV", f.encoder == EncoderChoice.Qsv),
                            ("enc:amf", "AMF", f.encoder == EncoderChoice.Amf),
                            ("enc:x264", "CPU x264", f.encoder == EncoderChoice.X264),
                        });
                    });
                    y += c4H + S(8);
                }

                // Card 5: Output path, Remove the audio and Clipboard toggles
                int c5H = S(132);
                Card(g, pad, y, w, c5H, () =>
                {
                    Title(g, pad, y, "Output", string.IsNullOrEmpty(f.exportFolder) ? "Same folder" : Path.GetFileName(f.exportFolder));
                    int bw = S(102);
                    var rPick = new Rectangle(pad + S(14), y + S(32), bw, S(28));
                    hits["folder"] = rPick;
                    DrawBtn(g, "folder", rPick, "Folder...");
                    if (!string.IsNullOrEmpty(f.exportFolder))
                    {
                        var rReset = new Rectangle(rPick.Right + S(6), y + S(32), S(64), S(28));
                        hits["folderreset"] = rReset;
                        DrawBtn(g, "folderreset", rReset, "Source");
                    }
                    int nameX = pad + S(14) + bw + S(string.IsNullOrEmpty(f.exportFolder) ? 10 : 76);
                    if (g != null) TextRenderer.DrawText(g, Path.GetFileName(req.OutputPath), f.fBody, new Rectangle(nameX, y + S(32), pad + w - S(14) - nameX, S(28)), Theme.Text, Ux.L);

                    Switch(g, "mute", new Rectangle(pad + S(14), y + S(66), w - S(28), S(26)), f.muteAudio,
                        f.info.HasAudio ? "Remove the audio (mute the export)" : "This video has no audio", f.info.HasAudio);
                    Switch(g, "copyclip", new Rectangle(pad + S(14), y + S(98), w - S(28), S(26)), f.copyClipboard, "Copy exported file to clipboard when done", true);
                });
                y += c5H + S(10);
                contentH = y + sc.Value;
            }

            void Switch(Graphics g, string key, Rectangle r, bool on, string text, bool enabled)
            {
                if (enabled) hits[key] = r;
                if (g == null) return;
                var pill = new RectangleF(r.X, r.Y + S(3), S(38), S(20));
                if (on) Theme.Fill(g, pill, Theme.Accent, pill.Height / 2);
                else Theme.Stroke(g, pill, enabled ? Theme.Sub : Theme.Dim, pill.Height / 2, Math.Max(1, s));
                float d = on ? S(14) : S(12);
                float kx = on ? pill.Right - S(3) - d : pill.X + S(4);
                using (var b = new SolidBrush(on ? Theme.Ink : enabled ? Theme.Sub : Theme.Dim)) g.FillEllipse(b, kx, pill.Y + (pill.Height - d) / 2, d, d);
                TextRenderer.DrawText(g, text, f.fBody, new Rectangle(r.X + S(48), r.Y, r.Width - S(48), r.Height), enabled ? Theme.Text : Theme.Dim, Ux.L);
            }

            void Card(Graphics g, int x, int y, int w, int h, Action body)
            {
                if (g != null)
                {
                    var r = new RectangleF(x, y, w, h);
                    Blend.Surface.DrawElevatedCard(g, r, S(10), s);
                    if (Theme.Hairline != Color.Empty) Theme.Stroke(g, r, Theme.Hairline, S(10), Math.Max(1, s));
                }
                body();
            }

            void Title(Graphics g, int x, int y, string left, string right)
            {
                if (g == null) return;
                TextRenderer.DrawText(g, left, f.fBold, new Rectangle(x + S(14), y + S(9), S(240), S(20)), Theme.Text, Ux.L);
                if (!string.IsNullOrEmpty(right))
                    TextRenderer.DrawText(g, right, f.fSmall, new Rectangle(x + S(200), y + S(9), Width - x * 2 - S(222), S(20)), Theme.Accent, Ux.R);
            }

            void SegmentsRow(Graphics g, int x, int y, int width, (string key, string label, bool selected)[] opts)
            {
                int gap = S(6), each = (width - gap * (opts.Length - 1)) / opts.Length;
                for (int i = 0; i < opts.Length; i++)
                {
                    var o = opts[i];
                    var r = new Rectangle(x + i * (each + gap), y, each, S(30));
                    hits[o.key] = r;
                    if (g == null) continue;
                    bool hot = hover == o.key;
                    Color bg = o.selected ? Theme.AccentSoft : hot ? Theme.CardHi : Theme.CardSoft;
                    Theme.Fill(g, r, bg, S(7));
                    if (o.selected) Theme.Stroke(g, r, Theme.Accent, S(7), Math.Max(1, s));
                    else if (Theme.Hairline != Color.Empty) Theme.Stroke(g, r, Theme.Hairline, S(7), Math.Max(1, s));
                    TextRenderer.DrawText(g, o.label, o.selected ? f.fBold : f.fBody, r, o.selected ? Theme.Accent : Theme.Text, Ux.C);
                }
            }

            void InputField(Graphics g, TextBox tb, int x, int y, int width, string tag)
            {
                var r = new Rectangle(x, y, width, S(30));
                if (g != null)
                {
                    var sr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
                    Blend.Surface.DrawRecessedField(g, r, S(7), s);
                    Theme.Stroke(g, sr, Theme.Border, S(7), Math.Max(1, s));
                    float ft = TextInputs.FocusAmount(tb);
                    if (ft > 0.01f) Theme.DrawFocusRing(g, sr, S(7), ft, s);
                    TextRenderer.DrawText(g, tag, f.fSmall, new Rectangle(r.Right - S(28), r.Y, S(22), r.Height), Theme.Dim, Ux.R);
                }
                int tx = r.X + S(10), ty = r.Y + S(7), tw = Math.Max(S(24), r.Width - S(38));
                if (tb.Bounds != new Rectangle(tx, ty, tw, S(18))) tb.Bounds = new Rectangle(tx, ty, tw, S(18));
                tb.BackColor = Theme.CardSoft;
                tb.ForeColor = Theme.Text;
                if (!tb.Visible) tb.Visible = true;
            }

            void DrawBtn(Graphics g, string key, Rectangle r, string text)
            {
                if (g == null) return;
                bool hot = hover == key;
                Blend.Surface.DrawElevatedCard(g, r, S(7), s, hot ? 1f : 0f);
                if (Theme.Hairline != Color.Empty) Theme.Stroke(g, r, Theme.Hairline, S(7), Math.Max(1, s));
                TextRenderer.DrawText(g, text, f.fBody, r, Theme.Text, Ux.C);
            }

            protected override void Dispose(bool disposing) { if (disposing) sc.Dispose(); base.Dispose(disposing); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { exportCts?.Dispose(); fTitle?.Dispose(); fBody?.Dispose(); fSmall?.Dispose(); fBold?.Dispose(); fInput?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
