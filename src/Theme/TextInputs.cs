using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Blend
{
    // Shared shortcuts and animated focus/hover field chrome for single-line WinForms TextBoxes in Blend:
    // fixes Ctrl+Backspace inserting 0x7F (DEL) empty boxes, adds Ctrl+Delete word deletion,
    // suppresses the system beep on Ctrl+A / Ctrl+Backspace / Ctrl+Delete, and drives smooth focus/hover glow.
    static class TextInputs
    {
        const int WM_CHAR = 0x0102;
        static readonly ConditionalWeakTable<TextBox, DelCharFilter> Attached = new ConditionalWeakTable<TextBox, DelCharFilter>();

        public static float FocusAmount(TextBox box)
        {
            if (box == null) return 0f;
            if (Attached.TryGetValue(box, out var filter)) return filter.FocusT;
            return box.Focused ? 1f : 0f;
        }

        public static float HoverAmount(TextBox box)
        {
            if (box == null) return 0f;
            if (Attached.TryGetValue(box, out var filter)) return filter.HoverT;
            return 0f;
        }

        public static void DrawFieldChrome(Graphics g, TextBox box, Rectangle bounds, float radius, float scale, float extraHoverT = 0f)
        {
            float focusT = FocusAmount(box);
            float hoverT = Math.Max(HoverAmount(box), extraHoverT);
            Surface.DrawRecessedField(g, bounds, radius, scale, hoverT, focusT);
        }

        public static TextBox Enhance(TextBox box)
        {
            if (box == null) return null;
            if (Attached.TryGetValue(box, out _)) return box;

            var filter = new DelCharFilter(box);
            Attached.Add(box, filter);

            box.KeyDown += OnKeyDown;
            box.KeyPress += OnKeyPress;
            box.GotFocus += OnFocusChanged;
            box.LostFocus += OnFocusChanged;
            box.MouseEnter += OnMouseEnter;
            box.MouseLeave += OnMouseLeave;
            return box;
        }

        static void OnFocusChanged(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var filter)) return;
            float target = box.Focused ? 1f : 0f;
            Motion.To(box, "focus", filter.FocusT, target, Motion.HoverMs, v =>
            {
                filter.FocusT = v;
                var p = box.Parent;
                if (p != null && !p.IsDisposed) p.Invalidate();
            }, Motion.EaseOut, allowHidden: true);
        }

        static void OnMouseEnter(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var filter)) return;
            Motion.To(box, "hover", filter.HoverT, 1f, Motion.HoverMs, v =>
            {
                filter.HoverT = v;
                var p = box.Parent;
                if (p != null && !p.IsDisposed) p.Invalidate();
            }, Motion.EaseOut, allowHidden: true);
        }

        static void OnMouseLeave(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var filter)) return;
            Motion.To(box, "hover", filter.HoverT, 0f, Motion.HoverMs, v =>
            {
                filter.HoverT = v;
                var p = box.Parent;
                if (p != null && !p.IsDisposed) p.Invalidate();
            }, Motion.EaseOut, allowHidden: true);
        }

        static void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!(sender is TextBox box)) return;
            if ((e.Modifiers & (Keys.Control | Keys.Alt | Keys.Shift)) != Keys.Control) return;

            if (e.KeyCode == Keys.Back)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (box.ReadOnly) return;
                var next = DeletePrevWord(box.Text, box.SelectionStart, box.SelectionLength);
                if (next.Text != box.Text || next.Caret != box.SelectionStart || box.SelectionLength != 0)
                {
                    box.Text = next.Text;
                    box.SelectionStart = next.Caret;
                    box.SelectionLength = 0;
                }
            }
            else if (e.KeyCode == Keys.Delete)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (box.ReadOnly) return;
                var next = DeleteNextWord(box.Text, box.SelectionStart, box.SelectionLength);
                if (next.Text != box.Text || next.Caret != box.SelectionStart || box.SelectionLength != 0)
                {
                    box.Text = next.Text;
                    box.SelectionStart = next.Caret;
                    box.SelectionLength = 0;
                }
            }
            else if (e.KeyCode == Keys.A)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                box.SelectAll();
            }
        }

        static void OnKeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == '\x7f') e.Handled = true;
        }

        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        public static (string Text, int Caret) DeletePrevWord(string text, int selStart, int selLen)
        {
            text = text ?? "";
            int start = Math.Max(0, Math.Min(text.Length, selStart));
            int len = Math.Max(0, Math.Min(text.Length - start, selLen));
            if (len > 0) return (text.Remove(start, len), start);
            if (start == 0) return (text, 0);

            int i = start;
            while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
            if (i > 0)
            {
                if (IsWordChar(text[i - 1]))
                {
                    while (i > 0 && IsWordChar(text[i - 1])) i--;
                }
                else
                {
                    while (i > 0 && !char.IsWhiteSpace(text[i - 1]) && !IsWordChar(text[i - 1])) i--;
                }
            }
            return (text.Remove(i, start - i), i);
        }

        public static (string Text, int Caret) DeleteNextWord(string text, int selStart, int selLen)
        {
            text = text ?? "";
            int start = Math.Max(0, Math.Min(text.Length, selStart));
            int len = Math.Max(0, Math.Min(text.Length - start, selLen));
            if (len > 0) return (text.Remove(start, len), start);
            if (start >= text.Length) return (text, start);

            int i = start;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i < text.Length)
            {
                if (IsWordChar(text[i]))
                {
                    while (i < text.Length && IsWordChar(text[i])) i++;
                }
                else
                {
                    while (i < text.Length && !char.IsWhiteSpace(text[i]) && !IsWordChar(text[i])) i++;
                }
            }
            return (text.Remove(start, i - start), start);
        }

        sealed class DelCharFilter : NativeWindow
        {
            readonly TextBox box;
            public float FocusT;
            public float HoverT;

            public DelCharFilter(TextBox target)
            {
                box = target;
                FocusT = target.Focused ? 1f : 0f;
                box.HandleCreated += OnHandleCreated;
                box.HandleDestroyed += OnHandleDestroyed;
                box.Disposed += OnDisposed;
                if (box.IsHandleCreated) AssignHandle(box.Handle);
            }

            void OnHandleCreated(object sender, EventArgs e)
            {
                if (Handle == IntPtr.Zero && box.IsHandleCreated)
                    AssignHandle(box.Handle);
            }

            void OnHandleDestroyed(object sender, EventArgs e)
            {
                if (Handle != IntPtr.Zero) ReleaseHandle();
            }

            void OnDisposed(object sender, EventArgs e)
            {
                Motion.Cancel(box);
                box.HandleCreated -= OnHandleCreated;
                box.HandleDestroyed -= OnHandleDestroyed;
                box.Disposed -= OnDisposed;
                box.MouseEnter -= OnMouseEnter;
                box.MouseLeave -= OnMouseLeave;
                if (Handle != IntPtr.Zero) ReleaseHandle();
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_CHAR && (int)m.WParam == 0x7F) return;
                base.WndProc(ref m);
            }
        }
    }
}
