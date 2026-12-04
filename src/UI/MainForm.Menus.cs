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
            int rows = Math.Max(6, Math.Min(15, room / S(32)));
            PopupMenu menu = null;
            PageTurn turn = (items, keep) => menu.SetItems(items, keep);
            menu = new PopupMenu(s, page(turn), rows, S(width)) { PreferAbove = true };
            menu.OpenAt(bar, anchor, trigger);
        }

        // the first row of a page: a way back when it was opened from another page, else its name
        static PopupItem Title(string text, Action back) => back != null ? PopupItem.Back(text, back) : PopupItem.Header(text);

        List<MediaTrack> Tracks(string type)
        {
            if (player == null) return new List<MediaTrack>();
            var ps = player.State;
            lock (ps) return ps.Tracks.Where(t => t.Type == type).ToList();
        }

        // ---------------------------------------------------------------- audio
        public List<PopupItem> AudioPage(PageTurn turn, Action back)
        {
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
            list.Add(AudioSync());
            return list;
        }

        PopupItem AudioSync() => PopupItem.Stepper("Audio sync", () => Subtitles.AudioDelayText(Delay("audio-delay")), "-50ms", "+50ms",
            () => Nudge("audio-delay", -0.05), () => Nudge("audio-delay", 0.05), () => ResetDelay("audio-delay"), () => Math.Abs(Delay("audio-delay")) > 0.0005);

        double Delay(string prop) => player == null ? 0 : Subtitles.Delay(player, prop);
        void Nudge(string prop, double by) { if (player != null) Subtitles.Nudge(player, prop, by); }
        void ResetDelay(string prop) { if (player != null) Subtitles.ResetDelay(player, prop); }

        // ---------------------------------------------------------------- subtitles
        public List<PopupItem> SubsPage(PageTurn turn, Action back)
        {
            var list = new List<PopupItem> { Title("Subtitles", back) };
            var tracks = Tracks("sub");
            list.Add(new PopupItem { Text = "Off", Selected = !tracks.Any(t => t.Selected), Click = () => player?.Set("sid", "no") });
            foreach (var t in tracks)
            {
                int id = t.Id;
                list.Add(new PopupItem
                {
                    Text = Languages.TrackName(t), Detail = Languages.TrackDetail(t), Selected = t.Selected,
                    Click = () => { player?.Set("sid", id.ToString(CultureInfo.InvariantCulture)); player?.Set("sub-visibility", "yes"); },
                });
            }
            list.Add(new PopupItem { Text = "Load a subtitle file...", Click = () => BeginInvoke((Action)PickSubtitle) });
            list.Add(PopupItem.Line());
            list.Add(PopupItem.Stepper("Subtitle sync", () => Subtitles.SubDelayText(Delay("sub-delay")), "-0.1s", "+0.1s",
                () => Nudge("sub-delay", -0.1), () => Nudge("sub-delay", 0.1), () => ResetDelay("sub-delay"), () => Math.Abs(Delay("sub-delay")) > 0.0005));
            list.Add(PopupItem.Link("Style", st.Subs.IsDefault ? "Default" : "Custom", () => turn(StylePage(turn, () => turn(SubsPage(turn, back))))));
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
                list.Add(new PopupItem { Text = rate == 1 ? "Normal" : BottomBar.SpeedText(rate), Selected = Math.Abs(now - rate) < 0.001, Click = () => player?.Set("speed", rate.ToString(CultureInfo.InvariantCulture)) });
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

        List<PopupItem> CopyPage() => new List<PopupItem>
        {
            new PopupItem { Text = "Copy frame", Detail = st.Shortcuts.Text("copy"), Click = () => CopyFrame(false) },
            new PopupItem { Text = "Copy frame with subtitles", Detail = st.Shortcuts.Text("copysubs"), Click = () => CopyFrame(true) },
        };

        // ---------------------------------------------------------------- more
        int Rotation => player != null && int.TryParse(player.Get("video-rotate"), out int r) ? ((r % 360) + 360) % 360 : 0;

        public List<PopupItem> MorePage(PageTurn turn)
        {
            Action back = () => turn(MorePage(turn));
            bool file = player?.State.HasFile == true;
            var list = new List<PopupItem> { new PopupItem { Text = "Open a video...", Detail = st.Shortcuts.Text("open"), Click = () => BeginInvoke((Action)OpenPicker) } };
            if (file)
            {
                list.Add(new PopupItem { Text = "Previous video", Click = () => Step(-1) });
                list.Add(new PopupItem { Text = "Next video", Click = () => Step(+1) });
                list.Add(PopupItem.Line());
            }
            // whatever didn't fit on a narrow bar is offered here
            if (file && !bar.Shows("skip")) list.Add(new PopupItem { Text = "Skip intro", Detail = st.Shortcuts.Text("skipintro"), Click = SkipIntro });
            if (file && !bar.Shows("audio")) list.Add(PopupItem.Link("Audio", null, () => turn(AudioPage(turn, back))));
            if (file && !bar.Shows("subs")) list.Add(PopupItem.Link("Subtitles", null, () => turn(SubsPage(turn, back))));
            if (file && !bar.Shows("queue")) list.Add(new PopupItem { Text = "Up next queue", Click = () => BeginInvoke((Action)(() => OpenQueuePopup(bar.Bounds))) });
            if (!bar.Shows("speed")) list.Add(PopupItem.Link("Speed", BottomBar.SpeedText(player?.State.Speed ?? 1), () => turn(SpeedPage(turn, back))));
            if (!bar.Shows("anime4k")) list.Add(PopupItem.Link("Anime4K", Anime4K.Label(anime?.Mode ?? st.Anime4K), () => turn(Anime4KPage(turn, back))));
            if (file)
            {
                list.Add(new PopupItem { Text = editMode ? "Editor (open)" : "Edit and cut", Detail = st.Shortcuts.Text("edit"), Click = () => BeginInvoke((Action)(() => OpenEditorPopup(bar.Hits.TryGetValue("edit", out var er) ? er : bar.ClientRectangle))) });
                list.Add(new PopupItem { Text = "Export or shrink...", Detail = st.Shortcuts.Text("export"), Click = () => BeginInvoke((Action)OpenExport) });
                list.Add(PopupItem.Line());
                list.Add(new PopupItem
                {
                    Text = "Rotate 90°", Detail = Rotation + "°", KeepOpen = true,
                    Click = () => { player?.Set("video-rotate", ((Rotation + 90) % 360).ToString(CultureInfo.InvariantCulture)); turn(MorePage(turn), true); },
                });
                list.Add(AudioSync());
            }
            list.Add(PopupItem.Switch("Remove black bars", () => bars?.On ?? st.BlackBars, ToggleBlackBars));
            if (file && !bar.Shows("copy"))
            {
                list.Add(new PopupItem { Text = "Copy frame", Detail = st.Shortcuts.Text("copy"), Click = () => CopyFrame(false) });
                list.Add(new PopupItem { Text = "Copy frame with subtitles", Click = () => CopyFrame(true) });
            }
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
