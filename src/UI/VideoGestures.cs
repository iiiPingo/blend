using System;
using System.Drawing;

namespace Blend
{
    // Mouse on the video (pure, tested; times in milliseconds):
    //   click = play / pause, double click = fullscreen, hold the button = 2x until release,
    //   hold a side button = 2x until release. A short wait keeps single and double clicks apart.
    sealed class VideoGestures
    {
        public const long HoldMs = 350, ClickDelayMs = 220;

        public bool HoldEnabled = true;
        public Size DragSlack = new Size(4, 4);
        public Func<bool> CanDrag = () => false;             // mini-player: dragging the picture moves the window
        public Action Click, DoubleClick, BoostStart, BoostEnd, Drag;

        enum Press { None, Down, Held, SideHeld }
        Press press;
        long downAt, clickDue = -1, clickDoneAt = long.MinValue / 2;
        Point downPoint;

        public bool Boosting => press == Press.Held || press == Press.SideHeld;

        public void LeftDown(long now, Point p, int clicks)
        {
            if (press == Press.SideHeld) return;
            if (clicks >= 2)
            {
                // second half of a double click: drop the waiting click, or take it back if it already ran
                if (clickDue >= 0) clickDue = -1;
                else if (now - clickDoneAt < 1000) Click?.Invoke();
                clickDoneAt = long.MinValue / 2;
                press = Press.None;
                DoubleClick?.Invoke();
                return;
            }
            Flush();
            press = Press.Down;
            downAt = now;
            downPoint = p;
        }

        public void Move(long now, Point p)
        {
            if (press != Press.Down || !CanDrag()) return;
            if (Math.Abs(p.X - downPoint.X) <= DragSlack.Width && Math.Abs(p.Y - downPoint.Y) <= DragSlack.Height) return;
            press = Press.None;
            Drag?.Invoke();
        }

        public void LeftUp(long now)
        {
            if (press == Press.Held) { press = Press.None; BoostEnd?.Invoke(); }
            else if (press == Press.Down) { press = Press.None; clickDue = now + ClickDelayMs; }
        }

        public void SideDown()
        {
            if (!HoldEnabled || Boosting) return;
            press = Press.SideHeld;
            BoostStart?.Invoke();
        }

        public void SideUp()
        {
            if (press != Press.SideHeld) return;
            press = Press.None;
            BoostEnd?.Invoke();
        }

        public void Tick(long now)
        {
            if (press == Press.Down && HoldEnabled && now - downAt >= HoldMs) { press = Press.Held; BoostStart?.Invoke(); }
            if (clickDue >= 0 && now >= clickDue) { clickDue = -1; clickDoneAt = now; Click?.Invoke(); }
        }

        // capture lost or window deactivated: never stay stuck at 2x
        public void Cancel()
        {
            bool was = Boosting;
            press = Press.None;
            if (was) BoostEnd?.Invoke();
        }

        void Flush()
        {
            if (clickDue < 0) return;
            clickDue = -1;
            Click?.Invoke();
        }

        // a click is waiting or a button is down (the window keeps its fast timer running)
        public bool Busy => press != Press.None || clickDue >= 0;
    }

    // Temporary 2x: remembers what the player was doing and puts it back.
    sealed class SpeedBoost
    {
        public const double Rate = 2;
        IPlayer player;
        string speed;
        bool wasPaused;

        public bool Active => player != null;

        public bool Begin(IPlayer p)
        {
            if (player != null || p == null || !p.State.HasFile || p.State.Eof) return false;
            player = p;
            speed = p.State.Speed.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            wasPaused = p.State.Paused;
            p.Set("speed", Rate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (wasPaused) p.Set("pause", "no");
            return true;
        }

        public void End()
        {
            var p = player;
            if (p == null) return;
            player = null;
            p.Set("speed", speed);
            if (wasPaused) p.Set("pause", "yes");
        }
    }
}
