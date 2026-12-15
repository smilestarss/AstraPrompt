using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using System.Text;
using UI = System.Windows.Automation.AutomationElement;
using CT = System.Windows.Automation.ControlType;

namespace AstraPrompt
{
    internal sealed class Composer
    {
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int id);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError=true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
        // x64 的 INPUT 联合体从第 8 字节开始。只指定总长度不能对齐 KEYBDINPUT。
        [StructLayout(LayoutKind.Explicit, Size=40)]
        private struct Input
        {
            [FieldOffset(0)] internal uint type;
            [FieldOffset(8)] internal ushort key;
            [FieldOffset(12)] internal uint flags;
        }

        internal IntPtr Window;
        internal string Desktop;
        internal UI Editor, Thread;
        private UI anchorButton;
        private System.Windows.Rect editorBounds, anchorBounds;
        private bool singleEditor, hadFocus;
        internal Rectangle Space;
        internal string Identity;
        private static readonly Condition EditFilter = new PropertyCondition(UI.ControlTypeProperty, CT.Edit);
        private static readonly Condition ButtonFilter = new PropertyCondition(UI.ControlTypeProperty, CT.Button);
        private static string IdentityOf(UI element) { return string.Join(".", element.GetRuntimeId()); }
        private static UI Parent(UI child) { return TreeWalker.ControlViewWalker.GetParent(child); }

        internal static int ProcessId(IntPtr window)
        {
            int pid;
            return window!=IntPtr.Zero && GetWindowThreadProcessId(window,out pid)!=0 ? pid : 0;
        }

