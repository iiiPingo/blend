using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Blend
{
    // Settings: look (Dark / OLED, accent), Hold for 2x, preferred languages and the video player registration.
    // One custom-drawn surface with hit areas, so a theme or accent change is just a repaint. Everything applies
    // and saves the moment it is picked.
    sealed class SettingsForm : Form
    {
        readonly float s;
        readonly Settings st;
        readonly Func<bool> isRegistered;
        readonly Action<bool> setRegistered;
        readonly Action changed;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        string hover, pressed, note;

        public SettingsForm(float scale, Settings settings, Func<bool> isRegistered, Action<bool> setRegistered, Action changed)
        {
            s = scale;
            st = settings;
            this.isRegistered = isRegistered;
            this.setRegistered = setRegistered;
            this.changed = changed;
            Text = "Blend settings";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(500), S(588));
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            KeyPreview = true;
        }

        int S(float v) => (int)Math.Round(v * s);

        Rectangle Card(int y, int h) => new Rectangle(S(16), S(y), ClientSize.Width - S(32), S(h));
        Rectangle LookCard => Card(58, 124);
        Rectangle PlaybackCard => Card(192, 68);
        Rectangle LanguageCard => Card(270, 128);
        Rectangle PlayerCard => Card(408, 146);

        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }

        void DoLayout()
        {
            hits.Clear();
            var look = LookCard;
            hits["theme:dark"] = new Rectangle(look.Right - S(16) - S(160), look.Y + S(36), S(78), S(30));
            hits["theme:oled"] = new Rectangle(look.Right - S(16) - S(80), look.Y + S(36), S(80), S(30));
            int n = Theme.Presets.Length, d = S(26), left = look.X + S(16), span = look.Width - S(32) - d;
            for (int i = 0; i < n; i++) hits["accent:" + i] = new Rectangle(left + span * i / (n - 1), look.Y + S(80), d, d);
            var play = PlaybackCard;
            hits["hold2x"] = new Rectangle(play.X + S(8), play.Y + S(8), play.Width - S(16), play.Height - S(16));
            var lang = LanguageCard;
            hits["audiolang"] = new Rectangle(lang.Right - S(16) - S(160), lang.Y + S(34), S(160), S(30));
            hits["sublang"] = new Rectangle(lang.Right - S(16) - S(160), lang.Y + S(70), S(160), S(30));
            var p = PlayerCard;
            if (isRegistered())
            {
                hits["defaults"] = new Rectangle(p.X + S(16), p.Bottom - S(46), S(160), S(32));
                hits["unregister"] = new Rectangle(p.X + S(184), p.Bottom - S(46), S(110), S(32));
            }
            else hits["register"] = new Rectangle(p.X + S(16), p.Bottom - S(46), S(204), S(32));
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyTitleBar(Handle); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
        }

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            DoLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Logo.Draw(g, new RectangleF(S(18), S(15), S(30), S(30)));
            using (var f = Theme.UiSemi(13f)) TextRenderer.DrawText(g, "Settings", f, new Rectangle(S(58), S(15), S(260), S(30)), Theme.Text, Ux.L);

            using (var head = Theme.UiSemi(10.5f))
            using (var body = Theme.Ui(9.75f))
            using (var small = Theme.Ui(8.75f))
            using (var bold = Theme.UiSemi(9.5f))
            using (var glyph = Theme.Icons(7.5f))
            {
                var look = LookCard;
                Surface(g, look);
                Heading(g, head, look, "Look");
                TextRenderer.DrawText(g, "Theme", body, new Rectangle(look.X + S(16), look.Y + S(36), S(120), S(30)), Theme.Sub, Ux.L);
                var seg = Rectangle.Union(hits["theme:dark"], hits["theme:oled"]);
                Theme.Fill(g, Rectangle.Inflate(seg, S(2), S(2)), Theme.CardSoft, S(10));
                Segment(g, bold, "theme:dark", "Dark", Theme.Mode == ThemeMode.Dark);
                Segment(g, bold, "theme:oled", "OLED", Theme.Mode == ThemeMode.Oled);
                for (int i = 0; i < Theme.Presets.Length; i++)
                {
                    var r = hits["accent:" + i];
                    var mid = new PointF(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                    bool sel = Theme.Presets[i].ToArgb() == Theme.Accent.ToArgb();
                    if (sel) { Theme.Disc(g, mid, r.Width / 2f + S(2), Theme.Text); Theme.Disc(g, mid, r.Width / 2f, Theme.Card); }
                    Theme.Disc(g, mid, r.Width / 2f - (sel ? S(2.5f) : hover == "accent:" + i ? S(1) : S(3)), Theme.Presets[i]);
                }

                var play = PlaybackCard;
                Surface(g, play);
                TextRenderer.DrawText(g, "Hold for 2x speed", head, new Rectangle(play.X + S(16), play.Y + S(11), play.Width - S(90), S(24)), Theme.Text, Ux.L);
                TextRenderer.DrawText(g, "Hold the mouse on the video, or a side button", small, new Rectangle(play.X + S(16), play.Y + S(35), play.Width - S(90), S(20)), Theme.Dim, Ux.L);
                Switch(g, new RectangleF(play.Right - S(56), play.Y + (play.Height - S(20)) / 2f, S(40), S(20)), st.Hold2x);

                var lang = LanguageCard;
                Surface(g, lang);
                Heading(g, head, lang, "Preferred languages");
                TextRenderer.DrawText(g, "Audio", body, new Rectangle(lang.X + S(16), lang.Y + S(34), S(120), S(30)), Theme.Sub, Ux.L);
                TextRenderer.DrawText(g, "Subtitles", body, new Rectangle(lang.X + S(16), lang.Y + S(70), S(120), S(30)), Theme.Sub, Ux.L);
                Picker(g, body, glyph, "audiolang", Languages.Name(st.AudioLang));
                Picker(g, body, glyph, "sublang", Languages.Name(st.SubLang));
                TextRenderer.DrawText(g, "Picked when a video has them. Applies from the next video.", small, new Rectangle(lang.X + S(16), lang.Y + S(103), lang.Width - S(32), S(18)), Theme.Dim, Ux.L);

                var p = PlayerCard;
                Surface(g, p);
                Heading(g, head, p, "Video player");
                bool on = isRegistered();
                var pill = new Rectangle(p.Right - S(16) - S(104), p.Y + S(12), S(104), S(22));
                Theme.Fill(g, pill, on ? Theme.AccentSoft : Theme.CardSoft, pill.Height / 2f);
                TextRenderer.DrawText(g, on ? "Registered" : "Not registered", small, pill, on ? Theme.Accent : Theme.Dim, Ux.C);
                TextRenderer.DrawText(g, note ?? "Show Blend in Open with and in Default apps for mkv, mp4, webm and other video files. Only for your account, and you can undo it any time.",
                    small, new Rectangle(p.X + S(16), p.Y + S(42), p.Width - S(32), S(52)), note != null ? Theme.Text : Theme.Sub,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                if (on) { Button(g, bold, "defaults", "Open Default apps", false); Button(g, bold, "unregister", "Unregister", false); }
                else Button(g, bold, "register", "Register as video player", true);

                TextRenderer.DrawText(g, "Blend " + Version, small, new Rectangle(0, S(560), ClientSize.Width, S(20)), Theme.Dim, Ux.C);
            }
        }

        public static string Version
        {
            get
            {
                var v = typeof(SettingsForm).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                return string.IsNullOrEmpty(v) ? "" : v;
            }
        }

        void Surface(Graphics g, Rectangle c)
        {
            Theme.Fill(g, c, Theme.Card, S(10));
            Theme.Stroke(g, new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1), Theme.Hairline, S(10), Math.Max(1, s));
        }

        void Heading(Graphics g, Font f, Rectangle card, string text) =>
            TextRenderer.DrawText(g, text, f, new Rectangle(card.X + S(16), card.Y + S(8), card.Width - S(140), S(24)), Theme.Text, Ux.L);

        void Segment(Graphics g, Font f, string key, string text, bool on)
        {
            var r = hits[key];
            if (on) Theme.Fill(g, r, Theme.Accent, S(8));
            else if (hover == key) Theme.Fill(g, r, Theme.CardHi, S(8));
            TextRenderer.DrawText(g, text, f, r, on ? Theme.Ink : Theme.Sub, Ux.C);
        }

        void Switch(Graphics g, RectangleF pill, bool on)
        {
            if (on) Theme.Fill(g, pill, Theme.Accent, pill.Height / 2);
            else Theme.Stroke(g, pill, Theme.Sub, pill.Height / 2, Math.Max(1, s));
            float d = on ? S(14) : S(12);
            float kx = on ? pill.Right - S(3) - d : pill.X + S(4);
            using (var b = new SolidBrush(on ? Theme.Ink : Theme.Sub)) g.FillEllipse(b, kx, pill.Y + (pill.Height - d) / 2, d, d);
        }

        void Picker(Graphics g, Font f, Font glyph, string key, string value)
        {
            var r = hits[key];
            Theme.Fill(g, r, hover == key ? Theme.CardHover : Theme.CardHi, S(8));
            if (Theme.Hairline != Color.Empty) Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline, S(8), Math.Max(1, s));
            TextRenderer.DrawText(g, value, f, new Rectangle(r.X + S(12), r.Y, r.Width - S(40), r.Height), Theme.Text, Ux.L);
            Theme.Glyph(g, "", glyph, new Rectangle(r.Right - S(28), r.Y, S(22), r.Height), Theme.Sub);
        }

        void Button(Graphics g, Font f, string key, string text, bool primary)
        {
            var r = hits[key];
            Color bg = primary ? (hover == key ? Theme.AccentHover : Theme.Accent) : pressed == key ? Theme.CardHover : hover == key ? Theme.CardHover : Theme.CardHi;
            Theme.Fill(g, r, bg, S(7));
            if (!primary && Theme.Hairline != Color.Empty) Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline, S(7), Math.Max(1, s));
            TextRenderer.DrawText(g, text, f, r, primary ? Theme.Ink : Theme.Text, Ux.C);
        }

        // ---------------------------------------------------------------- input
        string HitAt(Point p)
        {
            DoLayout();
            foreach (var kv in hits) if (kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string h = HitAt(e.Location);
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover != null) { hover = null; Invalidate(); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            string h = HitAt(e.Location);
            PopupMenu.CloseUnless(this, h);
            if (e.Button == MouseButtons.Left) { pressed = h; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            string was = pressed;
            pressed = null;
            Invalidate();
            if (e.Button == MouseButtons.Left && was != null && was == HitAt(e.Location)) Log.Safe(() => Press(was));
        }

        // what a click on a hit area does (also how the tests press them)
        public void Press(string key)
        {
            if (key.StartsWith("theme:"))
            {
                Theme.SetMode(Theme.ParseMode(key.Substring(6)));
                st.Theme = Theme.ModeName(Theme.Mode);
                Applied();
            }
            else if (key.StartsWith("accent:"))
            {
                var c = Theme.Presets[int.Parse(key.Substring(7))];
                Theme.SetAccent(c);
                st.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                Applied();
            }
            else if (key == "hold2x") { st.Hold2x = !st.Hold2x; Applied(); }
            else if (key == "audiolang" || key == "sublang") OpenLanguages(key);
            else if (key == "register") { setRegistered(true); note = "Done. Pick Blend for each type in Default apps."; Invalidate(); }
            else if (key == "unregister") { setRegistered(false); note = "Blend was removed from Open with and Default apps."; Invalidate(); }
            else if (key == "defaults") FileAssoc.OpenDefaultApps();
        }

        public List<PopupItem> LanguagePage(string key)
        {
            string now = key == "audiolang" ? st.AudioLang : st.SubLang;
            return Languages.All.Select(l => new PopupItem
            {
                Text = l.Key,
                Selected = l.Value.Equals(now, StringComparison.OrdinalIgnoreCase),
                Click = () => { if (key == "audiolang") st.AudioLang = l.Value; else st.SubLang = l.Value; Applied(); },
            }).ToList();
        }

        void OpenLanguages(string key)
        {
            DoLayout();
            if (PopupMenu.ShouldSwallowTrigger(this, key)) return;
            new PopupMenu(s, LanguagePage(key), 8, hits[key].Width).OpenAt(this, hits[key], key);
        }

        void Applied()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            st.Save();
            changed?.Invoke();
            Invalidate();
        }
    }
}
