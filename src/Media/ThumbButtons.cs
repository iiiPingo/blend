using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Blend
{
    // what the three buttons under the taskbar preview should show
    struct ThumbState
    {
        public bool On, Playing, Prev, Next;
        public override string ToString() => On ? (Playing ? "pause" : "play") + (Prev ? " prev" : "") + (Next ? " next" : "") : "off";
    }

    enum TaskbarProgressMode
    {
        NoProgress = 0x0,   // TBPF_NOPROGRESS
        Normal = 0x2,       // TBPF_NORMAL (green)
        Paused = 0x8,       // TBPF_PAUSED (yellow)
    }

    // Quantized taskbar playback progress state (pure, tested) for 0%-wasted-CPU COM updates.
    struct TaskbarProgressState : IEquatable<TaskbarProgressState>
    {
        public const int Scale = 1000;
        public TaskbarProgressMode Mode;
        public int Value;   // 0..1000 (0 when NoProgress)

        public static TaskbarProgressState Compute(bool enabled, bool hasFile, bool paused, double position, double duration)
        {
            if (!enabled || !hasFile || double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0)
                return new TaskbarProgressState { Mode = TaskbarProgressMode.NoProgress, Value = 0 };
            double pos = double.IsNaN(position) || double.IsInfinity(position) ? 0 : Math.Max(0, Math.Min(duration, position));
            int quantized = (int)Math.Round((pos / duration) * Scale);
            quantized = Math.Max(0, Math.Min(Scale, quantized));
            return new TaskbarProgressState
            {
                Mode = paused ? TaskbarProgressMode.Paused : TaskbarProgressMode.Normal,
                Value = quantized,
            };
        }

        public bool Equals(TaskbarProgressState other) => Mode == other.Mode && Value == other.Value;
        public override bool Equals(object obj) => obj is TaskbarProgressState s && Equals(s);
        public override int GetHashCode() => ((int)Mode << 16) ^ Value;
    }

    // Pure change filter so COM SetProgressValue/SetProgressState is called only when state or quantized value changes.
    sealed class TaskbarProgressThrottle
    {
        bool hasLast;
        TaskbarProgressState last;

        public void Reset() => hasLast = false;

        public bool ShouldUpdate(TaskbarProgressState next)
        {
            if (hasLast && next.Equals(last)) return false;
            last = next;
            hasLast = true;
            return true;
        }
    }

    // Previous, Play/Pause and Next under the taskbar preview (ITaskbarList3 thumbnail toolbar).
    // Windows sends a click as WM_COMMAND with THBN_CLICKED; the buttons must be added again after
    // every "TaskbarButtonCreated" message (the first one, and each Explorer restart).
    sealed class ThumbButtons : IDisposable
    {
        public const int PrevId = 1, PlayId = 2, NextId = 3;
        public const int Clicked = 0x1800;   // THBN_CLICKED, the high word of WM_COMMAND's wParam
        public static readonly int CreatedMessage = RegisterWindowMessage("TaskbarButtonCreated");

        readonly IntPtr hwnd;
        ITaskbarList3 bar;
        bool added;
        ThumbState shown;
        readonly TaskbarProgressThrottle progressThrottle = new TaskbarProgressThrottle();
        IntPtr iPrev, iNext, iPlay, iPause;

        public ThumbButtons(IntPtr hwnd) { this.hwnd = hwnd; }

        // the taskbar button exists (again): add the buttons to it and re-apply playback progress
        public void Create(ThumbState state, TaskbarProgressState? progress = null)
        {
            try
            {
                Release();
                MakeIcons();
                bar = (ITaskbarList3)new TaskbarListCom();
                bar.HrInit();
                var b = Buttons(state);
                Check(bar.ThumbBarAddButtons(hwnd, (uint)b.Length, b), "ThumbBarAddButtons");
                added = true;
                shown = state;
                Log.Note("taskbar buttons: added, showing " + state);
            }
            catch (Exception ex) { added = false; Log.Note("taskbar buttons: could not be added: " + ex.Message); }
            if (progress.HasValue) UpdateProgress(progress.Value);
        }

        public void UpdateProgress(TaskbarProgressState state)
        {
            if (bar == null) return;
            if (!progressThrottle.ShouldUpdate(state)) return;
            try
            {
                if (state.Mode == TaskbarProgressMode.NoProgress)
                {
                    bar.SetProgressState(hwnd, (int)TaskbarProgressMode.NoProgress);
                }
                else
                {
                    bar.SetProgressValue(hwnd, (ulong)state.Value, TaskbarProgressState.Scale);
                    bar.SetProgressState(hwnd, (int)state.Mode);
                }
            }
            catch (Exception ex) { Log.Note("taskbar progress: update failed: " + ex.Message); }
        }

        public void Update(ThumbState state)
        {
            if (!added || state.Equals(shown)) return;
            try
            {
                var b = Buttons(state);
                Check(bar.ThumbBarUpdateButtons(hwnd, (uint)b.Length, b), "ThumbBarUpdateButtons");
                if (state.On != shown.On) Log.Note("taskbar buttons: " + (state.On ? "shown" : "hidden, off in settings"));
                shown = state;
            }
            catch (Exception ex) { added = false; Log.Note("taskbar buttons: update failed: " + ex.Message); }
        }

        THUMBBUTTON[] Buttons(ThumbState s)
        {
            uint hide = s.On ? 0u : THBF_HIDDEN;
            return new[]
            {
                Button(PrevId, iPrev, "Previous", (s.Prev ? 0u : THBF_DISABLED) | hide),
                Button(PlayId, s.Playing ? iPause : iPlay, s.Playing ? "Pause" : "Play", hide),
                Button(NextId, iNext, "Next", (s.Next ? 0u : THBF_DISABLED) | hide),
            };
        }

        static THUMBBUTTON Button(int id, IntPtr icon, string tip, uint flags) =>
            new THUMBBUTTON { dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS, iId = (uint)id, hIcon = icon, szTip = tip, dwFlags = flags };

        static void Check(int hr, string what) { if (hr < 0) throw new COMException(what + " failed", hr); }

        // ---------------------------------------------------------------- the glyphs, drawn at the small-icon size
        void MakeIcons()
        {
            if (iPlay != IntPtr.Zero) return;
            int n = Math.Max(16, GetSystemMetrics(49 /* SM_CXSMICON */));
            // white on the dark taskbar, near-black on the light one
            var c = LightTaskbar() ? Color.FromArgb(32, 32, 32) : Color.White;
            iPrev = Icon(n, c, (g, k) => { Bar(g, c, k, 0.20f); Tri(g, c, k, 0.80f, 0.30f); });
            iNext = Icon(n, c, (g, k) => { Tri(g, c, k, 0.20f, 0.70f); Bar(g, c, k, 0.70f); });
            iPlay = Icon(n, c, (g, k) => Tri(g, c, k, 0.25f, 0.82f));
            iPause = Icon(n, c, (g, k) => { Bar(g, c, k, 0.24f, 0.17f); Bar(g, c, k, 0.59f, 0.17f); });
        }

        static void Bar(Graphics g, Color c, int k, float x, float w = 0.12f)
        {
            using (var b = new SolidBrush(c)) g.FillRectangle(b, x * k, 0.20f * k, w * k, 0.60f * k);
        }

        // a triangle from x0 to x1 (pointing right if x1 > x0)
        static void Tri(Graphics g, Color c, int k, float x0, float x1)
        {
            using (var b = new SolidBrush(c))
                g.FillPolygon(b, new[] { new PointF(x0 * k, 0.18f * k), new PointF(x1 * k, 0.50f * k), new PointF(x0 * k, 0.82f * k) });
        }

        static IntPtr Icon(int n, Color c, Action<Graphics, int> draw)
        {
            using (var bmp = new Bitmap(n, n))
            {
                using (var g = Graphics.FromImage(bmp)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent); draw(g, n); }
                return bmp.GetHicon();
            }
        }

        static bool LightTaskbar()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) return k?.GetValue("SystemUsesLightTheme") is int v && v == 1; }
            catch { return false; }
        }

        void Release()
        {
            if (bar != null) { try { Marshal.ReleaseComObject(bar); } catch { } bar = null; }
            added = false;
            progressThrottle.Reset();
        }

        public void Dispose()
        {
            Release();
            foreach (var h in new[] { iPrev, iNext, iPlay, iPause }) if (h != IntPtr.Zero) DestroyIcon(h);
            iPrev = iNext = iPlay = iPause = IntPtr.Zero;
        }

        // ---------------------------------------------------------------- interop
        const uint THB_ICON = 0x2, THB_TOOLTIP = 0x4, THB_FLAGS = 0x8;
        const uint THBF_DISABLED = 0x1, THBF_HIDDEN = 0x8;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct THUMBBUTTON
        {
            public uint dwMask, iId, iBitmap;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szTip;
            public uint dwFlags;
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        class TaskbarListCom { }

        // vtable order: ITaskbarList, ITaskbarList2, then ITaskbarList3 up to the thumbnail toolbar calls
        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList3
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool full);
            void SetProgressValue(IntPtr hwnd, ulong done, ulong total);
            void SetProgressState(IntPtr hwnd, int flags);
            void RegisterTab(IntPtr tab, IntPtr main);
            void UnregisterTab(IntPtr tab);
            void SetTabOrder(IntPtr tab, IntPtr before);
            void SetTabActive(IntPtr tab, IntPtr main, uint reserved);
            [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint count, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] buttons);
            [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint count, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] buttons);
        }
    }
}
