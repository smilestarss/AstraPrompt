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
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", SetLastError=true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
        // x64 的 INPUT 联合体从第 8 字节开始。只指定总长度不能对齐 KEYBDINPUT。
        [StructLayout(LayoutKind.Explicit, Size=40)]
        private struct Input
        {
            [FieldOffset(0)] internal uint type;
            [FieldOffset(8)] internal ushort key;
            [FieldOffset(10)] internal ushort scan;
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
        private static readonly Condition EditFilter = new OrCondition(
            new PropertyCondition(UI.ControlTypeProperty,CT.Edit),
            new PropertyCondition(UI.ControlTypeProperty,CT.Document),
            new PropertyCondition(UI.ClassNameProperty,"ProseMirror"));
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

        // 长草稿的编辑器可能远高于窗口，顶部在屏幕外；只有当前获得焦点的编辑器可例外。
        private static UI[] Editors(UI root)
        {
            return root.FindAll(TreeScope.Descendants,EditFilter).Cast<UI>()
                .Where(e=>e.Current.ClassName.Split(' ').Contains("ProseMirror") &&
                    (!e.Current.IsOffscreen || e.Current.HasKeyboardFocus))
                .OrderByDescending(e=>e.Current.HasKeyboardFocus).ToArray();
        }

        // 滚动层可以动态插入或消失。标识使用稳定的聊天容器与编辑器，不能只数两层父节点。
        private static UI FindThread(UI group)
        {
            var fallback=Parent(group);
            var node=group;
            for (int depth=0;node!=null && depth<9;depth++)
            {
                if (node.Current.ClassName.Contains("thread-scroll-container")) return node;
                if (node.Current.ControlType==CT.Document) break;
                node=depth==0 ? fallback : Parent(node);
            }
            return fallback;
        }

        private static string EditorId(IntPtr window,UI thread,UI edit)
        {
            return window+"/"+IdentityOf(thread)+"/"+IdentityOf(edit);
        }

        internal bool StillInPlace()
        {
            try
            {
                return anchorButton!=null && singleEditor && !Editor.Current.IsOffscreen &&
                    Editor.Current.HasKeyboardFocus==hadFocus && Editor.Current.BoundingRectangle==editorBounds &&
                    !anchorButton.Current.IsOffscreen && anchorButton.Current.BoundingRectangle==anchorBounds;
            }
            catch (ElementNotAvailableException) { return false; }
        }

        private static int AnchorRank(UI button)
        {
            var name=button.Current.Name;
            if (name.Contains("权限") || name.Contains("完全访问") ||
                name.IndexOf("permission",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("full access",StringComparison.OrdinalIgnoreCase)>=0) return 1;
            if (name.Contains("添加文件") || name.IndexOf("add files",StringComparison.OrdinalIgnoreCase)>=0) return 2;
            return 3;
        }

        private void PositionBadge(UI group,System.Windows.Rect bounds)
        {
            // 只在输入框附近查找工具栏，逐层裁剪出可见区域，不依赖滚动条位置。
            var viewport=editorBounds;
            viewport.Intersect(bounds);
            for (int depth=0;group!=null && depth<6;depth++,group=Parent(group))
            {
                if (group.Current.ControlType==CT.Document) break;
                var outer=group.Current.BoundingRectangle;
                if (!outer.IsEmpty && outer.IntersectsWith(viewport)) viewport.Intersect(outer);
                var buttons=group.FindAll(TreeScope.Descendants,ButtonFilter).Cast<UI>()
                    .Where(b=>!b.Current.IsOffscreen && !b.Current.BoundingRectangle.IsEmpty).ToArray();
                var anchor=buttons.Where(b=>{
                    var r=b.Current.BoundingRectangle;
                    return r.Width>0 && r.Height>0 && bounds.IntersectsWith(r) &&
                        r.Left>=viewport.Left-2*r.Height && r.Left<viewport.Left+viewport.Width*.6 &&
                        r.Top>=viewport.Top-r.Height && r.Top<=viewport.Bottom+2*r.Height;
                }).Select(b=>new {Button=b,Rank=AnchorRank(b)}).Where(b=>b.Rank<3)
                  .OrderBy(b=>b.Rank).ThenBy(b=>Math.Abs(b.Button.Current.BoundingRectangle.Top-viewport.Bottom))
                  .Select(b=>b.Button).FirstOrDefault();
                if (anchor!=null)
                {
                    anchorButton=anchor;
                    anchorBounds=anchor.Current.BoundingRectangle;
                    Space=FreeSpace(buttons,viewport,bounds,anchorBounds);
                    return;
                }
                if (group.Current.ClassName.Contains("thread-scroll-container")) break;
            }
        }

        private static Rectangle FreeSpace(UI[] buttons,System.Windows.Rect rect,System.Windows.Rect bounds,System.Windows.Rect row)
        {
            double left=row.Right+6, right=rect.Right;
            int height=(int)Math.Max(24,Math.Round(row.Height*.9));
            foreach (var b in buttons.Select(b=>b.Current.BoundingRectangle).OrderBy(b=>b.Left))
            {
                if (b.Bottom<=row.Top || b.Top>=row.Bottom || b.Right<=left) continue;
                if (b.Left-left>=height*2.6+5) { right=Math.Min(right,b.Left-5); break; }
                left=b.Right+5;
            }
            int width=(int)Math.Min(right-left,Math.Round(height*3.15));
            if (width<height)
            {
                left=rect.Left-height-23;
                if (left<bounds.Left+4) return Rectangle.Empty;
                width=height;
            }
            var area=new Rectangle((int)left,(int)Math.Round(row.Top+(row.Height-height)/2),width,height);
            return bounds.Contains(area.Left,area.Top) && bounds.Contains(area.Right,area.Bottom) ? area : Rectangle.Empty;
        }

        internal static Composer Locate(IntPtr window,string path)
        {
            if (window==IntPtr.Zero || path==null) return null;
            var root=UI.FromHandle(window);
            var bounds=root.Current.BoundingRectangle;
            var candidates=Editors(root);
            if (candidates.Length==0) return null;
            var edit=candidates[0];
            bool focused=edit.Current.HasKeyboardFocus;
            if (candidates.Length>1 && !focused) return null;
            var rect=edit.Current.BoundingRectangle;
            if (!focused && (rect.IsEmpty || !bounds.IntersectsWith(rect))) return null;
            UI group=Parent(edit);
            if (group==null) return null;
            var thread=FindThread(group);
            if (thread==null) return null;
            var result=new Composer { Window=window, Desktop=path, Editor=edit, Thread=thread, editorBounds=rect,
                singleEditor=candidates.Length==1, hadFocus=focused, Identity=EditorId(window,thread,edit) };
            if (!rect.IsEmpty && bounds.IntersectsWith(rect))
            {
                try { result.PositionBadge(group,bounds); }
                catch (ElementNotAvailableException) { if (!focused) return null; }
            }
            // 工具栏不可见时只允许快捷键作用于明确聚焦的输入框。
            return result.Space.IsEmpty && !focused ? null : result;
        }

        // Chromium 在窗口失焦、重新渲染后可能暂时撤销 TextPattern。
        private TextPattern TextProvider
        {
            get
            {
                object pattern;
                return Editor.TryGetCurrentPattern(TextPattern.Pattern,out pattern) ? pattern as TextPattern : null;
            }
        }
        internal static string Clean(string s) { return s.Replace("\r\n","\n").Replace('\r','\n').TrimEnd('\n'); }
        private string ReadText()
        {
            try
            {
                var text=TextProvider;
                if (text!=null) return Clean(text.DocumentRange.GetText(-1));
            }
            catch (InvalidOperationException) { }
            catch (NotSupportedException) { }
            try
            {
                object value;
                if (Editor.TryGetCurrentPattern(ValuePattern.Pattern,out value))
                    return Clean(((ValuePattern)value).Current.Value ?? "");
            }
            catch (InvalidOperationException) { }
            catch (NotSupportedException) { }
            return null;
        }
        internal string Draft()
        {
            var value=ReadText();
            if (value==null) throw new InvalidOperationException("暂时无法读取草稿，请点一下原输入框后重试。");
            return value;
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

        // 使用打开预览时的窗口、会话容器和编辑器标识，不能按当前焦点改投其他输入框。
        private bool Reconnect()
        {
            var root=UI.FromHandle(Window);
            foreach (UI edit in Editors(root))
            {
                var group=Parent(edit);
                var thread=group==null ? null : FindThread(group);
                if (thread==null || EditorId(Window,thread,edit)!=Identity) continue;
                Editor=edit;
                Thread=thread;
                return true;
            }
            return false;
        }

        private async Task FocusOriginal(string original)
        {
            SetForegroundWindow(Window);
            for (int n=0;n<12 && GetForegroundWindow()!=Window;n++) await Task.Delay(50);
            if (GetForegroundWindow()!=Window) throw new InvalidOperationException("无法激活原窗口，请返回原聊天后重试。");
            for (int n=0;n<10;n++)
            {
                if (GetForegroundWindow()!=Window) break;
                try
                {
                    if (Reconnect())
                    {
                        if (!Editor.Current.HasKeyboardFocus) Editor.SetFocus();
                        await Task.Delay(60);
                        if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus) continue;
                        var current=ReadText();
                        if (current!=null)
                        {
                            if (current!=original) throw new InvalidOperationException("原草稿已变化，已停止回填。编辑后的内容仍可复制。");
                            return;
                        }
                    }
                }
                catch (ElementNotAvailableException) { }
                await Task.Delay(50);
            }
            throw new InvalidOperationException("无法核对原输入框，请切回原聊天，点一下输入框后再点「采用」。");
        }

        private void SendToEditor(Input[] keys)
        {
            if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus)
                throw new InvalidOperationException("输入框已失去焦点，请重新点击「采用」。");
            if (new[] {16,17,18,91,92}.Any(k => GetAsyncKeyState(k) < 0))
                throw new InvalidOperationException("请松开修饰键，再试一次。");
            if (SendInput((uint)keys.Length,keys,Marshal.SizeOf(typeof(Input)))!=keys.Length)
                throw new InvalidOperationException("Windows 未完整接收输入，请核对草稿。编辑稿仍可复制。");
        }

        private void SendShortcut(Keys key)
        {
            const uint keyboard=1, keyUp=2;
            SendToEditor(new[] {
                new Input { type=keyboard, key=(ushort)Keys.ControlKey },
                new Input { type=keyboard, key=(ushort)key },
                new Input { type=keyboard, key=(ushort)key, flags=keyUp },
                new Input { type=keyboard, key=(ushort)Keys.ControlKey, flags=keyUp }
            });
        }

        // 只提交一次 Unicode 输入，不发送 Enter、Tab 等控制键，也不在失败后重复粘贴。
        private void TypeText(string value)
        {
            const uint keyboard=1, keyUp=2, unicode=4;
            var keys=new Input[value.Length*2];
            for (int i=0;i<value.Length;i++)
            {
                keys[2*i]=new Input {type=keyboard,scan=value[i],flags=unicode};
                keys[2*i+1]=new Input {type=keyboard,scan=value[i],flags=unicode|keyUp};
            }
            SendToEditor(keys);
        }

        private bool? SelectedDraft(string original)
        {
            try
            {
                var text=TextProvider;
                if (text==null || text.SupportedTextSelection==SupportedTextSelection.None) return null;
                var ranges=text.GetSelection();
                return ranges.Length==1 && Clean(ranges[0].GetText(-1))==original;
            }
            catch (InvalidOperationException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        private static bool Embedded(UI e)
        {
            var type=e.Current.ControlType;
            return type==CT.Hyperlink || type==CT.Button || type==CT.Image;
        }

        private bool HasEmbeddedContent()
        {
            if (Editor.FindAll(TreeScope.Descendants,new OrCondition(ButtonFilter,
                new PropertyCondition(UI.ControlTypeProperty,CT.Hyperlink),
                new PropertyCondition(UI.ControlTypeProperty,CT.Image))).Count>0) return true;
            try
            {
                var text=TextProvider;
                return text!=null && text.DocumentRange.GetChildren().Any(Embedded);
            }
            catch (InvalidOperationException) { return false; }
            catch (NotSupportedException) { return false; }
        }

        private bool CanPaste(string original,bool verifiedCopy,uint sequence)
        {
            if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus || Draft()!=original) return false;
            bool? selected=SelectedDraft(original);
            return (selected ?? verifiedCopy) && sequence==GetClipboardSequenceNumber();
        }

        // 仅对可完整恢复的普通文本使用粘贴。图片、文件、不可读标记或占用中的剪贴板均原样保留。
        private static bool TryBackupText(out DataObject backup)
        {
            backup=null;
            try
            {
                var source=Clipboard.GetDataObject();
                if (source==null) return false;
                var formats=source.GetFormats(false);
                if (formats.Length==0 || formats.Any(f=>f!=DataFormats.Text && f!=DataFormats.UnicodeText &&
                    f!=DataFormats.OemText && f!=DataFormats.Locale)) return false;
                var saved=new DataObject();
                foreach (var fmt in formats)
                {
                    var value=source.GetData(fmt,false);
                    if (!(value is string) && !(value is System.IO.MemoryStream)) return false;
                    saved.SetData(fmt,false,value);
                }
                backup=saved;
                return true;
            }
            catch (ExternalException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (NotSupportedException) { return false; }
        }

        private async Task WriteWithoutClipboard(string original,string replacement)
        {
            if (!Reconnect() || GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus ||
                Draft()!=original || HasEmbeddedContent())
                throw new InvalidOperationException("输入框或原稿已变化，已停止回填。");
            var selected=SelectedDraft(original);
            if (selected==false) throw new InvalidOperationException("选区已变化，已停止回填。");
            if (selected==true && replacement.Length<=1024 && !replacement.Any(char.IsControl))
            {
                TypeText(replacement);
                return;
            }

            // 多行原样写入，避免向聊天窗口发送回车。只有在原控件仍可写时才允许整框替换。
            object pattern;
            if (!Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pattern))
                throw new InvalidOperationException("输入框不支持直接写入，剪贴板已保留。请使用「复制」。");
            var value=(ValuePattern)pattern;
            if (value.Current.IsReadOnly || Clean(value.Current.Value ?? "")!=original ||
                GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus)
                throw new InvalidOperationException("无法核对原输入框，已停止回填。");
            value.SetValue(replacement);

            // 长文重新布局时，文本和选区的无障碍信息可能分批更新。仅等待读回，不重复写入全文。
            await ConfirmReplacement(replacement);
            if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus) return;

            // Chromium 的 SetValue 可能只更新显示。复写已核对的末尾字符，触发编辑器的 input 事件。
            int end=replacement.Length-1;
            if (end>0 && char.IsSurrogatePair(replacement,end-1)) end--;
            var suffix=replacement.Substring(end);
            if (suffix.Any(char.IsControl)) return;
            try
            {
                var text=TextProvider;
                if (text==null) return;
                var range=text.DocumentRange.FindText(suffix,true,false);
                if (range==null || range.GetText(-1)!=suffix) return;
                range.Select();
                var wait=Stopwatch.StartNew();
                do
                {
                    await Task.Delay(60);
                    if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus) return;
                    var selection=text.GetSelection();
                    if (selection.Length==1 && selection[0].GetText(-1)==suffix)
                    {
                        if (ReadText()!=replacement || SelectedDraft(suffix)!=true) return;
                        break;
                    }
                    if (wait.ElapsedMilliseconds>=1200) return;
                } while (true);
            }
            catch (InvalidOperationException) { return; }
            catch (NotSupportedException) { return; }
            TypeText(suffix);
        }

        internal async Task Apply(string original, string replacement)
        {
            replacement=Clean(replacement);
            if (string.IsNullOrWhiteSpace(replacement)) throw new InvalidOperationException("优化稿为空，已停止回填。");
            if (replacement==original) throw new InvalidOperationException("优化稿和原文相同，无需替换。");
            await FocusOriginal(original);
            if (original.Contains("\uFFFC") || HasEmbeddedContent())
                throw new InvalidOperationException("草稿含嵌入对象，请复制优化稿并手动保留引用。");
            SendShortcut(Keys.A);
            for (int n=0;n<8;n++)
            {
                await Task.Delay(40);
                if (SelectedDraft(original)!=false) break;
            }
            bool? selected=SelectedDraft(original);
            if (selected==false) throw new InvalidOperationException("未选中完整原稿，已取消回填。");
            uint prior=GetClipboardSequenceNumber();
            DataObject backup;
            if (!TryBackupText(out backup))
            {
                await WriteWithoutClipboard(original,replacement);
                await ConfirmReplacement(replacement);
                return;
            }
            if (prior != GetClipboardSequenceNumber() || GetForegroundWindow() != Window || !Editor.Current.HasKeyboardFocus || Draft() != original)
                throw new InvalidOperationException("输入焦点、剪贴板或草稿已变化，请重试。");
            uint mine=prior;
            bool modified=false;
            try
            {
                // 部分编辑器仅提供 ValuePattern。用原窗口的复制结果核对选区，核对失败绝不粘贴。
                selected=SelectedDraft(original);
                if (selected==false) throw new InvalidOperationException("未选中完整原稿，已取消回填。");
                bool copied=!selected.HasValue;
                if (copied)
                {
                    SendShortcut(Keys.C);
                    for (int n=0;n<12 && GetClipboardSequenceNumber()==prior;n++) await Task.Delay(40);
                    mine=GetClipboardSequenceNumber();
                    if (mine==prior || ProcessId(GetClipboardOwner())!=ProcessId(Window))
                        throw new InvalidOperationException("无法验证原窗口的选区，已取消回填。");
                    modified=true;
                    if (!Clipboard.ContainsText() || Clean(Clipboard.GetText())!=original)
                        throw new InvalidOperationException("未选中完整原稿，已取消回填。");
                }
                if (!Reconnect() || !CanPaste(original,copied,mine))
                    throw new InvalidOperationException("原稿、选区或剪贴板已变化，已取消回填。");
                Clipboard.SetText(replacement.Replace("\n","\r\n"));
                mine=GetClipboardSequenceNumber();
                modified=true;
                if (!CanPaste(original,copied,mine))
                    throw new InvalidOperationException("原稿、选区或剪贴板已变化，已取消回填。");
                SendShortcut(Keys.V);
                await ConfirmReplacement(replacement);
            }
            finally
            {
                if (modified && mine==GetClipboardSequenceNumber()) Clipboard.SetDataObject(backup,true,5,40);
            }
        }

        private async Task ConfirmReplacement(string replacement)
        {
            int matches=0;
            bool attached=false;
            for (int n=0;n<25;n++)
            {
                await Task.Delay(100);
                try
                {
                    if (!attached || n%4==0) attached=Reconnect();
                    if (!attached) { matches=0; continue; }
                    matches=ReadText()==replacement ? matches+1 : 0;
                    if (matches==2) return;
                }
                catch (ElementNotAvailableException) { matches=0; attached=false; }
            }
            throw new InvalidOperationException("未能确认完整回填，请核对输入框。原文和优化稿仍可复制。");
        }
    }
}
