using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // The popups: Audio, Subtitles (with Style and Font pages), Speed, Anime4K, Copy, More, Pin.
    sealed partial class MainForm
    {
        public static readonly double[] Speeds = { 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3 };

        // swaps the rows of the open popup: (rows, keep the scroll position)
        public delegate void PageTurn(List<PopupItem> rows, bool keepScroll = false);

        void OpenMenu(string trigger, Rectangle anchor, Func<PageTurn, List<PopupItem>> page, int width)
        {
            if (PopupMenu.ShouldSwallowTrigger(bar, trigger)) return;
            var screen = bar.RectangleToScreen(anchor);
            int room = screen.Top - Screen.FromRectangle(screen).WorkingArea.Top - S(16);
            int rows = Math.Max(6, Math.Min(15, room / S(28)));
            PopupMenu menu = null;
            PageTurn turn = (items, keep) => menu.SetItems(items, keep);
            menu = new PopupMenu(s, page(turn), rows, S(width)) { PreferAbove = true };
            menu.OpenAt(bar, anchor, trigger);
        }

        void OpenSubtitleMenuFromShortcut()
        {
            if (closing || player == null || !player.State.HasFile) return;
            var cur = Cursor.Position;
            if (Bounds.Contains(cur))
            {
                if (PopupMenu.ShouldSwallowTrigger(this, "subs")) return;
                var wa = Screen.FromPoint(cur).WorkingArea;
                int rows = Math.Max(6, Math.Min(15, (wa.Height - S(32)) / S(28)));
                PopupMenu menu = null;
                PageTurn turn = (items, keep) => menu.SetItems(items, keep);
                menu = new PopupMenu(s, SubsPage(turn, null), rows, S(290)) { PreferAbove = false };
                menu.OpenAt(this, new Rectangle(PointToClient(cur), new Size(1, 1)), "subs");
                return;
            }
            OpenMenu("subs", bar.Hits.TryGetValue("subs", out var sr) ? sr : bar.ClientRectangle, t => SubsPage(t, null), 290);
        }

        // the first row of a page: a way back when it was opened from another page, else its name
        static PopupItem Title(string text, Action back) => back != null ? PopupItem.Back(text, back) : PopupItem.Header(text);

        List<MediaTrack> Tracks(string type)
        {
            if (player == null) return new List<MediaTrack>();
            var ps = player.State;
            lock (ps) return ps.Tracks.Where(t => t.Type == type).ToList();
        }

        // ---------------------------------------------------------------- quality
        // the picture sizes the video offers; there is nothing to pick unless it offers more than one
        List<MediaTrack> QualityChoices() => Quality.Choices(Tracks("video"));

        PopupItem QualityLink(PageTurn turn, Action back)
        {
            var choices = QualityChoices();
            if (choices.Count < 2) return null;
            var now = choices.FirstOrDefault(t => t.Selected);
            return PopupItem.Link("Quality", now != null ? Quality.Label(now) : null, () => turn(QualityPage(turn, back)));
        }

        public List<PopupItem> QualityPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { Title("Quality", back) };
            var choices = QualityChoices();
            foreach (var t in choices)
            {
                int id = t.Id;
                // vid switches the stream being played; the file is not reloaded, so the position stays
                list.Add(new PopupItem { Text = Quality.Label(t), Detail = Quality.Detail(t), Selected = t.Selected, Click = () => player?.Set("vid", id.ToString(CultureInfo.InvariantCulture)) });
            }
            if (choices.Count < 2) list.Add(PopupItem.Note("This video has only one size."));
            return list;
        }

        // ---------------------------------------------------------------- audio
        public List<PopupItem> AudioPage(PageTurn turn, Action back)
        {
            Action backAudio = () => turn(AudioPage(turn, back));
            var list = new List<PopupItem> { Title("Audio", back) };
            var tracks = Tracks("audio");
            foreach (var t in tracks)
            {
                int id = t.Id;
                list.Add(new PopupItem { Text = Languages.TrackName(t), Detail = Languages.TrackDetail(t), Selected = t.Selected, Click = () => player?.Set("aid", id.ToString(CultureInfo.InvariantCulture)) });
            }
            if (tracks.Count == 0) list.Add(PopupItem.Note("This video has no audio track."));
            else list.Add(new PopupItem { Text = "No audio", Selected = !tracks.Any(t => t.Selected), Click = () => player?.Set("aid", "no") });
            list.Add(PopupItem.Line());
            list.Add(PopupItem.Link("Dialogue boost", AudioFx.DialogueLabel(st.DialogueBoost), () => turn(DialogueBoostPage(turn, backAudio))));
            list.Add(new PopupItem { Text = "Night mode", Selected = st.NightMode, KeepOpen = true, Click = () => { ToggleNightMode(); turn(AudioPage(turn, back), true); } });
            list.Add(PopupItem.Link("Sound preset", AudioFx.PresetLabel(st.EqPreset), () => turn(SoundPresetPage(turn, backAudio))));
            double delayNow = Delay("audio-delay");
            list.Add(PopupItem.Link("Audio sync", Math.Abs(delayNow) > 0.0005 ? AudioFx.FormatDelay(delayNow) : null, () => turn(AudioSyncPage(turn, backAudio))));
            list.Add(PopupItem.Line());
            list.Add(new PopupItem { Text = "More audio settings...", Click = () => BeginInvoke((Action)(() => ShowSettings("video"))) });
            return list;
        }

        public List<PopupItem> DialogueBoostPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { Title("Dialogue boost", back) };
            foreach (var lvl in AudioFx.AllDialogue)
            {
                var level = lvl;
                list.Add(new PopupItem
                {
                    Text = AudioFx.DialogueLabel(level),
                    Selected = st.DialogueBoost == level,
                    KeepOpen = true,
                    Click = () => { SetDialogueBoost(level); turn(DialogueBoostPage(turn, back), true); },
                });
            }
            return list;
        }

        public List<PopupItem> SoundPresetPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { Title("Sound preset", back) };
            foreach (var pr in AudioFx.AllPresets)
            {
                var preset = pr;
                list.Add(new PopupItem
                {
                    Text = AudioFx.PresetLabel(preset),
                    Selected = st.EqPreset == preset,
                    KeepOpen = true,
                    Click = () => { SetEqPreset(preset); turn(SoundPresetPage(turn, back), true); },
                });
            }
            return list;
        }

        public List<PopupItem> AudioSyncPage(PageTurn turn, Action back)
        {
            double cur = Delay("audio-delay");
            bool nonZero = Math.Abs(cur) > 0.0005;
            var list = new List<PopupItem> { Title(nonZero ? "Audio sync (" + AudioFx.FormatDelay(cur) + ")" : "Audio sync", back) };
            list.Add(new PopupItem { Text = "-50 ms", KeepOpen = true, Click = () => { NudgeAudioDelay(-0.05); turn(AudioSyncPage(turn, back), true); } });
            list.Add(new PopupItem { Text = "+50 ms", KeepOpen = true, Click = () => { NudgeAudioDelay(0.05); turn(AudioSyncPage(turn, back), true); } });
            list.Add(new PopupItem { Text = "-250 ms", KeepOpen = true, Click = () => { NudgeAudioDelay(-0.25); turn(AudioSyncPage(turn, back), true); } });
            list.Add(new PopupItem { Text = "+250 ms", KeepOpen = true, Click = () => { NudgeAudioDelay(0.25); turn(AudioSyncPage(turn, back), true); } });
            list.Add(PopupItem.Line());
            list.Add(new PopupItem { Text = "Reset sync (0 ms)", Disabled = !nonZero, KeepOpen = true, Click = () => { ResetAudioDelay(); turn(AudioSyncPage(turn, back), true); } });
            return list;
        }

        void SetDialogueBoost(DialogueBoostLevel level)
        {
            st.DialogueBoost = level;
            ApplyAudioFx();
            st.Save();
            ShowToast("Dialogue boost: " + AudioFx.DialogueLabel(level));
        }

        void ToggleDialogueBoost()
        {
            int idx = Array.IndexOf(AudioFx.AllDialogue, st.DialogueBoost);
            var next = AudioFx.AllDialogue[(idx + 1) % AudioFx.AllDialogue.Length];
            st.DialogueBoost = next;
            ApplyAudioFx();
            st.Save();
        }

        void ToggleNightMode()
        {
            st.NightMode = !st.NightMode;
            ApplyAudioFx();
            st.Save();
            ShowToast(st.NightMode ? "Night mode on" : "Night mode off");
        }

        void SetEqPreset(AudioEqPreset preset)
        {
            AudioFx.ApplyPreset(st, preset);
            ApplyAudioFx();
            st.Save();
            ShowToast("Sound preset: " + AudioFx.PresetLabel(preset));
        }

        void NudgeAudioDelay(double deltaSec)
        {
            if (player == null) return;
            double v = AudioFx.NudgeDelay(player, deltaSec);
            ShowToast("Audio sync: " + AudioFx.FormatDelay(v));
        }

        void ResetAudioDelay()
        {
            if (player == null) return;
            AudioFx.ResetDelay(player);
            ShowToast("Audio sync: 0 ms");
        }

        PopupItem AudioSync() => PopupItem.Stepper("Audio sync", () => Subtitles.AudioDelayText(Delay("audio-delay")), "-50ms", "+50ms",
            () => NudgeAudioDelay(-0.05), () => NudgeAudioDelay(0.05), () => ResetAudioDelay(), () => Math.Abs(Delay("audio-delay")) > 0.0005);

        double Delay(string prop) => player == null ? 0 : Subtitles.Delay(player, prop);
        void Nudge(string prop, double by) { if (player != null) Subtitles.Nudge(player, prop, by); }
        void ResetDelay(string prop) { if (player != null) Subtitles.ResetDelay(player, prop); }

        // ---------------------------------------------------------------- subtitles
        public List<PopupItem> SubsPage(PageTurn turn, Action back) => SubsPage(turn, back, null);

        // delayNow: the sub-delay just set, which the player may not report yet
        List<PopupItem> SubsPage(PageTurn turn, Action back, double? delayNow)
        {
            var list = new List<PopupItem> { Title("Subtitles", back) };
            var tracks = Tracks("sub");
            list.Add(new PopupItem { Text = "Off", Selected = !tracks.Any(t => t.Selected), Click = () => SetMainSub("no") });
            foreach (var t in tracks)
            {
                int id = t.Id;
                list.Add(new PopupItem
                {
                    Text = Languages.TrackName(t), Detail = Languages.TrackDetail(t), Selected = t.Selected,
                    Click = () => { SetMainSub(id.ToString(CultureInfo.InvariantCulture)); player?.Set("sub-visibility", "yes"); },
                });
            }
            list.Add(new PopupItem { Text = "Load a subtitle file...", Click = () => BeginInvoke((Action)PickSubtitle) });
            list.Add(new PopupItem { Text = "Browse online subtitles...", Detail = ShortKey(st.Shortcuts.Text("subonline")), Click = () => BeginInvoke((Action)ShowOnlineSubtitlesWindow) });
            if (tracks.Count > 0)
            {
                string second = player.SecondarySid();
                var on = tracks.FirstOrDefault(t => t.Id.ToString(CultureInfo.InvariantCulture) == second);
                list.Add(PopupItem.Link("Secondary subtitle", on == null ? "Off" : Languages.TrackName(on),
                    () => turn(SecondarySubsPage(() => turn(SubsPage(turn, back))))));
            }
            list.Add(PopupItem.Line());
            // above the stepper: the popup hangs from its bottom edge, so a row appearing here leaves the stepper in place
            AddFolderOffsetRows(list, delayNow ?? Delay("sub-delay"));
            list.Add(PopupItem.Stepper("Subtitle sync", () => Subtitles.SubDelayText(Delay("sub-delay")), "-0.1s", "+0.1s",
                () => StepSubDelay(-0.1, turn, back), () => StepSubDelay(0.1, turn, back), () => StepSubDelay(null, turn, back), () => Shifted(Delay("sub-delay"))));
            list.Add(new PopupItem
            {
                Text = "Auto-sync now", Detail = SubSyncRunning ? "Working..." : null,
                Disabled = SubSyncRunning || !tracks.Any(t => t.Selected), Click = () => _ = SyncSubtitlesNow(),
            });
            list.Add(PopupItem.Link("Style", st.Subs.IsDefault ? "Default" : "Custom", () => turn(StylePage(turn, () => turn(SubsPage(turn, back))))));
            return list;
        }

        public List<PopupItem> SecondarySubsPage(Action back)
        {
            var list = new List<PopupItem> { Title("Secondary subtitle", back) };
            string now = player?.SecondarySid() ?? "no";
            var choices = TrackPicker.SecondaryChoices(Tracks("sub"));
            list.Add(new PopupItem { Text = "Off", Selected = !choices.Any(t => t.Id.ToString(CultureInfo.InvariantCulture) == now), Click = () => SetSecondarySub(null) });
            foreach (var t in choices)
            {
                var track = t;
                list.Add(new PopupItem
                {
                    Text = Languages.TrackName(t), Detail = Languages.TrackDetail(t), Selected = t.Id.ToString(CultureInfo.InvariantCulture) == now,
                    Click = () => SetSecondarySub(track),
                });
            }
            list.Add(PopupItem.Note(choices.Count == 0 ? "This video has no other subtitle track." : "Shows at the top, the main subtitle stays at the bottom."));
            return list;
        }

        void SubsChanged()
        {
            st.Subs.Clamp();
            if (player != null) Subtitles.Apply(player, st.Subs);   // live on the video
            SaveSoon();
        }

        public List<PopupItem> StylePage(PageTurn turn, Action back)
        {
            var u = st.Subs;
            return new List<PopupItem>
            {
                PopupItem.Back("Subtitle style", back),
                PopupItem.Link("Font", Subtitles.FontText(u.Font), () => turn(FontPage(turn, () => turn(StylePage(turn, back))))),
                PopupItem.Slider("Size", SubtitleStyle.MinSize, SubtitleStyle.MaxSize, 2, () => u.Size, v => { u.Size = (int)v; SubsChanged(); }, () => u.Size.ToString()),
                PopupItem.Slider("Position", SubtitleStyle.MinPosition, SubtitleStyle.MaxPosition, 1, () => u.Position, v => { u.Position = (int)v; SubsChanged(); },
                    () => Subtitles.PositionText(u.Position)),
                PopupItem.Swatches("Text colour", Subtitles.TextColors, () => Theme.TryHex(u.Color, out var c) ? c : Color.White, c => { u.Color = Theme.Hex(c); SubsChanged(); }),
                PopupItem.Slider("Outline", 0, SubtitleStyle.MaxEdge, 0.5, () => u.Outline, v => { u.Outline = v; SubsChanged(); }, () => Subtitles.EdgeText(u.Outline)),
                PopupItem.Slider("Shadow", 0, SubtitleStyle.MaxEdge, 0.5, () => u.Shadow, v => { u.Shadow = v; SubsChanged(); }, () => Subtitles.EdgeText(u.Shadow)),
                PopupItem.Switch("Background box", () => u.Box, () => { u.Box = !u.Box; SubsChanged(); }),
                PopupItem.Line(),
                PopupItem.Switch("Force style on .ASS", () => u.ForceAss, () => { u.ForceAss = !u.ForceAss; SubsChanged(); }),
                PopupItem.Note("Off keeps styled anime subtitles and signs exactly as they were made."),
                new PopupItem { Text = "Reset style", KeepOpen = true, Click = () => { u.Reset(); SubsChanged(); turn(StylePage(turn, back), true); } },
            };
        }

        public List<PopupItem> FontPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { PopupItem.Back("Font", back) };
            void Add(string name, string value) => list.Add(new PopupItem
            {
                Text = name, KeepOpen = true, Selected = st.Subs.Font.Equals(value, StringComparison.OrdinalIgnoreCase),
                Click = () => { st.Subs.Font = value; SubsChanged(); turn(FontPage(turn, back), true); },
            });
            Add("Default", SubtitleStyle.DefaultFont);
            foreach (var n in Subtitles.FontNames()) Add(n, n);
            return list;
        }

        // ---------------------------------------------------------------- speed, Anime4K, copy
        public List<PopupItem> SpeedPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { Title("Speed", back) };
            double now = player?.State.Speed ?? 1;
            foreach (var v in Speeds)
            {
                double rate = v;
                list.Add(new PopupItem { Text = rate == 1 ? "Normal" : BottomBar.SpeedText(rate), Detail = rate == 1 ? st.Shortcuts.Text("speedreset") : null, Selected = Math.Abs(now - rate) < 0.001, Click = () => { pendingSpeed = null; player?.Set("speed", rate.ToString(CultureInfo.InvariantCulture)); } });
            }
            return list;
        }

        public List<PopupItem> Anime4KPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { Title("Anime4K", back) };
            foreach (var m in Anime4K.All)
            {
                var mode = m;
                list.Add(new PopupItem { Text = Anime4K.Label(mode), Selected = (anime?.Mode ?? st.Anime4K) == mode, Click = () => SetAnime4K(mode) });
            }
            return list;
        }

        void OpenFileLocation(string path)
        {
            if (!FileActions.Exists(path)) { ShowToast("File not found"); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", FileActions.ExplorerSelectArguments(path)) { UseShellExecute = true }); }
            catch { }
        }

        void CopyPlayingFile(string path)
        {
            if (!FileActions.Exists(path)) { ShowToast("File not found"); return; }
            ShowToast(FileActions.CopyToClipboard(path) ? "Copied file" : "Could not copy file");
        }

        List<PopupItem> CopyPage() => new List<PopupItem>
        {
            new PopupItem { Text = "Copy frame", Detail = st.Shortcuts.Text("copy"), Click = () => CopyFrame(false) },
            new PopupItem { Text = "Copy frame with subtitles", Detail = st.Shortcuts.Text("copysubs"), Click = () => CopyFrame(true) },
        };

        // ---------------------------------------------------------------- more
        int Rotation => player != null && int.TryParse(player.Get("video-rotate"), out int r) ? ((r % 360) + 360) % 360 : 0;
        string SkipLabel => bar.ActiveSkip == SkipKind.Outro ? "Skip outro" : "Skip intro";

        public List<PopupItem> MorePage(PageTurn turn)
        {
            Action back = () => turn(MorePage(turn));
            bool file = player?.State.HasFile == true;
            var list = new List<PopupItem> { new PopupItem { Text = "Open a video...", Detail = st.Shortcuts.Text("open"), Click = () => BeginInvoke((Action)OpenPicker) } };
            if (st.Streaming) list.Add(new PopupItem { Text = "Open stream...", Detail = st.Shortcuts.Text("openstream"), Click = () => BeginInvoke((Action)ShowStreamWindow) });
            if (file)
            {
                list.Add(new PopupItem { Text = "Close video", Detail = st.Shortcuts.Text("closevideo"), Click = CloseVideo });
                list.Add(new PopupItem { Text = "Previous video", Click = () => Step(-1) });
                list.Add(new PopupItem { Text = "Next video", Click = () => Step(+1) });
                list.Add(PopupItem.Line());
            }
            // whatever didn't fit on a narrow bar is offered here
            if (file && !bar.Shows("skip")) list.Add(new PopupItem { Text = SkipLabel, Detail = st.Shortcuts.Text("skipintro"), Click = SkipIntro });
            if (file && !bar.Shows("audio")) list.Add(PopupItem.Link("Audio", null, () => turn(AudioPage(turn, back))));
            if (file && !bar.Shows("subs")) list.Add(PopupItem.Link("Subtitles", null, () => turn(SubsPage(turn, back))));
            if (file && !bar.Shows("queue")) list.Add(new PopupItem { Text = "Up next queue", Click = () => BeginInvoke((Action)(() => OpenQueuePopup(bar.Bounds))) });
            if (file && QualityLink(turn, back) is PopupItem quality) list.Add(quality);
            if (!bar.Shows("speed")) list.Add(PopupItem.Link("Speed", BottomBar.SpeedText(player?.State.Speed ?? 1), () => turn(SpeedPage(turn, back))));
            if (!bar.Shows("anime4k") && !bar.Shows("anime4kbar")) list.Add(PopupItem.Link("Anime4K", Anime4K.Label(anime?.Mode ?? st.Anime4K), () => turn(Anime4KPage(turn, back))));
            if (file)
            {
                list.Add(new PopupItem { Text = "Export or shrink...", Detail = st.Shortcuts.Text("export"), Disabled = IsStream, Click = () => BeginInvoke((Action)OpenExport) });
                list.Add(PopupItem.Line());
                list.Add(new PopupItem
                {
                    Text = "Rotate 90°", Detail = Rotation + "°", KeepOpen = true,
                    Click = () => { player?.Set("video-rotate", ((Rotation + 90) % 360).ToString(CultureInfo.InvariantCulture)); SyncVideoShape(); turn(MorePage(turn), true); },
                });
                list.Add(AudioSync());
            }
            if (!IsStream) list.Add(PopupItem.Switch("Remove black bars", () => bars?.On ?? st.BlackBars, ToggleBlackBars));
            if (file && !bar.Shows("copy"))
            {
                list.Add(new PopupItem { Text = "Copy frame", Detail = st.Shortcuts.Text("copy"), Click = () => CopyFrame(false) });
                list.Add(new PopupItem { Text = "Copy frame with subtitles", Click = () => CopyFrame(true) });
            }
            return list;
        }

        // ---------------------------------------------------------------- right-click on the video
        // Blend's own menu (never the boxy Windows one), every row with its key on the right as bound right now.
        // In the editor it is the editor's menu.
        public void ShowContextMenu(Point screen)
        {
            if (closing || setupShowing || modal) return;
            PopupMenu.CloseCurrent();
            PopupMenu menu = null;
            PageTurn turn = (items, keep) => menu.SetItems(items, keep);
            menu = new PopupMenu(s, ContextPage(turn), 22, S(220));
            menu.OpenAt(this, new Rectangle(PointToClient(screen), new Size(1, 1)), "context");
        }

        // Keep right-click shortcut labels compact: "Shift+Left or J" -> "Shift+Left", "Ctrl+0 or Num 0" -> "Ctrl+0"
        public static string ShortKey(string keys)
        {
            if (string.IsNullOrEmpty(keys)) return keys;
            int i = keys.IndexOf(" or ", StringComparison.Ordinal);
            return i > 0 ? keys.Substring(0, i) : keys;
        }

        PopupItem Row(string text, string action, Action click, bool enabled = true, bool selected = false) =>
            new PopupItem { Text = text, Detail = ShortKey(st.Shortcuts.Text(action)), Click = click, Disabled = !enabled, Selected = selected };

        public List<PopupItem> VideoPage(PageTurn turn, Action back)
        {
            Action backVideo = () => turn(VideoPage(turn, back));
            var page = new List<PopupItem>
            {
                Title("Video", back),
                PopupItem.Link("Anime4K", Anime4K.Label(anime?.Mode ?? st.Anime4K), () => turn(Anime4KPage(turn, backVideo))),
                Row("Remove black bars", "blackbars", ToggleBlackBars, !IsStream, !IsStream && (bars?.On ?? st.BlackBars)),
                new PopupItem { Text = "Smooth motion", Selected = st.SmoothMotion, KeepOpen = true, Click = () => { ToggleSmoothMotion(); turn(VideoPage(turn, back), true); } },
                new PopupItem { Text = "Lock window to video shape", Selected = st.LockVideoShape, KeepOpen = true, Click = () => { ToggleLockVideoShape(); turn(VideoPage(turn, back), true); } },
                PopupItem.Line(),
                Row("Copy frame", "copy", () => CopyFrame(false)),
                Row("Copy frame with subtitles", "copysubs", () => CopyFrame(true)),
                PopupItem.Line(),
                Row(fullscreen ? "Leave fullscreen" : "Fullscreen", "fullscreen", ToggleFullscreen),
            };
            if (QualityLink(turn, backVideo) is PopupItem quality) page.Insert(2, quality);
            return page;
        }

        public List<PopupItem> ZoomPage(Action back) => ZoomPage(null, back);

        public List<PopupItem> ZoomPage(PageTurn turn, Action back) => new List<PopupItem>
        {
            Title("Zoom", back),
            Row(ShortcutMap.LabelFor("zoomin", st.SeekShort, st.SeekLong, st.ZoomStep), "zoomin", () => ZoomBy(1), zoom.Factor < VideoZoom.Max),
            Row(ShortcutMap.LabelFor("zoomout", st.SeekShort, st.SeekLong, st.ZoomStep), "zoomout", () => ZoomBy(-1), zoom.Factor > VideoZoom.Min),
            Row(zoom.Zoomed ? "Reset zoom (" + zoom.Percent + "%)" : "Reset zoom", "zoomreset", () => ResetZoom(), zoom.Zoomed),
            PopupItem.Line(),
            new PopupItem
            {
                Text = "Remember zoom until closed",
                Selected = st.RememberZoomInSession,
                KeepOpen = true,
                Click = () => { ToggleRememberZoomInSession(); turn?.Invoke(ZoomPage(turn, back), true); },
            },
        };

        public List<PopupItem> SeekPage(Action back) => new List<PopupItem>
        {
            Title("Seek", back),
            Row(ShortcutMap.LabelFor("back", st.SeekShort, st.SeekLong), "back", () => SeekBy(-st.SeekShort)),
            Row(ShortcutMap.LabelFor("forward", st.SeekShort, st.SeekLong), "forward", () => SeekBy(st.SeekShort)),
            Row(ShortcutMap.LabelFor("back30", st.SeekShort, st.SeekLong), "back30", () => SeekBy(-st.SeekLong)),
            Row(ShortcutMap.LabelFor("forward30", st.SeekShort, st.SeekLong), "forward30", () => SeekBy(st.SeekLong)),
        };

        public List<PopupItem> AutoSkipPage(PageTurn turn, Action back)
        {
            Action backSkip = () => turn(AutoSkipPage(turn, back));
            return new List<PopupItem>
            {
                Title("Auto-skip", back),
                Row(SkipLabel, "skipintro", SkipIntro),
                new PopupItem { Text = "Auto-skip intro", Selected = st.AutoSkipIntro, KeepOpen = true, Click = () => { st.AutoSkipIntro = !st.AutoSkipIntro; st.Save(); turn(AutoSkipPage(turn, back), true); } },
                new PopupItem { Text = "Auto-skip outro", Selected = st.AutoSkipOutro, KeepOpen = true, Click = () => { st.AutoSkipOutro = !st.AutoSkipOutro; st.Save(); turn(AutoSkipPage(turn, back), true); } },
                PopupItem.Line(),
                new PopupItem { Text = "Stop after this episode", Selected = stopAfterCurrent, Click = ToggleStopAfterCurrent },
                PopupItem.Link("Anime", CurrentMatch?.Name, () => turn(AnimeMenuItems(backSkip))),
            };
        }

        public List<PopupItem> ContextPage(PageTurn turn)
        {
            Action back = () => turn(ContextPage(turn));
            bool file = player?.State.HasFile == true;
            bool paused = player == null || player.State.Paused || player.State.Eof;
            var list = new List<PopupItem>();
            if (editMode && file)
            {
                var cur = timeline.Current;
                list.Add(Row(paused ? "Play" : "Pause", "play", TogglePause));
                list.Add(PopupItem.Line());
                list.Add(Row("Set start", "markin", MarkIn, timeline.HasContent));
                list.Add(Row("Set end", "markout", MarkOut, timeline.HasContent));
                list.Add(Row("Split at the playhead", "split", SplitAtPlayhead, timeline.HasContent));
                list.Add(Row(cur != null && !cur.Keep ? "Keep this part" : "Cut this part", "keep", ToggleKeepSegment, cur != null));
                list.Add(Row("Delete this part", "delpart", DeleteSelectedPart, timeline.CanRemove()));
                list.Add(PopupItem.Line());
                list.Add(Row(history.UndoName is string u ? "Undo " + u.ToLowerInvariant() : "Undo", "undo", UndoEdit, history.CanUndo));
                list.Add(Row(history.RedoName is string r ? "Redo " + r.ToLowerInvariant() : "Redo", "redo", RedoEdit, history.CanRedo));
                list.Add(PopupItem.Line());
                list.Add(Row(cropMode ? "Close the crop frame" : "Crop", "crop", ToggleCropMode, true, cropMode || history.Crop.HasValue));
                list.Add(Row("Snap to keyframes", "snapkf", ToggleSnapKeyframes, true, st.SnapKeyframes));
                list.Add(new PopupItem { Text = "Reset cuts and crop", Click = ResetEdits, Disabled = !timeline.IsTrimmed && !history.Crop.HasValue });
                list.Add(PopupItem.Line());
                list.Add(Row("Export or shrink...", "export", () => BeginInvoke((Action)OpenExport), timeline.KeptCount > 0));
                string exitKeys = st.Shortcuts.Text("exitedit");
                list.Add(new PopupItem { Text = "Exit the editor", Detail = exitKeys.Length > 0 ? exitKeys : "Esc", Click = () => SetEditMode(false) });
                return list;
            }
            if (!file)
            {
                list.Add(Row("Open a video...", "open", () => BeginInvoke((Action)OpenPicker)));
                if (st.Streaming) list.Add(Row("Open stream...", "openstream", () => BeginInvoke((Action)ShowStreamWindow)));
                list.Add(Row(fullscreen ? "Leave fullscreen" : "Fullscreen", "fullscreen", ToggleFullscreen));
                list.Add(Row("Settings", "settings", () => BeginInvoke((Action)ShowSettings)));
                return list;
            }
            list.Add(Row(paused ? "Play" : "Pause", "play", TogglePause));
            if (bar.ActiveSkip != null) list.Add(Row(SkipLabel, "skipintro", SkipIntro));
            list.Add(PopupItem.Line());
            list.Add(PopupItem.Link("Audio", null, () => turn(AudioPage(turn, back))));
            list.Add(PopupItem.Link("Subtitles", null, () => turn(SubsPage(turn, back))));
            list.Add(PopupItem.Link("Speed", BottomBar.SpeedText(player?.State.Speed ?? 1), () => turn(SpeedPage(turn, back))));
            list.Add(PopupItem.Link("Video", null, () => turn(VideoPage(turn, back))));
            list.Add(PopupItem.Link("Zoom", zoom.Zoomed ? zoom.Percent + "%" : null, () => turn(ZoomPage(turn, back))));
            list.Add(PopupItem.Link("Seek", null, () => turn(SeekPage(back))));
            list.Add(PopupItem.Link("Auto-skip", null, () => turn(AutoSkipPage(turn, back))));
            list.Add(PopupItem.Line());
            list.Add(Row("Open editor", "edit", () => SetEditMode(true), !IsStream));
            list.Add(Row("Up next queue", "queue", () => RunAction("queue")));
            list.Add(PopupItem.Line());
            // a stream has no file on disk to show or copy
            if (!IsStream && player?.State.Path is string playing && playing.Length > 0)
            {
                list.Add(new PopupItem { Text = "Open file location", Click = () => OpenFileLocation(playing) });
                list.Add(new PopupItem { Text = "Copy file", Click = () => CopyPlayingFile(playing) });
                list.Add(PopupItem.Line());
            }
            list.Add(Row("Open a video...", "open", () => BeginInvoke((Action)OpenPicker)));
            if (st.Streaming) list.Add(Row("Open stream...", "openstream", () => BeginInvoke((Action)ShowStreamWindow)));
            list.Add(Row("Close video", "closevideo", CloseVideo));
            return list;
        }

        // ---------------------------------------------------------------- pin
        public List<PopupItem> PinPage() => new List<PopupItem>
        {
            new PopupItem { Text = "Mini-player on top", Selected = miniMode, Click = () => SetPin(true, true) },
            new PopupItem { Text = "Keep on top, full size", Selected = st.KeepOnTop && !miniMode, Click = () => SetPin(true, false) },
            new PopupItem { Text = "Off", Selected = !st.KeepOnTop, Click = () => SetPin(false, false) },
        };

        void OpenPinMenu(Rectangle anchor)
        {
            if (PopupMenu.ShouldSwallowTrigger(top, "pin")) return;
            new PopupMenu(s, PinPage(), 6, S(220)).OpenAt(top, anchor, "pin");
        }
    }
}
