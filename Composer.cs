using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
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
        private string toolbarGroupId, threadContainerId;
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
                    toolbarGroupId=IdentityOf(group);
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
                threadContainerId=thread.Current.ClassName.Contains("thread-scroll-container") ? IdentityOf(thread) : null,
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
        // 仅移动无障碍范围的副本，判断是否已开始输入。既不读取文字也不移动光标。
        internal bool HasInputForPreconnect()
        {
            if (!hadFocus) return false;
            try
            {
                var text=TextProvider;
                if (text==null) return false;
                var document=text.DocumentRange;
                var probe=document.Clone();
                // Chromium 空段落可能只有一个换行，移动范围还可能越过编辑器边界。
                // 必须与原范围的末端比较，不能只看移动了多少个字符。
                return probe.MoveEndpointByUnit(TextPatternRangeEndpoint.Start,TextUnit.Character,1)==1 &&
                    probe.CompareEndpoints(TextPatternRangeEndpoint.Start,document,TextPatternRangeEndpoint.End)<0;
            }
            catch (ElementNotAvailableException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (NotSupportedException) { return false; }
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

        // 仅供写后核对。无独立会话标记时，要求原输入框与工具栏共用的容器仍在。
        private bool SameContainer(UI group, UI thread)
        {
            bool named=thread.Current.ClassName.Contains("thread-scroll-container");
            if (threadContainerId!=null || named)
                return named && IdentityOf(thread)==threadContainerId;
            if (toolbarGroupId==null) return false;
            for (int depth=0;group!=null && depth<9;depth++,group=Parent(group))
            {
                if (group.Current.ControlType==CT.Document || group.Current.ControlType==CT.Window) break;
                if (IdentityOf(group)==toolbarGroupId) return true;
            }
            return false;
        }

        private Composer FindOriginal(bool readOnly)
        {
            var candidates=Editors(UI.FromHandle(Window));
            foreach (UI edit in candidates)
            {
                var group=Parent(edit);
                var thread=group==null ? null : FindThread(group);
                if (thread==null) continue;
                string id=EditorId(Window,thread,edit);
                // 重绘后可能失焦或隐藏工具栏。只允许在原窗口、原容器内只读核对唯一编辑器。
                if (id!=Identity && !(readOnly && singleEditor && candidates.Length==1 &&
                    GetForegroundWindow()==Window && SameContainer(group,thread))) continue;
                return new Composer { Editor=edit, Thread=thread, Identity=id };
            }
            return null;
        }

        // 任何写入前都必须匹配打开预览时的完整标识。
        private bool Reconnect()
        {
            var source=FindOriginal(false);
            if (source==null) return false;
            Editor=source.Editor;
            Thread=source.Thread;
            return true;
        }

        private async Task ActivateOriginal()
        {
            SetForegroundWindow(Window);
            for (int n=0;n<12 && GetForegroundWindow()!=Window;n++) await Task.Delay(50);
            if (GetForegroundWindow()!=Window) throw new InvalidOperationException("无法激活原窗口，请返回原聊天后重试。");
        }

        private async Task<bool> FocusOriginal(string original, string replacement)
        {
            await ActivateOriginal();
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
                            if (current==original) return true;
                            // 上一次写入可能在校验超时后才显示。重试只复核，绝不追加一份。
                            if (ReplacementCheck.Matches(current,replacement)) return false;
                            throw new InvalidOperationException("原草稿已变化，已停止回填。编辑后的内容仍可复制。");
                        }
                    }
                }
                catch (ElementNotAvailableException) { }
                await Task.Delay(50);
            }
            throw new InvalidOperationException("无法核对原输入框，请切回原聊天，点一下输入框后再点「采用」。");
        }

        internal bool WriteStarted { get; private set; }

        private void SendToEditor(Input[] keys,bool writesText)
        {
            if (GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus)
                throw new InvalidOperationException("输入框已失去焦点，请重新点击「采用」。");
            if (new[] {16,17,18,91,92}.Any(k => GetAsyncKeyState(k) < 0))
                throw new InvalidOperationException("请松开修饰键，再试一次。");
            if (writesText) WriteStarted=true;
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
            },key==Keys.V);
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
            SendToEditor(keys,true);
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

        private async Task<bool?> WaitForSelection(string original)
        {
            for (int n=0;n<8;n++)
            {
                await Task.Delay(40);
                var selected=SelectedDraft(original);
                if (selected!=false) return selected;
            }
            return false;
        }

        // 链接标签可能截获 Ctrl+A。只在原输入框的全文仍一致时，尝试直接选中整个文档。
        private async Task<bool?> SelectDraft(string original)
        {
            SendShortcut(Keys.A);
            var selected=await WaitForSelection(original);
            if (selected!=false) return selected;
            RequireOriginal(original);
            try
            {
                var text=TextProvider;
                if (text==null || text.SupportedTextSelection==SupportedTextSelection.None) return false;
                var document=text.DocumentRange;
                if (Clean(document.GetText(-1))!=original) return false;
                document.Select();
            }
            catch (InvalidOperationException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (COMException) { return false; }
            return (await WaitForSelection(original))==true;
        }

        private void RequireOriginal(string original)
        {
            if (!Reconnect() || GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus ||
                Draft()!=original || HasEmbeddedContent())
                throw new InvalidOperationException("输入框或原稿已变化，已停止回填。");
        }

        private async Task<string> WriteWithoutClipboard(string original,string replacement,bool wholeOnly)
        {
            RequireOriginal(original);
            bool? selected=wholeOnly ? null : SelectedDraft(original);
            if (selected==false) throw new InvalidOperationException("选区已变化，已停止回填。");
            // 逐字输入反引号等会触发富文本编辑器的 Markdown 自动格式化。
            object pattern;
            bool canSet=Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pattern);
            bool markup=replacement.Contains("`") || replacement.Contains("**") || replacement.Contains("~~");
            if (selected==true && replacement.Length<=1024 && !replacement.Any(char.IsControl) && !(markup && canSet))
            {
                TypeText(replacement);
                var written=await ConfirmReplacement(replacement,original,canSet);
                if (written!=null) return written;
                // 键入未生效。不要复用等待前取得的控件或选区。
                RequireOriginal(original);
                canSet=Editor.TryGetCurrentPattern(ValuePattern.Pattern,out pattern);
            }

            // 选区不完整时禁止键入或粘贴。仅允许独立读回完整原稿的可写控件整框替换。
            if (!canSet)
                throw new InvalidOperationException(wholeOnly ? "输入框不支持整框替换。请点「复制」后手动粘贴。" :
                    "输入框不支持直接写入，剪贴板已保留。请使用「复制」。");
            var value=(ValuePattern)pattern;
            if (value.Current.IsReadOnly || Clean(value.Current.Value ?? "")!=original ||
                (WriteStarted && SelectedDraft(original)==false) ||
                GetForegroundWindow()!=Window || !Editor.Current.HasKeyboardFocus)
                throw new InvalidOperationException("无法核对原输入框，已停止回填。");
            WriteStarted=true;
            value.SetValue(replacement);

            // 长文重新布局时，文本和选区的无障碍信息可能分批更新。仅等待读回，不重复写入全文。
            string initialId=Identity;
            string observed=await ConfirmReplacement(replacement,original);
            if (initialId==Identity && GetForegroundWindow()==Window && Editor.Current.HasKeyboardFocus)
                await CommitEditorChange(replacement,observed,markup);
            return await ConfirmReplacement(replacement,original,alreadyObserved:true);
        }

        private async Task CommitEditorChange(string replacement,string observed,bool markup)
        {
            // Chromium 的 SetValue 可能只更新显示。复写一个已核对的字符，避开闭合标记。
            int end=replacement.Length-1;
            if (markup)
                while (end>0 && "`*~ ".IndexOf(replacement[end])>=0) end--;
            if (end>0 && char.IsSurrogatePair(replacement,end-1)) end--;
            var suffix=replacement.Substring(end,char.IsSurrogatePair(replacement,end) ? 2 : 1);
            if (suffix==replacement || suffix.Any(char.IsControl)) return;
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
                        if (!Reconnect() || ReadText()!=observed || SelectedDraft(suffix)!=true) return;
                        break;
                    }
                    if (wait.ElapsedMilliseconds>=1200) return;
                } while (true);
            }
            catch (InvalidOperationException) { return; }
            catch (NotSupportedException) { return; }
            TypeText(suffix);
        }

        internal async Task<string> Apply(string original, string replacement)
        {
            WriteStarted=false;
            replacement=Clean(replacement);
            if (string.IsNullOrWhiteSpace(replacement)) throw new InvalidOperationException("优化稿为空，已停止回填。");
            if (replacement==original) throw new InvalidOperationException("优化稿和原文相同，无需替换。");
            bool needsWrite=await FocusOriginal(original,replacement);
            if (original.Contains("\uFFFC") || HasEmbeddedContent())
                throw new InvalidOperationException("草稿含嵌入对象，请复制优化稿并手动保留引用。");
            if (!needsWrite) return await ConfirmReplacement(replacement,original);
            bool? selected=await SelectDraft(original);
            uint prior=GetClipboardSequenceNumber();
            DataObject backup;
            if (selected==false || !TryBackupText(out backup))
                return await WriteWithoutClipboard(original,replacement,selected==false);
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
                var written=await ConfirmReplacement(replacement,original,true);
                if (written!=null) return written;
                if (mine!=GetClipboardSequenceNumber())
                    throw new InvalidOperationException("粘贴未生效，剪贴板已变化。请核对原稿后重试。");
            }
            finally
            {
                if (modified && mine==GetClipboardSequenceNumber()) Clipboard.SetDataObject(backup,true,5,40);
            }
            // 先恢复剪贴板，再尝试整框替换。绝不重复发送 Ctrl+V。
            return await WriteWithoutClipboard(original,replacement,true);
        }

        internal sealed class ReadbackUnavailableException : InvalidOperationException
        {
            internal ReadbackUnavailableException() : base("暂时无法核对回填结果，请检查原输入框。") { }
        }

        internal async Task<string> Recheck(string original,string replacement)
        {
            await ActivateOriginal();
            return await ConfirmReplacement(replacement,original);
        }

        // 仅首次键入或粘贴可以返回 null，表示整个观察期原稿未变，可改用整框替换一次。
        private async Task<string> ConfirmReplacement(string replacement,string original,bool allowWhole=false,bool alreadyObserved=false)
        {
            var check=new ReplacementCheck(original,replacement,allowWhole,alreadyObserved);
            var wait=Stopwatch.StartNew();
            while (true)
            {
                await Task.Delay(100);
                Composer source=null;
                string actual=null;
                bool focused=false;
                try
                {
                    source=FindOriginal(true);
                    actual=source==null ? null : source.ReadText();
                    focused=allowWhole && source!=null && actual==original && source.Identity==Identity &&
                        GetForegroundWindow()==Window && source.Editor.Current.HasKeyboardFocus &&
                        source.SelectedDraft(original)!=false;
                }
                catch (ElementNotAvailableException) { source=null; actual=null; }
                var state=check.Observe(wait.ElapsedMilliseconds,source==null ? null : source.Identity,actual,focused);
                switch (state)
                {
                    case ReplacementCheck.Result.Wait: continue;
                    case ReplacementCheck.Result.Confirmed:
                        Editor=source.Editor;
                        Thread=source.Thread;
                        Identity=source.Identity;
                        return actual;
                    case ReplacementCheck.Result.TryWhole: return null;
                    case ReplacementCheck.Result.Reverted:
                        throw new InvalidOperationException("读回内容曾变化，随后回退到原稿。已停止写入，请核对后手动粘贴。");
                    case ReplacementCheck.Result.Original:
                        throw new InvalidOperationException("输入框仍是原稿。请点「复制」后手动粘贴。");
                    case ReplacementCheck.Result.Different:
                        string detail=actual.Length<replacement.Length ? "读回的文字比优化稿短" :
                            actual.Length>replacement.Length ? "读回的文字比优化稿长" : "读回内容与优化稿有差异";
                        throw new InvalidOperationException(detail+"。请核对原输入框，程序不会重复写入。");
                    default: throw new ReadbackUnavailableException();
                }
            }
        }
    }
}
