using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // "Search in Sources" on My List, and a window icon that stays usable
    static partial class Test
    {
        static void BlendSourcesLinkTests_()
        {
            SourcesLinkTitle();
            SourcesLinkClickRule();
            SourcesLinkExeIcon();
            if (OnHiddenDesktop) { SourcesLinkWindow(); SourcesLinkIconWindow(); }
            else { fail++; Say("  FAIL  Sources link window checks skipped: run this through DeskRun.exe"); }
        }

        static void SourcesLinkTitle()
        {
            var both = new TrackerListEntry { TitleRomaji = "Sousou no Frieren", TitleEnglish = " Frieren: Beyond Journey's End " };
            Eq("Frieren: Beyond Journey's End", StreamForm.SourceQueryTitle(both, "english"), "English setting: the English title");
            Eq("Sousou no Frieren", StreamForm.SourceQueryTitle(both, "romaji"), "Romaji setting: the Romaji title");
            Eq("Mushishi", StreamForm.SourceQueryTitle(new TrackerListEntry { TitleRomaji = "Mushishi", TitleEnglish = "  " }, "english"), "no English title: Romaji");
            Eq("Monster", StreamForm.SourceQueryTitle(new TrackerListEntry { TitleEnglish = "Monster" }, "romaji"), "no Romaji title: English");
        }

        static void SourcesLinkClickRule()
        {
            Ok(StreamForm.ClickGoesToSources(false, false, true), "only Sources set up: a click searches them");
            Ok(!StreamForm.ClickGoesToSources(false, false, false), "nothing set up: no jump");
            Ok(!StreamForm.ClickGoesToSources(true, false, true), "with an RSS feed the click asks as before");
            Ok(!StreamForm.ClickGoesToSources(false, true, true), "with an addon the click asks as before");
        }

        static void SourcesLinkWindow()
        {
            var entry = new TrackerListEntry { Provider = "anilist", Id = 154587, MalId = 52991, TitleRomaji = "Sousou no Frieren", TitleEnglish = "Frieren", WatchedEpisodes = 12, TotalEpisodes = 28 };
            var fake = new FakeFetcher { Rows = u => new PageRows { Rows = { Row("title", u.Contains("/home") ? "Home Show" : "Found Show", "number", "1", "link", "/show/1") } } };
            var def = ExampleSource("example", "Example", "en");
            def.Search.BrowseUrl = "https://example.test/home";
            var st = new Settings { Streaming = true, StreamDownloadDir = Path.Combine(sandbox, "sourceslink-downloads") };
            using (var sf = new StreamForm(1f, st, new StreamHistory(Path.Combine(sandbox, "sourceslink-history.json"))) { StartPosition = FormStartPosition.Manual, Location = new Point(30, 30) })
            {
                sf.SourceClientFactory = () => new SourceClient(() => fake);
                sf.Show();
                Pump(60);
                sf.SetMyListSampleForTest(new List<TrackerListEntry> { entry });
                var panel = sf.SourcesForTest;
                var box = panel.Controls.OfType<TextBox>().First();
                Func<string> menuText = () => string.Join(",", sf.PosterMenuRowsForTest(entry).Select(r => r.Text));

                panel.SetSources(new SourceDef[0]);
                Pump(40);
                Ok(!menuText().Contains("Search in Sources"), "no sources: the right-click menu has no Search in Sources");
                sf.ClickForTest(sf.MyListPosterPointForTest(0));
                Pump(60);
                Ok(PopupMenu.Current != null && sf.ActiveTabForTest == StreamTab.MyList, "and a click still opens the chooser");
                PopupMenu.CloseCurrent();

                panel.SetSources(new[] { def });
                Pump(60);
                Ok(menuText().Contains("Search in Sources"), "one source: the menu offers Search in Sources");
                st.StremioAddons.Add("https://addon.example.test");
                var rows = sf.PosterMenuRowsForTest(entry);
                int movies = rows.FindIndex(r => r.Text == "Search in Movies & Series");
                Ok(movies >= 0 && rows[movies + 1].Text == "Search in Sources" && rows[movies + 2].Kind == rows.First(r => string.IsNullOrEmpty(r.Text)).Kind, "directly under Search in Movies & Series, above the line");
                st.StremioAddons.Clear();

                sf.ClickForTest(sf.MyListPosterPointForTest(0));
                for (int i = 0; i < 40 && !panel.Results.Any(r => r.Title == "Found Show"); i++) Pump(25);
                Ok(PopupMenu.Current == null, "only Sources set up: a click asks nothing");
                Eq(StreamTab.Sources, sf.ActiveTabForTest, "and opens the Sources tab");
                Eq("Frieren", box.Text, "with the English title in the search box");
                Ok(fake.Calls.Any(c => c.Contains("search?q=Frieren")), "and searched at once");

                panel.OpenAnimeAsync(panel.Results[0]).GetAwaiter().GetResult();
                Ok(panel.OnEpisodes, "a show's episodes are open");
                st.AnimeTitle = "romaji";
                sf.SetTabForTest(StreamTab.MyList);
                sf.PosterMenuRowsForTest(entry).First(r => r.Text == "Search in Sources").Click();
                Pump(60);
                Ok(!panel.OnEpisodes && sf.ActiveTabForTest == StreamTab.Sources, "Search in Sources leaves the episodes for the grid");
                Eq("Sousou no Frieren", box.Text, "with the Romaji title when that is the setting");

                box.Text = "";
                for (int i = 0; i < 40 && !panel.Results.Any(r => r.Title == "Home Show"); i++) Pump(25);
                Ok(panel.Results.Count == 1 && panel.Results[0].Title == "Home Show", "clearing the box brings the source's home grid back");
            }
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern IntPtr SourcesLinkSend(IntPtr h, int msg, IntPtr w, IntPtr l);

        // the built Blend.exe carries its own icon (a dark blue tile)
        static void SourcesLinkExeIcon()
        {
            string exe = null;
            for (var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null && exe == null; d = d.Parent)
            {
                string p = Path.Combine(d.FullName, "src", "bin", "Release", "net48", "Blend.exe");
                if (File.Exists(p)) exe = p;
            }
            Ok(exe != null, "the Release Blend.exe is built");
            if (exe == null) return;
            using (var icon = Icon.ExtractAssociatedIcon(exe))
            using (var b = icon.ToBitmap())
            {
                var tile = b.GetPixel(b.Width / 8, b.Height / 2);
                Ok(tile.A == 255 && tile.B > tile.R, "Blend.exe's icon is Blend's tile, not a blank page");
            }
        }

        static void SourcesLinkIconWindow()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var original = Theme.Accent;
            var st = new Settings { Window = new Rectangle(120, 90, 900, 580), StreamDownloadDir = Path.Combine(sandbox, "sourceslink-downloads") };
            var f = new MainForm(st, null) { PlayerFactory = h => new FakePlayer(), CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show();
                Pump(120);
                Action<string> check = when =>
                {
                    Ok(f.Icon != null, "the window has an icon " + when);
                    foreach (int size in new[] { 0, 1 })        // WM_GETICON: what the taskbar asks the window for
                    {
                        IntPtr h = SourcesLinkSend(f.Handle, 0x7F, (IntPtr)size, IntPtr.Zero);
                        bool drawn = false;
                        if (h != IntPtr.Zero)
                            try { using (var i = Icon.FromHandle(h)) using (var b = i.ToBitmap()) drawn = b.GetPixel(b.Width / 8, b.Height / 2).A == 255; }
                            catch (ArgumentException) { }
                        Ok(drawn, "and its " + (size == 0 ? "small" : "big") + " icon can be drawn " + when);
                    }
                };
                check("after startup");
                foreach (var accent in new[] { Color.FromArgb(255, 92, 158), Color.FromArgb(61, 219, 176), Theme.DefaultAccent })
                {
                    Theme.SetAccent(accent);
                    st.Accent = accent.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(accent);
                    f.ApplySettingsForTest();
                    Pump(40);
                    check("after the accent changes to " + Theme.Hex(accent));
                }
            }
            finally
            {
                f.Close();
                f.Dispose();
                Theme.SetAccent(original);
                KeepAwake.SetOverride = null;
                Pump(40);
            }
        }
    }
}
