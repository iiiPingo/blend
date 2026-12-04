namespace Blend
{
    // What the window sees of the mouse on each heartbeat
    struct BarSight
    {
        public bool Over;       // the cursor is on Blend (the video or one of the bars), with nothing lying over it
        public bool Moved;      // and it moved since the last look
        public bool OnBar;      // it rests on a bar that is showing
        public bool Dragging;   // the seek bar, the volume slider or Hold to compare is held (even outside the window)
        public bool Menu;       // a popup is open and the cursor is on it or on Blend
    }

    // When the top and bottom bars show (pure, tested; times in milliseconds). Only these show them: the mouse
    // moving on Blend, resting on a bar, a held slider, or an open popup. Otherwise they leave a moment after the
    // mouse rests, playing or paused, and at once when the cursor leaves Blend.
    sealed class AutoHide
    {
        public static readonly long DefaultIdleMs = (long)System.Math.Round(Settings.DefaultHideDelay * 1000);   // 725 ms
        public long IdleMs = DefaultIdleMs;
        long hideAt;

        public void Clear() => hideAt = 0;

        public bool Visible(long now, BarSight see)
        {
            if (see.Dragging || see.Menu) { hideAt = now + IdleMs; return true; }
            if (!see.Over) { hideAt = 0; return false; }
            if (see.Moved || see.OnBar) { hideAt = now + IdleMs; return true; }
            return now < hideAt;
        }
    }
}
