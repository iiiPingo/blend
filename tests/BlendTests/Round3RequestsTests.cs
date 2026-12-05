using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // blend-round-3-requests.md: Discord buttons, the poster, and the MAL and AniList tutorials
    static partial class Test
    {
        static List<Dictionary<string, object>> ButtonsOf(string json)
        {
            var act = MiniJson.Obj(MiniJson.Obj(MiniJson.Parse(json) as Dictionary<string, object>, "args"), "activity");
            return act != null && act.TryGetValue("buttons", out var b) && b is List<object> l ? l.OfType<Dictionary<string, object>>().ToList() : new List<Dictionary<string, object>>();
        }

        static IEnumerable<Control> AllControls(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(AllControls(x)));

        static void Round3Requests_()
        {
            long t0 = 1_800_000_000;

            // ---- 1. the Minibar button is always there; the anime page is the second
            var paused = new DiscordCard { Active = true, Title = "Real Girl", Episode = 1, Paused = true, Position = 228, Duration = 1370 };
            var b1 = ButtonsOf(DiscordRpc.BuildActivityJson(1, paused, t0, "n"));
            Ok(b1.Count == 1 && MiniJson.Str(b1[0], "label") == "Get Minibar" && MiniJson.Str(b1[0], "url") == "https://iiipingo.dev/", "1: not identified and paused: the Minibar button alone");
            var withPage = new DiscordCard { Active = true, Title = "Real Girl", Episode = 1, AnimePage = "https://myanimelist.net/anime/36793" };
            var b2 = ButtonsOf(DiscordRpc.BuildActivityJson(1, withPage, t0, "n"));
            Ok(b2.Count == 2 && MiniJson.Str(b2[0], "label") == "Get Minibar" && MiniJson.Str(b2[1], "url") == "https://myanimelist.net/anime/36793", "1: Minibar first, the anime page second");
            Ok(b2.All(b => MiniJson.Str(b, "label").Length is int n && n > 0 && n <= 32 && MiniJson.Str(b, "url").StartsWith("https://")), "1: labels 1-32 characters, https links (Discord drops the list otherwise)");

            // Discord's real answer (captured from the running Discord) says what it kept
            const string accepted = "{\"cmd\":\"SET_ACTIVITY\",\"data\":{\"type\":3,\"details\":\"Real Girl\",\"name\":\"Blend\",\"buttons\":[\"Get Blend\",\"View on MyAnimeList\"],\"metadata\":{\"button_urls\":[\"https://iiipingo.dev/\",\"https://myanimelist.net/anime/36793\"]}},\"evt\":null,\"nonce\":\"probe1\"}";
            Eq("accepted, buttons: Get Blend, View on MyAnimeList", DiscordRpc.ReplySummary(accepted), "1: the log says Discord kept the buttons");
            Eq("refused: 4000 child \"activity\" fails", DiscordRpc.ReplySummary("{\"cmd\":\"SET_ACTIVITY\",\"data\":{\"code\":4000,\"message\":\"child \\\"activity\\\" fails\"},\"evt\":\"ERROR\",\"nonce\":\"x\"}"), "1: or that it refused the update");

            // through the real window, with an old settings.ini that turned all buttons off
            string ini = Path.Combine(sandbox, "r3req-settings.ini");
            File.WriteAllText(ini, "discordrpc=1\ndiscordbuttons=0\ndiscordlink=mal\n");
            var st = Settings.Load(ini);
            string dir = TempFolder("r3req-Toradora");
            string ep5 = Path.Combine(dir, "Toradora - 05.mkv");
            Touch(ep5);
            FakePlayer fp = null;
            var rpc = new DiscordRpc(false);
            rpc.SetEnabled(true);
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                f.DiscordForTest = rpc;
                f.AniSkipForTest.PostOverride = (u, body, c) => ToradoraAniList;
                f.AniSkipForTest.FetchOverride = (u, c) => u.Contains("aniskip") ? "{\"found\":false,\"results\":[]}" : null;
                f.Show();
                Pump(80);
                fp.State.Duration = 1374; fp.State.Position = 60; fp.State.Paused = true;
                f.Open(ep5);
                var w = System.Diagnostics.Stopwatch.StartNew();
                while (rpc.WantedForTest.AnimePage == null && w.ElapsedMilliseconds < 3000) { fp.RaiseState(); Pump(20); }
                var bw = ButtonsOf(DiscordRpc.BuildActivityJson(1, rpc.WantedForTest, t0, "n"));
                Ok(bw.Count == 2 && MiniJson.Str(bw[0], "label") == "Get Minibar" && MiniJson.Str(bw[1], "url") == "https://myanimelist.net/anime/4224", "1: real window, paused, old buttons=0: Minibar plus the MAL page (" + bw.Count + ")");
            }
            rpc.Dispose();
            string saved = File.ReadAllText(SaveTo(st));
            Ok(!saved.Contains("discordbuttons"), "1: the turn-all-buttons-off setting is gone");

            // ---- 2. the tall cover at full size, sent unchanged
            Ok(AniSkipService.AniListFields.Contains("extraLarge"), "2: AniList is asked for the extraLarge cover");
            var big = AniSkipService.ParseAniListResults("{\"data\":{\"Page\":{\"media\":[{\"id\":100526,\"idMal\":36793,\"format\":\"TV\",\"episodes\":12,\"coverImage\":{\"large\":\"https://s4.anilist.co/file/anilistcdn/media/anime/cover/medium/bx100526-Hw6U34Hw2TDb.jpg\",\"extraLarge\":\"https://s4.anilist.co/file/anilistcdn/media/anime/cover/large/bx100526-Hw6U34Hw2TDb.jpg\"},\"title\":{\"romaji\":\"3D Kanojo: Real Girl\",\"english\":\"Real Girl\",\"native\":null},\"synonyms\":[]}]}}}")[0];
            Eq("https://s4.anilist.co/file/anilistcdn/media/anime/cover/large/bx100526-Hw6U34Hw2TDb.jpg", big.CoverUrl, "2: the 460x653 poster is kept");
            Eq("https://s4.anilist.co/file/anilistcdn/media/anime/cover/large/bx100526-Hw6U34Hw2TDb.jpg", DiscordRpc.PosterUrl("https://s4.anilist.co/file/anilistcdn/media/anime/cover/medium/bx100526-Hw6U34Hw2TDb.jpg"), "2: a folder matched earlier sends the big poster too");

            // ---- 3 and 4. the tutorials in the Connect windows, with the values the sign-in code uses
            Eq("abc", MalTracker.CodeFrom(MalTracker.RedirectUrl + "/?code=abc&state=blend"), "3: the MAL redirect address is what Blend reads the code from");
            Ok(!MalTracker.SignInUrl("1", "v").Contains("redirect_uri") && !MalTracker.SignInUrl("1", "v").Contains("secret"), "3: MAL sign-in uses the app's one redirect URL and no secret");
            Ok(MalTracker.Description.Length >= 50 && MalTracker.Description.Length <= 500 && MalTracker.Description.All(c => char.IsLetter(c) || c == ' '), "3: the ready description fits MAL's rules");
            var ss = new Settings();
            using (var sf = new SettingsForm(1f, ss, () => false, _ => { }, () => { }))
            {
                foreach (var t in new Tracker[] { new MalTracker { Vault = new TokenVault(Path.Combine(sandbox, "r3req.dat")) }, new AniListTracker { Vault = new TokenVault(Path.Combine(sandbox, "r3req.dat")) } })
                {
                    bool mal = t is MalTracker;
                    bool opened = false;
                    sf.ConnectShownForTest = shown =>
                    {
                        opened = true;
                        var connect = shown as TrackerConnectForm;
                        Ok(connect != null, (mal ? "3" : "4") + ": modern TrackerConnectForm opens");
                        shown.StartPosition = FormStartPosition.Manual; shown.Location = new Point(40, 40);
                        shown.Show(); Pump(30);
                        Eq(0, AllControls(shown).OfType<TextBox>().Count(x => x.Multiline), (mal ? "3" : "4") + ": no giant multiline TextBox in Connect window");
                        Ok(AllControls(shown).Where(x => x.Visible).All(x => x.Bottom <= shown.ClientSize.Height && x.Right <= shown.ClientSize.Width), (mal ? "3" : "4") + ": every control fits in Connect window");

                        string copied = null;
                        sf.CopyTextForTest = text => copied = text;
                        using (var guide = new TrackerGuideForm(1f, !mal, text => copied = text) { StartPosition = FormStartPosition.Manual, Location = new Point(60, 60) })
                        {
                            guide.Show(); Pump(30);
                            string all = guide.GuideText;
                            string redirect = mal ? MalTracker.RedirectUrl : AniListTracker.RedirectUrl;
                            var want = mal
                                ? new[] { "https://myanimelist.net/apiconfig", "Create ID", "App Type", "other", "App Redirect URL", redirect, "non-commercial", "hobbyist", "agreement box yourself", "Client ID", "no Client Secret", "Common fixes" }
                                : new[] { "https://anilist.co/settings/developer", "Create New Application", redirect, "Client ID", "Client Secret", "one year", "can't be deleted", "Common fixes" };
                            var missing = want.Where(x => all.IndexOf(x, StringComparison.Ordinal) < 0).ToList();
                            Ok(missing.Count == 0, (mal ? "3" : "4") + ": the Guide sheet has all steps and fixes (missing: " + string.Join(", ", missing) + ")");
                            Eq(0, AllControls(guide).OfType<TextBox>().Count(), (mal ? "3" : "4") + ": Guide sheet has zero native TextBoxes or scrollbars");
                            Ok(guide.Hits.ContainsKey("copy:redirect"), (mal ? "3" : "4") + ": Guide has Redirect URL Copy button");
                            guide.Press("copy:redirect");
                            Eq(redirect, copied, (mal ? "3" : "4") + ": Copy puts the exact redirect URL on the clipboard");
                            if (mal)
                            {
                                Ok(guide.Hits.ContainsKey("copy:desc"), "3: Guide has App Description Copy button");
                                guide.Press("copy:desc");
                                Eq(MalTracker.Description, copied, "3: and the description");
                            }
                            guide.Hide();
                        }
                        shown.Hide();
                    };
                    sf.ConnectForTest(t);
                    Ok(opened, (mal ? "3" : "4") + ": the Connect window opens");
                }
            }

            // 4. an AniList token that stopped working says to reconnect
            var vault = new TokenVault(Path.Combine(sandbox, "r3req-sync.dat"));
            vault.Set("anilist", new TrackerToken { Access = "old" });
            var sync = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "r3req-queue.ini"));
            sync.Get("anilist").Http = (m, u, b, a) => throw new TrackerAuthExpired("AniList: Invalid token");
            var o = sync.SyncAsync(new JikanCandidate { AniListId = 4224, Episodes = 25 }, 5, @"C:\Anime\Toradora", CancellationToken.None).GetAwaiter().GetResult();
            Ok(o.Failed.Count == 1 && o.Failed[0].Contains("reconnect in Settings > Tracking"), "4: an expired sign-in asks to reconnect (" + string.Join(",", o.Failed) + ")");
        }
    }
}