        internal static string DesktopPath(int pid)
        {
            using (var process=Process.GetProcessById(pid))
            {
                string name=process.ProcessName;
                if (!name.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("Codex",StringComparison.OrdinalIgnoreCase)) return null;
                string path=process.MainModule.FileName;
                if (path.IndexOf("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) < 0 &&
                    !System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), "resources", "codex.exe"))) return null;
                return path;
            }
        }

        // 只用于悬浮按钮定位。读取草稿、替换和撤销仍完整检查目标。
        internal bool StillInPlace()
        {
            try
            {
                return singleEditor && !Editor.Current.IsOffscreen &&
                    Editor.Current.HasKeyboardFocus==hadFocus && Editor.Current.BoundingRectangle==editorBounds &&
                    !anchorButton.Current.IsOffscreen && anchorButton.Current.BoundingRectangle==anchorBounds;
            }
            catch (ElementNotAvailableException) { return false; }
        }

        internal static Composer Locate(IntPtr window, string path)
        {
            if (window == IntPtr.Zero || path==null) return null;
            var root = UI.FromHandle(window);
            var bounds = root.Current.BoundingRectangle;
            var candidates = root.FindAll(TreeScope.Descendants, EditFilter).Cast<UI>()
                .Where(e => e.Current.ClassName.Split(' ').Contains("ProseMirror") && !e.Current.IsOffscreen)
                .OrderByDescending(e => e.Current.HasKeyboardFocus).ToArray();
            if (candidates.Length > 1 && !candidates[0].Current.HasKeyboardFocus) return null;
            foreach (var edit in candidates)
            {
                var rect = edit.Current.BoundingRectangle;
                if (rect.IsEmpty || !bounds.IntersectsWith(rect)) continue;
                UI group = Parent(edit);
                if (group == null) continue;
                UI[] buttons = group.FindAll(TreeScope.Descendants, ButtonFilter).Cast<UI>()
                    .Where(b => !b.Current.IsOffscreen && !b.Current.BoundingRectangle.IsEmpty).ToArray();
                var anchor = buttons.FirstOrDefault(b => b.Current.Name.Contains("权限") ||
                    b.Current.Name.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0);
                if (anchor == null) anchor = buttons.FirstOrDefault(b => b.Current.Name.Contains("添加文件") ||
                    b.Current.Name.IndexOf("add files", StringComparison.OrdinalIgnoreCase) >= 0);
                if (anchor == null) continue;
                var row = anchor.Current.BoundingRectangle;
                double left = row.Right + 6;
                double right = rect.Right;
                foreach (var b in buttons.Select(b => b.Current.BoundingRectangle).OrderBy(b => b.Left))
                {
                    if (b.Bottom <= row.Top || b.Top >= row.Bottom || b.Right <= left) continue;
                    if (b.Left - left >= row.Height * 2.5) { right = b.Left - 5; break; }
                    left = b.Right + 5;
                }
                int height = (int)Math.Max(24, Math.Round(row.Height * .9));
                int width = (int)Math.Min(right - left, Math.Round(height * 3.15));
                if (width < height)
                {
                    left = rect.Left - height - 23;
                    if (left < bounds.Left + 4) continue;
                    width = height;
                }
                var area = new Rectangle((int)left, (int)Math.Round(row.Top + (row.Height - height) / 2), width, height);
                if (!bounds.Contains(area.Left, area.Top) || !bounds.Contains(area.Right, area.Bottom)) continue;
                var thread = Parent(group);
                if (thread == null) continue;
                return new Composer { Window = window, Desktop = path, Editor = edit, Thread = thread, Space = area,
                    anchorButton=anchor, editorBounds=rect, anchorBounds=row,
                    singleEditor=candidates.Length==1, hadFocus=edit.Current.HasKeyboardFocus,
                    Identity = window + "/" + IdentityOf(thread) + "/" + IdentityOf(edit) };
            }
            return null;
        }

        private TextPattern TextProvider { get { return (TextPattern)Editor.GetCurrentPattern(TextPattern.Pattern); } }
        internal static string Clean(string s) { return s.Replace("\r\n","\n").Replace('\r','\n').TrimEnd('\n'); }
        internal string Draft()
        {
            string raw = TextProvider.DocumentRange.GetText(-1);
            return Clean(raw);
        }

        internal string RecentText()
        {
            if (!Thread.Current.ClassName.Contains("thread-scroll-container"))
                throw new InvalidOperationException("当前页面无法可靠识别对话区域，可手动粘贴参考内容。");
            var parts = Thread.FindAll(TreeScope.Descendants, new PropertyCondition(UI.ControlTypeProperty, CT.Text));
            var notes = new StringBuilder();
            var bounds = Editor.Current.BoundingRectangle;
            for (int i = parts.Count - 1; i >= 0 && notes.Length < 1800; --i)
            {
                var info = parts[i].Current;
                var r = info.BoundingRectangle;
                if (r.IsEmpty || r.Bottom > bounds.Top || r.Left < bounds.Left - 30 || r.Right > bounds.Right + 30) continue;
                string text = info.Name.Trim();
                if (text.Length > 1 && !notes.ToString().StartsWith(text + "\n")) notes.Insert(0, text + "\n");
            }
            if (notes.Length == 0) throw new InvalidOperationException("未读到近期对话，可手动粘贴参考内容。");
            return notes.ToString(Math.Max(0, notes.Length - 1800), Math.Min(1800, notes.Length));
        }

        private void CheckTarget(string original)
        {
            var live = Locate(Window, Desktop);
            if (live == null || live.Identity != Identity || live.Draft() != original)
                throw new InvalidOperationException("聊天或草稿已变化，请复制优化稿，或返回输入框重新优化。");
        }

        private void SendShortcut(Keys key)
        {
            if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus)
                throw new InvalidOperationException("输入框已失去焦点，请重新点击替换。");
            if (new[] {16,17,18,91,92}.Any(k => GetAsyncKeyState(k) < 0))
                throw new InvalidOperationException("请松开修饰键，再试一次。");
            const uint keyboard=1, keyUp=2;
            var keys = new[] {
                new Input { type=keyboard, key=(ushort)Keys.ControlKey },
                new Input { type=keyboard, key=(ushort)key },
                new Input { type=keyboard, key=(ushort)key, flags=keyUp },
                new Input { type=keyboard, key=(ushort)Keys.ControlKey, flags=keyUp }
            };
            if (SendInput((uint)keys.Length,keys,Marshal.SizeOf(typeof(Input)))!=keys.Length)
                throw new InvalidOperationException("Windows 未完整接收按键，请检查输入焦点后重试。");
        }

        private bool SelectedDraft(string original)
        {
            var ranges=TextProvider.GetSelection();
            return ranges.Length==1 && Clean(ranges[0].GetText(-1))==original;
        }

        internal async Task Apply(string original, string replacement)
        {
            replacement=Clean(replacement);
            if (replacement==original) throw new InvalidOperationException("优化稿和原文相同，无需替换。");
            CheckTarget(original);
            if (original.Contains("\uFFFC") || TextProvider.DocumentRange.GetChildren().Any(e =>
                e.Current.ControlType == CT.Hyperlink || e.Current.ControlType == CT.Button || e.Current.ControlType == CT.Image))
                throw new InvalidOperationException("草稿含嵌入对象，请复制优化稿并手动保留引用。");
            SetForegroundWindow(Window);
            await Task.Delay(120);
            if (GetForegroundWindow() != Window) throw new InvalidOperationException("无法聚焦目标窗口，请用复制功能。");
            Editor.SetFocus();
            await Task.Delay(90);
            CheckTarget(original);
            try { TextProvider.DocumentRange.Select(); }
            catch (InvalidOperationException) { /* 部分编辑器只支持通过键盘全选。 */ }
            catch (NotSupportedException) { }
            await Task.Delay(80);
            if (!SelectedDraft(original))
            {
                CheckTarget(original);
                SendShortcut(Keys.A);
                await Task.Delay(100);
                if (!SelectedDraft(original))
                    throw new InvalidOperationException("未能选中完整草稿，请复制优化稿。");
            }
            uint prior = GetClipboardSequenceNumber();
            var old = Clipboard.GetDataObject();
            var backup = new DataObject();
            string[] formats = old == null ? new string[0] : old.GetFormats(false);
            foreach (string fmt in formats)
            {
                object data = fmt == DataFormats.Bitmap ? Clipboard.GetImage() : old.GetData(fmt, false);
                if (!(data is string) && !(data is System.IO.MemoryStream) && !(data is string[]) && !(data is Bitmap))
                    throw new InvalidOperationException("剪贴板格式特殊，已保留其内容。可选择复制优化稿。");
                backup.SetData(fmt, false, data);
            }
            if (prior != GetClipboardSequenceNumber() || GetForegroundWindow() != Window || !Editor.Current.HasKeyboardFocus || Draft() != original || !SelectedDraft(original))
                throw new InvalidOperationException("输入焦点、剪贴板或草稿已变化，请重试。");
            Clipboard.SetText(replacement.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            uint mine = GetClipboardSequenceNumber();
            try
            {
                if (Draft()!=original || !SelectedDraft(original) || mine!=GetClipboardSequenceNumber())
                    throw new InvalidOperationException("原稿、选区或剪贴板已变化，已取消回填。");
                SendShortcut(Keys.V);
                for (int n = 0; n < 15; ++n)
                {
                    await Task.Delay(100);
                    if (replacement == Draft())
                    {
                        await Task.Delay(100);
                        if (replacement == Draft()) return;
                    }
                }
                throw new InvalidOperationException("未能确认完整回填，请核对输入框。原文和优化稿仍可复制。");
            }
            finally
            {
                if (mine == GetClipboardSequenceNumber())
                {
                    if (formats.Length == 0) Clipboard.Clear();
                    else Clipboard.SetDataObject(backup, true, 5, 40);
                }
            }
        }
    }
}
