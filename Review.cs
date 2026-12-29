using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Diagnostics;

namespace AstraPrompt
{
    internal class Review : Form
    {
        internal static readonly Color Ink = Color.FromArgb(30, 44, 59);
        internal static readonly Color Accent = Color.FromArgb(0, 105, 93);
        internal static readonly Color Paper = Color.FromArgb(246, 248, 249);
        internal static Button ActionButton(string title, int width, bool primary = false)
        {
            var b = new Button { Text = title, Width = width, Height = 34, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink,
                Cursor = Cursors.Hand, Margin = new Padding(4, 3, 4, 3) };
            b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(208,218,221);
            return b;
        }
        private static TextBox Box(bool readOnly)
        {
            return new TextBox { Multiline=true, ReadOnly=readOnly, Dock=DockStyle.Fill, AcceptsReturn=true,
                BackColor=Color.White, BorderStyle=BorderStyle.None, ScrollBars=ScrollBars.Vertical,
                ForeColor=Ink, Font=new Font("Microsoft YaHei UI", 10.5f), MaxLength=200000 };
        }
        private static Panel Surface(Control child)
        {
            var p = new Panel { Dock=DockStyle.Fill, Padding=new Padding(12), BackColor=Color.White, Margin=new Padding(4,0,4,0) };
            p.Controls.Add(child);
            return p;
        }
        internal static Label Caption(string text)
        {
            return new Label { Text=text, TextAlign=ContentAlignment.MiddleLeft, AutoSize=true, Margin=new Padding(4,9,6,4) };
        }
        internal static ComboBox Choice(string[] items, int selected, int width)
        {
            var combo = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, Width=width, Margin=new Padding(4,6,7,4) };
            combo.Items.AddRange(items);
            combo.SelectedIndex=selected;
            return combo;
        }
        private readonly Composer target;
        private readonly Preferences prefs;
        private readonly string original;
        private readonly TextBox before = Box(true), after = Box(false), notes = Box(false);
        private readonly Button apply = ActionButton("替换草稿", 108, true), run = ActionButton("重新优化", 103);
        private readonly Button copy = ActionButton("复制", 77), settings = ActionButton("偏好", 73);
        private readonly Label status = new Label { Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true };
        private readonly ComboBox mode, model, strength;
        private readonly CheckBox includeContext = new CheckBox {
            Text="加入上下文", AutoSize=true, Margin=new Padding(6,10,12,5)
        };
        private string ReferenceText { get { return includeContext.Checked ? notes.Text : ""; } }
        private readonly Stopwatch elapsed = new Stopwatch();
        private readonly Label outputLabel = Caption("优化稿  ·  可直接编辑");
        private string stage;
        private int stageStart;
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval=500 };
        private bool changingModel;
        private readonly FlowLayoutPanel bar = new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=false };
        private CancellationTokenSource pending;
        private bool applying;
        private string awaitingReadback;
        internal Action<string, string> Applied;

        internal Review(Composer owner, Preferences options, string draft, bool start)
        {
            target = owner;
            prefs = options;
            original = draft;
            Text = "提示词优化  ·  Astra";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor=Paper;
            ForeColor=Ink;
            StartPosition=FormStartPosition.CenterScreen;
            AutoScaleMode=AutoScaleMode.Dpi;
            AutoScaleDimensions=new SizeF(96,96);
            MinimumSize=new Size(730,455);
            ClientSize=new Size(790,465);
            var layout = new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(16,12,16,12), ColumnCount=2, RowCount=7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            foreach (int height in new[] {48,34,0,44,96,40,43})
                layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.Absolute,height));
            Controls.Add(layout);
            mode=Choice(Engine.Modes,prefs.Mode,108);
            var top = new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=false };
            string[] names=Engine.ModelNames(prefs.Model);
            model=Choice(names,Array.IndexOf(names,prefs.Model),172);
            model.DropDownWidth=245;
            model.AccessibleName="优化模型";
            strength=Choice(Engine.EffortLabels,Array.IndexOf(Engine.Efforts,prefs.Effort),111);
            strength.AccessibleName="推理强度";
            top.Controls.AddRange(new Control[] { Caption("优化方式"),mode,Caption("模型"),model,Caption("推理"),strength,settings });
            layout.Controls.Add(top,0,0);
            layout.SetColumnSpan(top,2);
            var originalLabel=Caption("原始草稿");
            layout.Controls.Add(originalLabel,0,1);
            layout.Controls.Add(outputLabel,1,1);
            before.Text=WindowsLines(draft);
            var originalArea=Surface(before);
            layout.Controls.Add(originalArea,0,2);
            layout.Controls.Add(Surface(after),1,2);
            var compare=new CheckBox { Text="对照原稿", AutoSize=true, Margin=new Padding(4,10,12,5) };
            var recent=ActionButton("读取近期对话",128);
            var project=ActionButton("读取项目规则",128);
            var clear=ActionButton("清空",70);
            bar.Controls.AddRange(new Control[]{ compare,includeContext,recent,project,clear });
            layout.Controls.Add(bar,0,3);
            layout.SetColumnSpan(bar,2);
            var noteArea=Surface(notes);
            layout.Controls.Add(noteArea,0,4);
            layout.SetColumnSpan(noteArea,2);
            originalLabel.Visible=originalArea.Visible=false;
            layout.ColumnStyles[0].Width=0;
            compare.CheckedChanged += delegate {
                layout.SuspendLayout();
                originalLabel.Visible=originalArea.Visible=compare.Checked;
                layout.ColumnStyles[0].Width=compare.Checked ? 50 : 0;
                layout.ResumeLayout();
            };
            recent.Visible=project.Visible=clear.Visible=noteArea.Visible=false;
            layout.RowStyles[4].Height=0;
            includeContext.CheckedChanged += delegate {
                bool enabled=includeContext.Checked;
                layout.SuspendLayout();
                recent.Visible=project.Visible=clear.Visible=noteArea.Visible=enabled;
                layout.RowStyles[4].Height=enabled ? 96*DeviceDpi/96f : 0;
                layout.ResumeLayout();
                if (enabled)
                {
                    notes.Focus();
                    Say("可粘贴参考内容，或点击读取按钮。优化前可以编辑。");
                }
                else
                {
                    notes.Clear();
                    Say("已清空上下文，下次只优化当前草稿。");
                }
            };
            layout.Controls.Add(status,0,5);
            layout.SetColumnSpan(status,2);
            var buttons=new FlowLayoutPanel { Dock=DockStyle.Fill, FlowDirection=FlowDirection.RightToLeft, WrapContents=false };
            var close=ActionButton("取消",86);
            buttons.Controls.AddRange(new Control[]{ apply, copy, run, close });
            layout.Controls.Add(buttons,0,6);
            layout.SetColumnSpan(buttons,2);
            CancelButton=close;
            close.Click += delegate { Close(); };
            settings.Click += delegate { Configure(); };
            model.SelectionChangeCommitted += delegate { ChangeModel(); };
            strength.SelectionChangeCommitted += delegate { ChangeModel(); };
            mode.SelectedIndexChanged += delegate { MarkChanged(); };
            notes.TextChanged += delegate { MarkChanged(); };
            recent.Click += delegate { AddNotes(() => target.RecentText()); };
            project.Click += delegate {
                if (string.IsNullOrEmpty(prefs.Project) && !Configure()) return;
                AddNotes(() => Engine.ProjectNotes(prefs.Project));
            };
            clear.Click += delegate { notes.Clear(); };
            run.Click += async delegate {
                if (pending==null) { await Generate(); return; }
                clock.Stop();
                run.Enabled=false;
                Say("正在取消优化…");
                pending.Cancel();
            };
            clock.Tick += delegate { ShowElapsed(); };
            copy.Click += delegate {
                try { Clipboard.SetText(after.Text); Say("已复制优化稿。"); } catch (Exception ex) { Say(ex.Message,true); }
            };
            apply.Click += async delegate { await Replace(); };
            after.TextChanged += delegate { RefreshActions(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (applying) e.Cancel=true;
                if (pending != null) pending.Cancel();
            };
            FormClosed += delegate { clock.Dispose(); };
            Shown += async delegate {
                if (start && Engine.IsAcknowledgment(original,mode.SelectedIndex,prefs.Custom,ReferenceText))
                {
                    after.Text=before.Text;
                    run.Text="用模型优化";
                    Say("这是一句简短确认，已直接保留原文。可加入对话后再用模型展开。");
                }
                else if (start) await Generate();
                else { run.Text="开始优化"; includeContext.Checked=true; }
            };
            RefreshActions();
        }

        private bool Configure()
        {
            if (!EditPreferences(prefs)) return false;
            if (!model.Items.Contains(prefs.Model)) model.Items.Add(prefs.Model);
            model.SelectedItem=prefs.Model;
            strength.SelectedIndex=Array.IndexOf(Engine.Efforts,prefs.Effort);
            MarkChanged();
            return true;
        }

        private void ChangeModel()
        {
            if (model.SelectedIndex<0 || strength.SelectedIndex<0) return;
            string name=(string)model.SelectedItem;
            string effort=Engine.Efforts[strength.SelectedIndex];
            if (prefs.Model==name && prefs.Effort==effort) return;
            try { prefs.SetModel(name,effort); }
            catch (Exception ex)
            {
                model.SelectedItem=prefs.Model;
                strength.SelectedIndex=Array.IndexOf(Engine.Efforts,prefs.Effort);
                Say(ex.Message,true);
                return;
            }
            if (pending!=null)
            {
                changingModel=true;
                clock.Stop();
                pending.Cancel();
            }
            MarkChanged();
        }

        private static string WindowsLines(string s) { return s.Replace("\r\n","\n").Replace("\n","\r\n"); }
        private void Say(string info, bool error=false)
        {
            status.Text=info;
            status.ForeColor=error ? Color.Firebrick : Accent;
        }
        private void AddNotes(Func<string> obtain)
        {
            try { notes.AppendText(WindowsLines(obtain()) + "\r\n"); }
            catch (Exception ex) { Say(ex.Message,true); }
        }
        private void MarkChanged()
        {
            Say("点「" + (pending!=null ? "重新优化" : run.Text) + "」用当前设置改写原稿。");
        }
        private void RefreshActions()
        {
            bool idle = pending == null && !applying;
            string result=Composer.Clean(after.Text);
            bool unchanged=result==original;
            copy.Enabled=idle && !string.IsNullOrWhiteSpace(after.Text);
            apply.Enabled=copy.Enabled && !unchanged;
            if (result==awaitingReadback) apply.Text=applying ? "正在核对…" : "重新核对";
            else apply.Text=applying ? "正在替换…" : unchanged ? "与原文相同" : "采用";
            mode.Enabled=settings.Enabled=idle;
            model.Enabled=strength.Enabled=!applying;
            run.Enabled=!applying;
            after.ReadOnly=!idle;
            notes.ReadOnly=!idle;
            foreach (Control control in bar.Controls)
                if (control is Button || control==includeContext) control.Enabled=idle;
        }
        private void ShowElapsed()
        {
            if (pending==null || pending.IsCancellationRequested) return;
            int seconds=(int)elapsed.Elapsed.TotalSeconds;
            Say(stage + "  ·  本阶段 " + (seconds-stageStart) + " 秒  ·  共 " + seconds + " 秒"
                + (seconds>=15 ? "  ·  可随时取消，原稿已保留。超时上限 3 分钟。" : ""));
        }

        private async Task Generate()
        {
            var operation=new CancellationTokenSource();
            pending=operation;
            string previous=after.Text;
            bool previewing=false, completed=false;
            changingModel=false;
            stage="正在启动 Codex";
            stageStart=0;
            elapsed.Restart();
            clock.Start();
            run.Text="取消优化";
            outputLabel.Text=previous.Length==0 ? "优化稿  ·  等待结果" : "上次的优化稿  ·  正在重新优化";
            RefreshActions();
            ShowElapsed();
            var progress=new Progress<Engine.RewriteProgress>(update => {
                if (IsDisposed || pending!=operation || operation.IsCancellationRequested) return;
                if (stage!=update.Stage)
                {
                    stage=update.Stage;
                    stageStart=(int)elapsed.Elapsed.TotalSeconds;
                }
                if (update.Preview!=null)
                {
                    previewing=true;
                    outputLabel.Text="优化稿  ·  预览中，完成后可编辑";
                    after.Text=WindowsLines(update.Preview);
                }
                ShowElapsed();
            });
            try
            {
                await Task.Yield();
                operation.Token.ThrowIfCancellationRequested();
                if (mode.SelectedIndex != prefs.Mode) { prefs.Mode=mode.SelectedIndex; prefs.Save(); }
                string prompt=Engine.Instruction(original, mode.SelectedIndex, prefs.Custom, ReferenceText);
                var result=await Engine.Rewrite(Engine.LocateCli(target.Desktop),prefs,prompt,operation.Token,progress);
                operation.Token.ThrowIfCancellationRequested();
                if (IsDisposed) return;
                after.Text=WindowsLines(result);
                completed=true;
                Say(prefs.Model + "  ·  " + elapsed.Elapsed.TotalSeconds.ToString("F1") + " 秒  ·  "
                    + (string.IsNullOrWhiteSpace(ReferenceText) ? "仅草稿" : "含上下文") + "  ·  采用后手动发送。");
            }
            catch (OperationCanceledException) { if (!IsDisposed && !changingModel) Say("已取消优化。"); }
            catch (Exception ex) { if (!IsDisposed) Say(ex.Message,true); }
            finally
            {
                pending=null;
                operation.Dispose();
                if (!IsDisposed)
                {
                    clock.Stop();
                    if (previewing && !completed) after.Text=previous;
                    outputLabel.Text="优化稿  ·  可直接编辑";
                    run.Text="重新优化";
                    RefreshActions();
                }
            }
        }
        private async Task Replace()
        {
            if (applying || pending!=null) return;
            applying=true;
            RefreshActions();
            string result=Composer.Clean(after.Text);
            bool recheck=result==awaitingReadback;
            Say(recheck ? "正在重新核对原输入框，不会再次写入…" : "正在核对原输入框并回填编辑后的内容…");
            try
            {
                var written=recheck ? await target.Recheck(original,result) : await target.Apply(original,result);
                if (Applied != null) Applied(original,written);
                applying=false;
                Close();
            }
            catch (Composer.ReadbackUnavailableException)
            {
                awaitingReadback=result;
                Activate();
                Say("暂时无法确认内容是否稳定。点「重新核对」只检查文字，不会重复写入。");
            }
            catch (System.Windows.Automation.ElementNotAvailableException)
            {
                Activate();
                Say("原输入框已刷新，编辑稿已保留。请返回原聊天后重试或复制。",true);
            }
            catch (Exception ex) { Activate(); Say(ex.Message,true); }
            finally
            {
                // 即使只写入了一部分或恢复剪贴板时出错，再次点击也只核对同一份编辑稿。
                if (target.WriteStarted) awaitingReadback=result;
                applying=false;
                if (!IsDisposed) RefreshActions();
            }
        }

        internal static bool EditPreferences(Preferences p)
        {
            using (var f=new Form { Text="Astra  ·  偏好设置", Font=new Font("Microsoft YaHei UI",9.5f), BackColor=Paper,
                ForeColor=Ink, ClientSize=new Size(570,451), StartPosition=FormStartPosition.CenterScreen, MaximizeBox=false,
                AutoScaleMode=AutoScaleMode.Dpi, FormBorderStyle=FormBorderStyle.FixedDialog })
            {
                f.AutoScaleDimensions=new SizeF(96,96);
                string[] names=Engine.ModelNames(p.Model);
                var model=Choice(names,Array.IndexOf(names,p.Model),219);
                model.DropDownStyle=ComboBoxStyle.DropDown;
                var strength=Choice(Engine.EffortLabels,Array.IndexOf(Engine.Efforts,p.Effort),114);
                var folder=new TextBox { Text=p.Project, Width=390, Margin=new Padding(4,7,4,0) };
                var browse=ActionButton("选择目录",112);
                browse.Click += delegate {
                    using (var d=new FolderBrowserDialog { SelectedPath=folder.Text, ShowNewFolderButton=false })
                        if (d.ShowDialog()==DialogResult.OK) folder.Text=d.SelectedPath;
                };
                var extra=new TextBox { Multiline=true, Text=p.Custom, ScrollBars=ScrollBars.Vertical, Width=515, Height=116, MaxLength=4000 };
                var preconnect=new CheckBox { Text="输入时提前连接  ·  点击优化后才提交草稿", AutoSize=true,
                    Checked=p.Preconnect, Margin=new Padding(4,6,4,6) };
                var save=ActionButton("保存偏好",106,true);
                var cancel=ActionButton("取消",90);
                cancel.DialogResult=DialogResult.Cancel;
                var body=new FlowLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(18,10,15,10),AutoScroll=true };
                Control[] line1={ Caption("模型"),model,Caption("推理强度"),strength };
                body.Controls.AddRange(line1);
                body.SetFlowBreak(strength,true);
                foreach (Control c in new Control[] { Caption("项目目录  ·  在预览中点「读取项目规则」时读取"),folder,browse,
                    Caption("个人改写规则  ·  应用于所有模式"),extra,preconnect,Caption("快捷键  Ctrl + Alt + P     ·     仅在 Codex 窗口内生效"),save,cancel })
                {
                    body.Controls.Add(c);
                    body.SetFlowBreak(c,c!=folder && c!=save);
                }
                f.Controls.Add(body);
                f.CancelButton=cancel;
                save.Click += delegate {
                    var candidate=new Preferences { Model=model.Text.Trim(), Effort=Engine.Efforts[strength.SelectedIndex],
                        Project=folder.Text.Trim(), Custom=extra.Text, Mode=p.Mode, Preconnect=preconnect.Checked };
                    if (!System.Text.RegularExpressions.Regex.IsMatch(candidate.Model,@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,80}\z"))
                    { MessageBox.Show("请输入有效模型标识，例如 gpt-6.3-astra。"); return; }
                    try { candidate.Save(); }
                    catch (Exception ex) { MessageBox.Show(ex.Message); return; }
                    p.Model=candidate.Model; p.Effort=candidate.Effort; p.Project=candidate.Project; p.Custom=candidate.Custom;
                    p.Preconnect=candidate.Preconnect;
                    f.DialogResult=DialogResult.OK;
                };
                return f.ShowDialog()==DialogResult.OK;
            }
        }
    }
}
