using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Settings (Stage 1 Step 2: video player registration). Theme, accent and the rest join in Step 6.
    sealed class SettingsForm : Form
    {
        readonly float s;
        readonly FlatBtn register, unregister, defaults;
        readonly Func<bool> isRegistered;
        readonly Action<bool> setRegistered;
        string note;

        public SettingsForm(float scale, Func<bool> isRegistered, Action<bool> setRegistered)
        {
            s = scale;
            this.isRegistered = isRegistered;
            this.setRegistered = setRegistered;
            Text = "Blend settings";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Ui(10f);
            ClientSize = new Size(S(460), S(236));
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            KeyPreview = true;

            register = new FlatBtn("Register as video player", s, true) { Width = S(200), BackColor = Theme.Card };
            unregister = new FlatBtn("Unregister", s) { Width = S(110), BackColor = Theme.Card };
            defaults = new FlatBtn("Open Default apps", s) { Width = S(160), BackColor = Theme.Card };
            register.Click += (o, e) => Log.Safe(() => { setRegistered(true); note = "Done. Pick Blend for each type in Default apps."; Sync(); });
            unregister.Click += (o, e) => Log.Safe(() => { setRegistered(false); note = "Blend was removed from Open with and Default apps."; Sync(); });
            defaults.Click += (o, e) => FileAssoc.OpenDefaultApps();
            Controls.AddRange(new Control[] { register, unregister, defaults });
            Sync();
        }

        int S(float v) => (int)Math.Round(v * s);
        Rectangle CardRect => new Rectangle(S(16), S(56), ClientSize.Width - S(32), S(164));

        void Sync()
        {
            bool on = isRegistered();
            var c = CardRect;
            register.Visible = !on;
            unregister.Visible = defaults.Visible = on;
            register.Location = new Point(c.X + S(16), c.Bottom - S(48));
            defaults.Location = new Point(c.X + S(16), c.Bottom - S(48));
            unregister.Location = new Point(defaults.Right + S(8), c.Bottom - S(48));
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyTitleBar(Handle); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            using (var f = Theme.UiSemi(13f)) TextRenderer.DrawText(g, "Settings", f, new Rectangle(S(18), S(14), S(300), S(30)), Theme.Text, Ux.L);
            var c = CardRect;
            Theme.Fill(g, c, Theme.Card, S(10));
            Theme.Stroke(g, new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1), Theme.Hairline, S(10), Math.Max(1, s));
            bool on = isRegistered();
            using (var f = Theme.UiSemi(10.5f)) TextRenderer.DrawText(g, "Video player", f, new Rectangle(c.X + S(16), c.Y + S(12), S(200), S(24)), Theme.Text, Ux.L);
            using (var f = Theme.Ui(9f))
            {
                var pill = new Rectangle(c.Right - S(16) - S(104), c.Y + S(14), S(104), S(22));
                Theme.Fill(g, pill, on ? Theme.AccentSoft : Theme.CardSoft, pill.Height / 2f);
                TextRenderer.DrawText(g, on ? "Registered" : "Not registered", f, pill, on ? Theme.Accent : Theme.Dim, Ux.C);
            }
            using (var f = Theme.Ui(9.5f))
                TextRenderer.DrawText(g, note ?? "Show Blend in Open with and in Default apps for mkv, mp4, webm, avi, mov and other video files. Only for your account, and you can undo it any time.",
                    f, new Rectangle(c.X + S(16), c.Y + S(44), c.Width - S(32), S(60)), note != null ? Theme.Text : Theme.Sub,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
