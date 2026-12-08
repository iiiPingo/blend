using System;
using System.Windows.Forms;

namespace Blend
{
    // Mouse buttons 4 and 5 as shortcuts. The bars, popups and the video are separate windows, so the click is caught
    // before it reaches any of them. A button with no shortcut is let through untouched: holding it for 2x still works.
    sealed class SideButtonFilter : IMessageFilter
    {
        const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
        const uint GA_ROOTOWNER = 3;

        readonly Form owner;
        readonly Func<Keys, bool> handle;        // the shortcut for this key, true when one ran
        readonly bool[] swallowUp = new bool[3];

        public SideButtonFilter(Form owner, Func<Keys, bool> handle)
        {
            this.owner = owner;
            this.handle = handle;
        }

        // the window is the player, or one of its bars and popups (owned by it)
        bool Ours(IntPtr hwnd) => owner.IsHandleCreated && hwnd != IntPtr.Zero && (hwnd == owner.Handle || Native.GetAncestor(hwnd, GA_ROOTOWNER) == owner.Handle);

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_XBUTTONDOWN && m.Msg != WM_XBUTTONUP) return false;
            int which = (int)(((long)m.WParam >> 16) & 0xFFFF);     // 1 = Mouse 4, 2 = Mouse 5
            if (which < 1 || which > 2) return false;
            if (m.Msg == WM_XBUTTONUP)
            {
                if (!swallowUp[which]) return false;
                swallowUp[which] = false;
                return true;
            }
            if (!Ours(m.HWnd)) return false;
            var active = Form.ActiveForm;
            if (active != null && active != owner) return false;      // Settings, a dialog or another window of ours is in front
            if (!handle(ShortcutMap.FromMouse(which == 1 ? MouseButtons.XButton1 : MouseButtons.XButton2) | Control.ModifierKeys)) return false;
            swallowUp[which] = true;
            return true;
        }
    }
}
