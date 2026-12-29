using System;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;
using System.Linq;

[assembly: System.Reflection.AssemblyFileVersion(AstraPrompt.App.Version)]

namespace AstraPrompt
{
    internal sealed class Badge : Form
    {
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint mods, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
        private delegate IntPtr MouseProc(int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr SetWindowsHookEx(int type, MouseProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        private readonly MouseProc menuMouse;
        private IntPtr menuHook;
        private readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval=650 };
        private readonly System.Windows.Forms.Timer idle = new System.Windows.Forms.Timer { Interval=6000 };
        private readonly Stopwatch sinceRelease = new Stopwatch();
        private readonly Stopwatch sincePrepare = new Stopwatch();
        private string preparedFor;
        private int ignoredPid, quickChecks;
        private readonly ContextMenuStrip options = new ContextMenuStrip { ShowImageMargin=false, ShowCheckMargin=true };
        private readonly MenuStyle menuStyle=new MenuStyle();
        private readonly NotifyIcon tray;
        private readonly ToolTip tip = new ToolTip();
        private readonly Preferences prefs;
        private Composer active;
        private Review open;
        private bool checking, busy, hover, hotKey;
        private string shortcut;
        private string undoId, oldDraft, optimized;
        private bool rightPart { get { return Width > Height * 2 && PointToClient(Cursor.Position).X >= Width - Height * .82; } }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp=base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80; return cp; }
        }
        internal Badge(Preferences settings)
        {
            prefs=settings;
            Text="Astra 提示词优化";
            AutoScaleMode=AutoScaleMode.None;
            FormBorderStyle=FormBorderStyle.None;
            ShowInTaskbar=false;
            TopMost=true;
            DoubleBuffered=true;
            StartPosition=FormStartPosition.Manual;
            Cursor=Cursors.Hand;
            AccessibleName="优化提示词，右键选择模式";
            tray=new NotifyIcon { Icon=SystemIcons.Application, Text="Astra 提示词优化", ContextMenuStrip=options, Visible=true };
            tray.DoubleClick += delegate { PreferencesDialog(); };
            options.Opening += (sender,e) => {
                var oldItems=options.Items.Cast<ToolStripItem>().ToArray();
                options.Items.Clear();
                foreach (var item in oldItems) item.Dispose();
                options.Items.Add(new MenuEntry("带上下文优化",Glyph.Context,delegate { BeginInvoke(new Action(()=>BeginReview(false))); }) { Enabled=active!=null && !busy });
                options.Items.Add(new MenuEntry("恢复上次原稿",Glyph.Undo,delegate { BeginInvoke(new Action(Undo)); }) { Enabled=active!=null && undoId==active.Identity && !busy });
                options.Items.Add(new ToolStripSeparator());
                var models=new MenuEntry("模型",Glyph.Model,null,prefs.Model);
                foreach (string name in Engine.ModelNames(prefs.Model))
                {
                    var choice=new ToolStripMenuItem(name) { Checked=name==prefs.Model };
                    choice.Click += delegate { SetModel(name,prefs.Effort); };
                    models.DropDownItems.Add(choice);
                }
                var efforts=new MenuEntry("推理",Glyph.Reason,null,Engine.EffortLabels[Array.IndexOf(Engine.Efforts,prefs.Effort)]);
                for (int i=0; i<Engine.Efforts.Length; i++)
                {
                    string value=Engine.Efforts[i];
                    var choice=new ToolStripMenuItem(Engine.EffortLabels[i]) { Checked=value==prefs.Effort };
                    choice.Click += delegate { SetModel(prefs.Model,value); };
                    efforts.DropDownItems.Add(choice);
                }
                models.Enabled=efforts.Enabled=open==null && !busy;
                options.Items.Add(models);
                options.Items.Add(efforts);
                options.Items.Add(new ToolStripSeparator());
                for (int i=0; i<Engine.Modes.Length; i++)
                {
                    int index=i;
                    var item=new MenuEntry(Engine.Modes[index],MenuStyle.ModeIcons[index]) { Checked=prefs.Mode==index, Enabled=open==null && !busy };
                    item.Click += delegate {
                        prefs.Mode=index;
                        try { prefs.Save(); } catch (Exception ex) { Alert(ex.Message); }
                        Invalidate();
                    };
                    options.Items.Add(item);
                }
                options.Items.Add(new ToolStripSeparator());
                options.Items.Add(new MenuEntry("偏好设置",Glyph.Settings,delegate { BeginInvoke(new Action(PreferencesDialog)); }));
                options.Items.Add(new MenuEntry("退出增强器",Glyph.Exit,delegate { Application.Exit(); }));
                menuStyle.Apply(options,DeviceDpi,Screen.FromControl(this).WorkingArea.Height);
                // 首次打开时 WinForms 在动态填充前按空菜单设置了 Cancel。
                e.Cancel=false;
            };
            MouseEnter += delegate { hover=true; Invalidate(); };
            MouseLeave += delegate { hover=false; Invalidate(); };
            MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button==MouseButtons.Right || rightPart)
                    options.Show(this, new Point(0,-Math.Max(4,Height/6)), ToolStripDropDownDirection.AboveRight);
                else if (e.Button==MouseButtons.Left) BeginReview(true);
            };
            // 悬浮按钮不抢输入焦点，点击原窗口时不一定触发菜单失焦。
            menuMouse=OnMenuMouse;
            options.Opened += delegate {
                Invalidate();
                const int WH_MOUSE_LL=14;
                if (menuHook==IntPtr.Zero)
                    menuHook=SetWindowsHookEx(WH_MOUSE_LL,menuMouse,GetModuleHandle(null),0);
            };
            options.Closed += delegate { StopMenuWatch(); Invalidate(); ScheduleRelease(); };
            idle.Tick += delegate {
                if (checking || busy || open!=null || options.Visible || hover && Visible) return;
                idle.Stop();
                // 仅在启动或交互结束后回收一次，避免频繁清空正在使用的页面。
                GC.Collect();
                EmptyWorkingSet(GetCurrentProcess());
                sinceRelease.Restart();
            };
            ScheduleRelease();
            poll.Tick += async delegate { await RefreshPosition(); };
            poll.Start();
        }

        private static bool InsideMenu(ToolStripDropDown menu, Point screenPoint)
        {
            if (!menu.Visible) return false;
            if (menu.Bounds.Contains(screenPoint)) return true;
            foreach (ToolStripItem item in menu.Items)
            {
                var parent=item as ToolStripDropDownItem;
                if (parent!=null && parent.HasDropDownItems && InsideMenu(parent.DropDown,screenPoint)) return true;
            }
            return false;
        }

        private IntPtr OnMenuMouse(int code, IntPtr message, IntPtr data)
        {
            const int LeftDown=0x201, RightDown=0x204, MiddleDown=0x207;
            int kind=(int)message;
            if (code>=0 && (kind==LeftDown || kind==RightDown || kind==MiddleDown) && menuHook!=IntPtr.Zero)
            {
                // MSLLHOOKSTRUCT 的前两个整数是屏幕坐标。异步收起，原点击照常传递。
                var point=new Point(Marshal.ReadInt32(data),Marshal.ReadInt32(data,4));
                IntPtr current=menuHook;
                if (!InsideMenu(options,point))
                    options.BeginInvoke(new Action(delegate {
                        if (menuHook==current && options.Visible)
                            options.Close(ToolStripDropDownCloseReason.AppClicked);
                    }));
            }
            return CallNextHookEx(IntPtr.Zero,code,message,data);
        }

        private void StopMenuWatch()
        {
            if (menuHook==IntPtr.Zero) return;
            UnhookWindowsHookEx(menuHook);
            menuHook=IntPtr.Zero;
        }

        private void ScheduleRelease()
        {
            if (Disposing || IsDisposed) return;
            idle.Stop();
            idle.Start();
        }

        private void TrackReview(Review review)
        {
            open=review;
            idle.Stop();
            review.FormClosed += delegate { open=null; ScheduleRelease(); };
        }

        private void SetModel(string name,string effort)
        {
            try { prefs.SetModel(name,effort); }
            catch (Exception ex) { Alert(ex.Message); }
        }

        private void Alert(string text)
        {
            MessageBox.Show(text, "Astra 提示词优化", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        private void EnableShortcut()
        {
            if (hotKey) return;
            // 仅在已识别出前台 Codex 草稿时注册。主组合被占用时尝试备用组合。
            if (RegisterHotKey(Handle,1,0x4003,0x50)) shortcut="Ctrl + Alt + P";
            else if (RegisterHotKey(Handle,1,0x4007,0x50)) shortcut="Ctrl + Alt + Shift + P";
            else shortcut=null;
            hotKey=shortcut!=null;
            tray.Text="Astra 提示词优化"+(hotKey ? "  "+shortcut : "  快捷键不可用");
            tip.SetToolTip(this,"优化草稿"+(hotKey ? "  "+shortcut : "")+"\n右键选择模式、添加参考或恢复原文");
        }
        private async Task RefreshPosition()
        {
            if (checking || busy || options.Visible || open!=null) return;
            checking=true;
            try
            {
                IntPtr hwnd=Composer.GetForegroundWindow();
                if (hwnd==Handle) return;
                if (active!=null && active.Window!=hwnd) Conceal();
                int pid=Composer.ProcessId(hwnd);
                if (pid==0 || pid==ignoredPid) { Conceal(); return; }
                ignoredPid=0;
                var previous=active;
                bool quick=previous!=null && quickChecks<6;
                bool mayPrepare=prefs.Preconnect && (!sincePrepare.IsRunning || sincePrepare.Elapsed.TotalSeconds>=60);
                bool hasInput=false;
                var next=await Task.Run(()=> {
                    string path=previous!=null ? previous.Desktop : Composer.DesktopPath(pid);
                    if (path==null) ignoredPid=pid;
                    var candidate=quick && previous.StillInPlace() ? previous : Composer.Locate(hwnd,path);
                    if (mayPrepare && candidate!=null) hasInput=candidate.HasInputForPreconnect();
                    return candidate;
                });
                quickChecks=next!=null && next==previous ? quickChecks+1 : 0;
                if (IsDisposed || busy || open!=null || options.Visible) return;
                if (next==null || Composer.GetForegroundWindow()!=hwnd) { Conceal(); return; }
                active=next;
                if (mayPrepare && !hasInput) preparedFor=null;
                if (hasInput && preparedFor!=next.Identity)
                {
                    preparedFor=next.Identity;
                    sincePrepare.Restart();
                    Engine.Prepare(next.Desktop,prefs);
                }
                if (next.Space.IsEmpty)
                {
                    if (Visible) Hide();
                    hover=false;
                    EnableShortcut();
                    return;
                }
                if (Bounds != next.Space)
                {
                    Bounds=next.Space;
                    using (var path=new GraphicsPath())
                    {
                        int d=Height;
                        path.AddArc(0,0,d,d,90,180);
                        path.AddArc(Width-d,0,d,d,270,180);
                        path.CloseFigure();
                        Region=new Region(path);
                    }
                }
                if (!Visible) Show();
                EnableShortcut();
            }
            catch (Exception) { if (!IsDisposed) Conceal(); }
            finally { checking=false; }
        }
        private void Conceal()
        {
            if (hotKey) { UnregisterHotKey(Handle,1); hotKey=false; }
            if (active!=null) { shortcut=null; tray.Text="Astra 提示词优化"; }
            if (Visible)
            {
                Hide();
                hover=false;
                if (!sinceRelease.IsRunning || sinceRelease.Elapsed.TotalSeconds>=60) ScheduleRelease();
            }
            active=null;
            preparedFor=null;
        }
        private void PreferencesDialog()
        {
            if (open!=null) { open.Activate(); return; }
            busy=true;
            Conceal();
            try { Review.EditPreferences(prefs); } finally { busy=false; ScheduleRelease(); }
        }
        private void BeginReview(bool start)
        {
            if (busy || open!=null || active==null) return;
            Composer snapshot=active;
            Conceal();
            try
            {
                var current=Composer.Locate(snapshot.Window,snapshot.Desktop);
                if (current==null || current.Identity!=snapshot.Identity) { Alert("输入框已切换，请重新点击。"); return; }
                string draft=current.Draft();
                if (string.IsNullOrWhiteSpace(draft)) { Alert("请先在 Codex 输入框中写下草稿。"); return; }
                TrackReview(new Review(current,prefs,draft,start));
                open.Applied=delegate(string before,string after) { oldDraft=before; optimized=after; undoId=current.Identity; };
                open.Show();
                open.Activate();
            }
            catch (Exception ex) { if (open!=null) open.Dispose(); open=null; ScheduleRelease(); Alert(ex.Message); }
        }
        private async void Undo()
        {
            if (active==null || active.Identity!=undoId || busy) return;
            var target=active;
            busy=true;
            Conceal();
            try { await target.Apply(optimized,oldDraft); undoId=optimized=oldDraft=null; }
            catch (Exception ex) { Alert(ex.Message); }
            finally { busy=false; }
        }
        protected override void WndProc(ref Message msg)
        {
            if (msg.Msg==0x312 && msg.WParam==new IntPtr(1) && active!=null &&
                Composer.GetForegroundWindow()==active.Window) BeginReview(true);
            base.WndProc(ref msg);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(options.Visible || hover ? Color.FromArgb(202,241,232) : Color.FromArgb(224,246,240));
            float h=Height;
            using (var brush=new SolidBrush(Review.Accent))
            using (var pen=new Pen(Review.Accent,Math.Max(1.4f,h*.045f)))
            {
                float x=h*.5f, y=h*.52f, r=h*.25f;
                g.FillPolygon(brush,new[]{new PointF(x,y-r),new PointF(x+r*.3f,y-r*.3f),
                    new PointF(x+r,y),new PointF(x+r*.3f,y+r*.3f),new PointF(x,y+r),
                    new PointF(x-r*.3f,y+r*.3f),new PointF(x-r,y),new PointF(x-r*.3f,y-r*.3f)});
                g.FillEllipse(brush,x+r*.6f,y-r*1.13f,h*.1f,h*.1f);
                if (Width < h*2.6f) return;
                using (var f=new Font("Microsoft YaHei UI",h*.39f,FontStyle.Regular,GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, prefs.Mode==0 ? "优化" : Engine.Modes[prefs.Mode].Substring(0,2),
                        f,new Rectangle((int)(h*.85),0,Width-(int)(h*1.62),Height),Review.Accent,
                        TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                x=Width-h*.43f;
                using (var divider=new Pen(Color.FromArgb(52,Review.Accent)))
                    g.DrawLine(divider,Width-h*.83f,h*.29f,Width-h*.83f,h*.71f);
                pen.StartCap=pen.EndCap=LineCap.Round;
                pen.LineJoin=LineJoin.Round;
                float dy=(options.Visible ? -1 : 1)*h*.058f;
                g.DrawLines(pen,new[]{new PointF(x-h*.115f,y-dy),new PointF(x,y+dy),new PointF(x+h*.115f,y-dy)});
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopMenuWatch();
                poll.Dispose();
                idle.Dispose();
                if (hotKey) UnregisterHotKey(Handle,1);
                tray.Visible=false;
                tray.Dispose(); tip.Dispose(); options.Dispose();
                menuStyle.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class App
    {
        internal const string Version="0.1.10";
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [STAThread]
        private static void Main()
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using (var single=new Mutex(true,@"Local\AstraPrompt.Composer.v1",out first))
            {
                if (!first) return;
                try
                {
                    var settings=Preferences.Read();
                    using (var badge=new Badge(settings)) Application.Run();
                }
                catch (Exception ex) { MessageBox.Show(ex.Message,"Astra 提示词优化"); }
                finally { OptimizerServer.Shutdown(); }
            }
        }
    }
}
