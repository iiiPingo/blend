using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Blend
{
    readonly struct TextSnapshot
    {
        public readonly string Text;
        public readonly int Caret;
        public readonly int SelectionLength;

        public TextSnapshot(string text, int caret, int selectionLength)
        {
            Text = text ?? "";
            Caret = Math.Max(0, Math.Min(Text.Length, caret));
            SelectionLength = Math.Max(0, Math.Min(Text.Length - Caret, selectionLength));
        }
    }

    // Lightweight multi-step undo/redo history for single-line TextBoxes (up to 80 states).
    // Coalesces rapid consecutive typing into word/pause bursts while snapshotting immediately
    // before Ctrl+Backspace, Ctrl+Delete, Paste, Cut, or bulk replacement.
    sealed class TextUndoHistory
    {
        public const int MaxStates = 80;
        public const long CoalesceMs = 500;

        readonly List<TextSnapshot> undo = new List<TextSnapshot>();
        readonly List<TextSnapshot> redo = new List<TextSnapshot>();
        TextSnapshot current;
        long lastEditMs;
        int lastDeltaSign;
        bool lastWasSeparator;

        public TextUndoHistory(string initialText = "", int caret = 0, int selLen = 0)
        {
            current = new TextSnapshot(initialText, caret, selLen);
        }

        public TextSnapshot Current => current;
        public int UndoCount => undo.Count;
        public int RedoCount => redo.Count;
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

        public void Reset(string text, int caret = 0, int selLen = 0)
        {
            undo.Clear();
            redo.Clear();
            current = new TextSnapshot(text, caret, selLen);
            lastEditMs = 0;
            lastDeltaSign = 0;
            lastWasSeparator = false;
        }

        public void RecordChange(string newText, int newCaret, int newSelLen, long nowMs, bool forceNewStep = false)
        {
            newText = newText ?? "";
            if (string.Equals(newText, current.Text, StringComparison.Ordinal))
            {
                current = new TextSnapshot(newText, newCaret, newSelLen);
                return;
            }

            redo.Clear();
            int delta = newText.Length - current.Text.Length;
            int sign = delta > 0 ? 1 : delta < 0 ? -1 : 0;
            bool singleChar = Math.Abs(delta) == 1;
            bool elapsed = lastEditMs == 0 || unchecked(nowMs - lastEditMs) >= CoalesceMs;

            bool isSeparator = false;
            if (singleChar && delta == 1 && newCaret > 0 && newCaret <= newText.Length)
            {
                char inserted = newText[newCaret - 1];
                isSeparator = char.IsWhiteSpace(inserted) || char.IsPunctuation(inserted);
            }

            bool boundaryTransition = singleChar && delta == 1 && (isSeparator != lastWasSeparator) && lastDeltaSign == 1;
            bool shouldPush = forceNewStep || undo.Count == 0 || elapsed || !singleChar
                || (lastDeltaSign != 0 && sign != lastDeltaSign) || boundaryTransition;

            if (shouldPush) PushUndo(current);

            current = new TextSnapshot(newText, newCaret, newSelLen);
            lastEditMs = nowMs;
            lastDeltaSign = singleChar ? sign : 0;
            lastWasSeparator = singleChar && delta == 1 && isSeparator;
        }

        public bool TryUndo(out TextSnapshot state)
        {
            if (undo.Count == 0)
            {
                state = current;
                return false;
            }
            redo.Add(current);
            int last = undo.Count - 1;
            current = undo[last];
            undo.RemoveAt(last);
            lastEditMs = 0;
            lastDeltaSign = 0;
            lastWasSeparator = false;
            state = current;
            return true;
        }

        public bool TryRedo(out TextSnapshot state)
        {
            if (redo.Count == 0)
            {
                state = current;
                return false;
            }
            PushUndo(current);
            int last = redo.Count - 1;
            current = redo[last];
            redo.RemoveAt(last);
            lastEditMs = 0;
            lastDeltaSign = 0;
            lastWasSeparator = false;
            state = current;
            return true;
        }

        void PushUndo(TextSnapshot snap)
        {
            if (undo.Count > 0 && string.Equals(undo[undo.Count - 1].Text, snap.Text, StringComparison.Ordinal))
                return;
            undo.Add(snap);
            if (undo.Count > MaxStates) undo.RemoveAt(0);
        }
    }

    // Shared shortcuts, multi-step undo/redo, crisp grayscale Arabic font switching, and animated focus/hover
    // field chrome for every single-line WinForms TextBox in Blend.
    static class TextInputs
    {
        const int WM_CHAR = 0x0102;
        const int WM_CUT = 0x0300;
        const int WM_PASTE = 0x0302;
        const int WM_CLEAR = 0x0303;
        const int WM_UNDO = 0x0304;
        const int EM_UNDO = 0x00C7;

        static readonly ConditionalWeakTable<TextBox, BoxState> Attached = new ConditionalWeakTable<TextBox, BoxState>();

        public static float FocusAmount(TextBox box)
        {
            if (box == null) return 0f;
            if (Attached.TryGetValue(box, out var st)) return st.FocusT;
            return box.Focused ? 1f : 0f;
        }

        public static float HoverAmount(TextBox box)
        {
            if (box == null) return 0f;
            if (Attached.TryGetValue(box, out var st)) return st.HoverT;
            return 0f;
        }

        public static TextUndoHistory HistoryOf(TextBox box) =>
            box != null && Attached.TryGetValue(box, out var st) ? st.History : null;

        public static void ResetHistory(TextBox box)
        {
            if (box != null && Attached.TryGetValue(box, out var st))
                st.History.Reset(box.Text, box.SelectionStart, box.SelectionLength);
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

            var st = new BoxState(box);
            Attached.Add(box, st);

            box.KeyDown += OnKeyDown;
            box.KeyPress += OnKeyPress;
            box.TextChanged += OnTextChanged;
            box.FontChanged += OnFontChanged;
            box.GotFocus += OnFocusChanged;
            box.LostFocus += OnFocusChanged;
            box.MouseEnter += OnMouseEnter;
            box.MouseLeave += OnMouseLeave;
            st.SyncScriptFont();
            return box;
        }

        static void OnFocusChanged(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var st)) return;
            float target = box.Focused ? 1f : 0f;
            Motion.To(box, "focus", st.FocusT, target, Motion.HoverMs, v =>
            {
                st.FocusT = v;
                var p = box.Parent;
                if (p != null && !p.IsDisposed) p.Invalidate();
            }, Motion.EaseOut, allowHidden: true);
        }

        static void OnMouseEnter(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var st)) return;
            Motion.To(box, "hover", st.HoverT, 1f, Motion.HoverMs, v =>
            {
                st.HoverT = v;
                var p = box.Parent;
                if (p != null && !p.IsDisposed) p.Invalidate();
            }, Motion.EaseOut, allowHidden: true);
        }

        static void OnMouseLeave(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var st)) return;
            Motion.To(box, "hover", st.HoverT, 0f, Motion.HoverMs, v =>
            {
                st.HoverT = v;
                var p = box.Parent;
                if (p != null && !p.IsDisposed) p.Invalidate();
            }, Motion.EaseOut, allowHidden: true);
        }

        static void OnFontChanged(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var st)) return;
            st.OnBoxFontChanged();
        }

        static void OnTextChanged(object sender, EventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var st)) return;
            if (!st.ApplyingUndo)
            {
                bool force = st.ForceNextStep;
                st.ForceNextStep = false;
                st.History.RecordChange(box.Text, box.SelectionStart, box.SelectionLength, Environment.TickCount, force);
            }
            st.SyncScriptFont();
        }

        static void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!(sender is TextBox box) || !Attached.TryGetValue(box, out var st)) return;
            Keys mods = e.Modifiers & (Keys.Control | Keys.Alt | Keys.Shift);

            if (mods == (Keys.Control | Keys.Shift) && e.KeyCode == Keys.Z)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!box.ReadOnly) st.DoRedo();
                return;
            }

            if (mods != Keys.Control) return;

            if (e.KeyCode == Keys.Z)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!box.ReadOnly) st.DoUndo();
            }
            else if (e.KeyCode == Keys.Y)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!box.ReadOnly) st.DoRedo();
            }
            else if (e.KeyCode == Keys.V || e.KeyCode == Keys.X)
            {
                if (!box.ReadOnly) st.ForceNextStep = true;
            }
            else if (e.KeyCode == Keys.Back)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (box.ReadOnly) return;
                var next = DeletePrevWord(box.Text, box.SelectionStart, box.SelectionLength);
                if (next.Text != box.Text || next.Caret != box.SelectionStart || box.SelectionLength != 0)
                {
                    st.ForceNextStep = true;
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
                    st.ForceNextStep = true;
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
            if (e.KeyChar == '\x7f' || e.KeyChar == '\x1a' || e.KeyChar == '\x19') e.Handled = true;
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

        sealed class BoxState : NativeWindow
        {
            readonly TextBox box;
            public readonly TextUndoHistory History;
            public float FocusT;
            public float HoverT;
            public bool ApplyingUndo;
            public bool ForceNextStep;

            Font baseFont;
            bool switchingFont;
            bool usingArabic;
            IntPtr crispHfont;

            public BoxState(TextBox target)
            {
                box = target;
                baseFont = target.Font;
                History = new TextUndoHistory(target.Text, target.SelectionStart, target.SelectionLength);
                FocusT = target.Focused ? 1f : 0f;
                box.HandleCreated += OnHandleCreated;
                box.HandleDestroyed += OnHandleDestroyed;
                box.Disposed += OnDisposed;
                if (box.IsHandleCreated)
                {
                    AssignHandle(box.Handle);
                    Crisp.ApplyFont(box, ref crispHfont);
                }
            }

            public void DoUndo()
            {
                if (!History.TryUndo(out var snap)) return;
                ApplySnapshot(snap);
            }

            public void DoRedo()
            {
                if (!History.TryRedo(out var snap)) return;
                ApplySnapshot(snap);
            }

            void ApplySnapshot(TextSnapshot snap)
            {
                ApplyingUndo = true;
                try
                {
                    box.Text = snap.Text;
                    box.SelectionStart = Math.Max(0, Math.Min(box.Text.Length, snap.Caret));
                    box.SelectionLength = Math.Max(0, Math.Min(box.Text.Length - box.SelectionStart, snap.SelectionLength));
                }
                finally { ApplyingUndo = false; }
                SyncScriptFont();
            }

            public void OnBoxFontChanged()
            {
                if (switchingFont)
                {
                    Crisp.ApplyFont(box, ref crispHfont);
                    return;
                }
                baseFont = box.Font;
                usingArabic = false;
                Crisp.ApplyFont(box, ref crispHfont);
                SyncScriptFont();
            }

            public void SyncScriptFont()
            {
                if (box.IsDisposed || baseFont == null) return;
                bool wantArabic = Bidi.HasArabic(box.Text);
                if (wantArabic == usingArabic) return;

                Font targetFont;
                if (wantArabic)
                {
                    float px = baseFont.Unit == GraphicsUnit.Pixel ? baseFont.Size : baseFont.SizeInPoints * 96f / 72f;
                    targetFont = Theme.UiArabicPx(px, baseFont.Bold);
                }
                else
                {
                    targetFont = baseFont;
                }
                if (targetFont == null) return;

                int prevCenterY = box.Top + box.Height / 2;
                int selStart = box.SelectionStart;
                int selLen = box.SelectionLength;

                switchingFont = true;
                try
                {
                    usingArabic = wantArabic;
                    box.Font = targetFont;
                    Crisp.ApplyFont(box, ref crispHfont);
                    if (box.Height > 0)
                    {
                        int newH = box.PreferredHeight;
                        if (newH > 0 && newH != box.Height)
                        {
                            int newTop = Math.Max(0, prevCenterY - newH / 2);
                            box.SetBounds(box.Left, newTop, box.Width, newH);
                        }
                    }
                    box.SelectionStart = Math.Max(0, Math.Min(box.Text.Length, selStart));
                    box.SelectionLength = Math.Max(0, Math.Min(box.Text.Length - box.SelectionStart, selLen));
                }
                catch { }
                finally { switchingFont = false; }
            }

            void OnHandleCreated(object sender, EventArgs e)
            {
                if (Handle == IntPtr.Zero && box.IsHandleCreated)
                    AssignHandle(box.Handle);
                Crisp.ApplyFont(box, ref crispHfont);
            }

            void OnHandleDestroyed(object sender, EventArgs e)
            {
                Crisp.Free(ref crispHfont);
                if (Handle != IntPtr.Zero) ReleaseHandle();
            }

            void OnDisposed(object sender, EventArgs e)
            {
                Motion.Cancel(box);
                Crisp.Free(ref crispHfont);
                box.HandleCreated -= OnHandleCreated;
                box.HandleDestroyed -= OnHandleDestroyed;
                box.Disposed -= OnDisposed;
                box.TextChanged -= OnTextChanged;
                box.FontChanged -= OnFontChanged;
                box.MouseEnter -= OnMouseEnter;
                box.MouseLeave -= OnMouseLeave;
                if (Handle != IntPtr.Zero) ReleaseHandle();
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_CHAR)
                {
                    int ch = (int)m.WParam;
                    if (ch == 0x7F || ch == 0x1A || ch == 0x19) return;
                }
                else if (m.Msg == WM_PASTE || m.Msg == WM_CUT || m.Msg == WM_CLEAR)
                {
                    if (!box.ReadOnly) ForceNextStep = true;
                }
                else if (m.Msg == WM_UNDO || m.Msg == EM_UNDO)
                {
                    if (!box.ReadOnly) DoUndo();
                    return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
