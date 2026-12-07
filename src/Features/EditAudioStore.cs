using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Blend
{
    // Lightweight per-video store for editor audio edits (%APPDATA%\Blend\editaudio.ini).
    // Capped at 200 entries (newest first), atomic temp-then-replace writes, and safe against
    // missing or corrupt files. Never logs user file paths to crash.log.
    sealed class EditAudioStore
    {
        public const int MaxEntries = 200;

        sealed class SavedLayer
        {
            public bool External;
            public int StreamIndex;
            public string FilePath;
            public double StartOffsetSec;
            public double TrimStartSec;
            public double TrimEndSec;
            public double SourceDurationSec;
            public bool Muted;
            public bool Solo;
            public double Gain = EditAudio.DefaultGain;
            public readonly List<AudioEnvelopePoint> Envelope = new List<AudioEnvelopePoint>();
        }

        sealed class Entry
        {
            public string Key;
            public long UpdatedTicks;
            public double DurationSec;
            public readonly List<SavedLayer> Layers = new List<SavedLayer>();
            public readonly List<KeyValuePair<int, double>> SectionGains = new List<KeyValuePair<int, double>>();
        }

        readonly string storePath;
        readonly object gate = new object();
        readonly List<Entry> entries = new List<Entry>();
        bool loaded;

        public EditAudioStore(string filePath = null)
        {
            storePath = filePath;
        }

        string ResolvePath => string.IsNullOrEmpty(storePath) ? Paths.EditAudio : storePath;

        public int EntryCount
        {
            get
            {
                lock (gate)
                {
                    EnsureLoaded();
                    return entries.Count;
                }
            }
        }

        public static string NormalizeKey(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath)) return null;
            string p = videoPath.Trim();
            try { p = Path.GetFullPath(p); } catch { }
            return p.ToLowerInvariant();
        }

        public void Save(string videoPath, double durationSec, EditAudio audio, IReadOnlyList<EditSegment> segments = null)
        {
            string key = NormalizeKey(videoPath);
            if (string.IsNullOrEmpty(key) || audio == null) return;

            lock (gate)
            {
                EnsureLoaded();
                if (!audio.HasCustomAudioEdits)
                {
                    if (RemoveLocked(key)) PersistLocked();
                    return;
                }

                var entry = new Entry
                {
                    Key = key,
                    UpdatedTicks = DateTime.UtcNow.Ticks,
                    DurationSec = durationSec > 0 && !double.IsNaN(durationSec) && !double.IsInfinity(durationSec) ? durationSec : 0,
                };

                foreach (var l in audio.Layers)
                {
                    if (l == null) continue;
                    var sl = new SavedLayer
                    {
                        External = l.Kind == AudioLayerKind.External,
                        StreamIndex = l.EmbeddedStreamIndex,
                        FilePath = l.FilePath,
                        StartOffsetSec = l.StartOffsetSec,
                        TrimStartSec = l.TrimStartSec,
                        TrimEndSec = l.TrimEndSec,
                        SourceDurationSec = l.SourceDurationSec,
                        Muted = l.Muted,
                        Solo = l.Solo,
                        Gain = EditAudio.ClampGain(l.Gain),
                    };
                    foreach (var pt in l.Envelope)
                        sl.Envelope.Add(pt.Clone());
                    entry.Layers.Add(sl);
                }

                if (segments != null && segments.Count > 0)
                {
                    for (int i = 0; i < segments.Count; i++)
                    {
                        var seg = segments[i];
                        if (seg == null) continue;
                        double sg = audio.GetSectionGain(seg.Id);
                        if (Math.Abs(sg - EditAudio.DefaultGain) > 1e-4)
                            entry.SectionGains.Add(new KeyValuePair<int, double>(i, sg));
                    }
                }
                else
                {
                    foreach (var kv in audio.SectionGains)
                        if (Math.Abs(kv.Value - EditAudio.DefaultGain) > 1e-4)
                            entry.SectionGains.Add(new KeyValuePair<int, double>(kv.Key, EditAudio.ClampGain(kv.Value)));
                }

                entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
                entries.Insert(0, entry);
                if (entries.Count > MaxEntries)
                    entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);

                PersistLocked();
            }
        }

        public bool Remove(string videoPath)
        {
            string key = NormalizeKey(videoPath);
            if (string.IsNullOrEmpty(key)) return false;
            lock (gate)
            {
                EnsureLoaded();
                if (!RemoveLocked(key)) return false;
                PersistLocked();
                return true;
            }
        }

        public bool TryRestore(
            string videoPath,
            double durationSec,
            EditAudio target,
            IReadOnlyList<EditSegment> segments = null,
            Func<string, bool> fileExists = null)
        {
            string key = NormalizeKey(videoPath);
            if (string.IsNullOrEmpty(key) || target == null) return false;

            Entry found;
            lock (gate)
            {
                EnsureLoaded();
                found = entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.Ordinal));
            }
            if (found == null) return false;
            if (found.DurationSec > 0.5 && durationSec > 0.5 && Math.Abs(found.DurationSec - durationSec) > 2.0)
                return false;

            var exists = fileExists ?? File.Exists;
            bool restoredAny = false;

            // Apply embedded layers by stream index
            foreach (var sl in found.Layers)
            {
                if (!sl.External)
                {
                    var emb = target.Layers.FirstOrDefault(l => l.Kind == AudioLayerKind.Embedded && l.EmbeddedStreamIndex == sl.StreamIndex);
                    if (emb == null) continue;
                    emb.Muted = sl.Muted;
                    emb.Solo = sl.Solo;
                    emb.Gain = EditAudio.ClampGain(sl.Gain);
                    emb.Envelope.Clear();
                    foreach (var pt in sl.Envelope)
                        emb.AddOrUpdatePoint(pt.TimeSec, pt.Gain, mergeToleranceSec: 0.001);
                    if (emb.Muted || emb.Solo || Math.Abs(emb.Gain - EditAudio.DefaultGain) > 1e-4 || emb.HasEnvelopeEdits)
                        restoredAny = true;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(sl.FilePath)) continue;
                    bool ok;
                    try { ok = exists(sl.FilePath); } catch { ok = false; }
                    if (!ok) continue;

                    var added = target.AddExternalLayer(
                        sl.FilePath,
                        sl.StartOffsetSec,
                        sl.TrimStartSec,
                        sl.TrimEndSec,
                        sl.SourceDurationSec);
                    if (added == null) continue;
                    added.Muted = sl.Muted;
                    added.Solo = sl.Solo;
                    added.Gain = EditAudio.ClampGain(sl.Gain);
                    foreach (var pt in sl.Envelope)
                        added.AddOrUpdatePoint(pt.TimeSec, pt.Gain, mergeToleranceSec: 0.001);
                    restoredAny = true;
                }
            }

            // Apply section gains if segments match
            if (found.SectionGains.Count > 0 && segments != null && segments.Count > 0)
            {
                foreach (var kv in found.SectionGains)
                {
                    if (kv.Key >= 0 && kv.Key < segments.Count && segments[kv.Key] != null)
                    {
                        if (target.SetSectionGain(segments[kv.Key].Id, kv.Value))
                            restoredAny = true;
                    }
                }
            }

            return restoredAny;
        }

        bool RemoveLocked(string key) =>
            entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal)) > 0;

        void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            entries.Clear();
            string path = ResolvePath;
            try
            {
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                Entry cur = null;
                foreach (string raw in lines)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string line = raw.Trim();
                    if (line.StartsWith("#") || line.StartsWith(";")) continue;
                    if (line == "[entry]")
                    {
                        cur = new Entry();
                        entries.Add(cur);
                        continue;
                    }
                    if (cur == null) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1);
                    switch (k)
                    {
                        case "key": cur.Key = Unescape(v); break;
                        case "ticks": long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cur.UpdatedTicks); break;
                        case "dur": double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out cur.DurationSec); break;
                        case "emb":
                            var emb = ParseLayer(v, external: false);
                            if (emb != null) cur.Layers.Add(emb);
                            break;
                        case "ext":
                            var ext = ParseLayer(v, external: true);
                            if (ext != null) cur.Layers.Add(ext);
                            break;
                        case "sec":
                            ParseSectionGains(v, cur.SectionGains);
                            break;
                    }
                }
                entries.RemoveAll(e => string.IsNullOrEmpty(e.Key));
                entries.Sort((a, b) => b.UpdatedTicks.CompareTo(a.UpdatedTicks));
                if (entries.Count > MaxEntries)
                    entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
            }
            catch
            {
                entries.Clear();
            }
        }

        void PersistLocked()
        {
            string path = ResolvePath;
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.AppendLine("# Blend per-file editor audio edits");
                foreach (var e in entries)
                {
                    sb.AppendLine("[entry]");
                    sb.Append("key=").AppendLine(Escape(e.Key));
                    sb.Append("ticks=").AppendLine(e.UpdatedTicks.ToString(CultureInfo.InvariantCulture));
                    sb.Append("dur=").AppendLine(Fmt(e.DurationSec));
                    foreach (var l in e.Layers)
                    {
                        if (!l.External)
                        {
                            sb.Append("emb=")
                              .Append(l.StreamIndex.ToString(CultureInfo.InvariantCulture)).Append('|')
                              .Append(l.Muted ? "1" : "0").Append('|')
                              .Append(l.Solo ? "1" : "0").Append('|')
                              .Append(Fmt(l.Gain)).Append('|')
                              .AppendLine(FormatEnvelope(l.Envelope));
                        }
                        else
                        {
                            sb.Append("ext=")
                              .Append(Escape(l.FilePath)).Append('|')
                              .Append(Fmt(l.StartOffsetSec)).Append('|')
                              .Append(Fmt(l.TrimStartSec)).Append('|')
                              .Append(Fmt(l.TrimEndSec)).Append('|')
                              .Append(Fmt(l.SourceDurationSec)).Append('|')
                              .Append(l.Muted ? "1" : "0").Append('|')
                              .Append(l.Solo ? "1" : "0").Append('|')
                              .Append(Fmt(l.Gain)).Append('|')
                              .AppendLine(FormatEnvelope(l.Envelope));
                        }
                    }
                    if (e.SectionGains.Count > 0)
                    {
                        sb.Append("sec=")
                          .AppendLine(string.Join(",", e.SectionGains.Select(kv => kv.Key.ToString(CultureInfo.InvariantCulture) + ":" + Fmt(kv.Value))));
                    }
                }

                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                // Swallow I/O errors without logging private video file paths to crash.log.
            }
        }

        static SavedLayer ParseLayer(string raw, bool external)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string[] parts = raw.Split('|');
            if (!external)
            {
                if (parts.Length < 4) return null;
                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return null;
                var sl = new SavedLayer
                {
                    External = false,
                    StreamIndex = Math.Max(0, idx),
                    Muted = parts[1] == "1",
                    Solo = parts[2] == "1",
                    Gain = double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double g) ? EditAudio.ClampGain(g) : EditAudio.DefaultGain,
                };
                if (parts.Length >= 5) ParseEnvelope(parts[4], sl.Envelope);
                return sl;
            }
            else
            {
                if (parts.Length < 8) return null;
                string fp = Unescape(parts[0]);
                if (string.IsNullOrWhiteSpace(fp)) return null;
                var sl = new SavedLayer
                {
                    External = true,
                    FilePath = fp,
                    StartOffsetSec = ParseDbl(parts[1], 0),
                    TrimStartSec = ParseDbl(parts[2], 0),
                    TrimEndSec = ParseDbl(parts[3], 0),
                    SourceDurationSec = ParseDbl(parts[4], 0),
                    Muted = parts[5] == "1",
                    Solo = parts[6] == "1",
                    Gain = EditAudio.ClampGain(ParseDbl(parts[7], EditAudio.DefaultGain)),
                };
                if (parts.Length >= 9) ParseEnvelope(parts[8], sl.Envelope);
                return sl;
            }
        }

        static string FormatEnvelope(List<AudioEnvelopePoint> pts)
        {
            if (pts == null || pts.Count == 0) return "";
            return string.Join(",", pts.Select(p => Fmt(p.TimeSec) + ":" + Fmt(p.Gain)));
        }

        static void ParseEnvelope(string raw, List<AudioEnvelopePoint> dest)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string tok in raw.Split(','))
            {
                int col = tok.IndexOf(':');
                if (col <= 0) continue;
                if (double.TryParse(tok.Substring(0, col), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) &&
                    double.TryParse(tok.Substring(col + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double g))
                {
                    dest.Add(new AudioEnvelopePoint { TimeSec = Math.Max(0, t), Gain = EditAudio.ClampGain(g) });
                }
            }
        }

        static void ParseSectionGains(string raw, List<KeyValuePair<int, double>> dest)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string tok in raw.Split(','))
            {
                int col = tok.IndexOf(':');
                if (col <= 0) continue;
                if (int.TryParse(tok.Substring(0, col), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) &&
                    double.TryParse(tok.Substring(col + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double g))
                {
                    dest.Add(new KeyValuePair<int, double>(idx, EditAudio.ClampGain(g)));
                }
            }
        }

        static double ParseDbl(string s, double fallback) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) && !double.IsInfinity(v) ? v : fallback;

        static string Fmt(double v) => Math.Abs(v) < 1e-6 ? "0" : v.ToString("0.####", CultureInfo.InvariantCulture);

        static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("|", "\\p").Replace("\r", "").Replace("\n", "");
        }

        static string Unescape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char next = s[++i];
                    sb.Append(next == 'p' ? '|' : next);
                }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }
    }
}
