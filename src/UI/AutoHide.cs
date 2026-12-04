namespace Blend
{
    // When the top and bottom bars show (pure, tested; times in milliseconds).
    // They stay while something needs them, otherwise they leave shortly after the mouse rests.
    sealed class AutoHide
    {
        public const long IdleMs = 2400, LeaveMs = 350;
        long hideAt;

        // mouse moved over Blend, or a key did something worth showing
        public void Activity(long now) => hideAt = now + IdleMs;

        // the mouse left the window
        public void Left(long now) { if (hideAt > now + LeaveMs) hideAt = now + LeaveMs; }

        public void Clear() => hideAt = 0;

        // hold: no video, paused, a popup is open, the mouse rests on a bar, or a slider is being dragged
        public bool Visible(long now, bool hold)
        {
            if (hold) { if (hideAt < now + LeaveMs) hideAt = now + LeaveMs; return true; }
            return now < hideAt;
        }
    }
}
