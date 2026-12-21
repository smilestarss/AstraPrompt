using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace AstraPrompt
{
    public sealed class Preferences
    {
        public string Model = "gpt-6.3-astra";
        public string Effort = "low";
        public int Mode = 0;
        public string Custom = "";
        public string Project = "";
        public bool Preconnect = true;

        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AstraPrompt");
        private static readonly string FileName = Path.Combine(Folder, "preferences.xml");

        public static Preferences Read()
        {
            if (!File.Exists(FileName))
            {
                var defaults = new Preferences();
                defaults.Save();
                return defaults;
            }
            using (var file = File.OpenRead(FileName))
            {
                // 固定的五项偏好直接读写，避免常驻进程加载动态序列化程序集。
                var xml=new XmlDocument { XmlResolver=null, PreserveWhitespace=true };
                using (var reader=XmlReader.Create(file,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit }))
                    xml.Load(reader);
                var root=xml.DocumentElement;
                if (root==null || root.Name!="Preferences") throw new InvalidDataException("偏好设置格式错误。");
                var p=new Preferences();
                if (root["Model"]!=null) p.Model=root["Model"].InnerText;
                if (root["Effort"]!=null) p.Effort=root["Effort"].InnerText;
                if (root["Mode"]!=null) int.TryParse(root["Mode"].InnerText,out p.Mode);
                if (root["Custom"]!=null) p.Custom=root["Custom"].InnerText;
                if (root["Project"]!=null) p.Project=root["Project"].InnerText;
                if (root["Preconnect"]!=null) p.Preconnect=XmlConvert.ToBoolean(root["Preconnect"].InnerText);
                if (p.Mode < 0 || p.Mode >= Engine.Modes.Length) p.Mode = 0;
                if (!Engine.Efforts.Contains(p.Effort)) p.Effort = "low";
                return p;
            }
        }

        internal void SetModel(string name,string effort)
        {
            string oldName=Model, oldEffort=Effort;
            Model=name;
            Effort=effort;
            try { Save(); }
            catch
            {
                Model=oldName;
                Effort=oldEffort;
                throw;
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            string temp = FileName + ".tmp";
            using (var writer=XmlWriter.Create(temp,new XmlWriterSettings { Indent=true, NewLineHandling=NewLineHandling.Entitize }))
            {
                writer.WriteStartElement("Preferences");
                writer.WriteElementString("Model",Model);
                writer.WriteElementString("Effort",Effort);
                writer.WriteElementString("Mode",XmlConvert.ToString(Mode));
                writer.WriteElementString("Custom",Custom);
                writer.WriteElementString("Project",Project);
                writer.WriteElementString("Preconnect",XmlConvert.ToString(Preconnect));
                writer.WriteEndElement();
            }
            if (File.Exists(FileName)) File.Replace(temp, FileName, null);
            else File.Move(temp, FileName);
        }
    }

    internal static class Engine
    {
        internal static readonly string[] Efforts = { "low", "medium", "high", "xhigh" };
        internal static readonly string[] EffortLabels = { "低 · 快速", "中 · 均衡", "高 · 深入", "极高" };

        // 模型目录还包含较长的指令，只读取下拉框用到的两项。
        private static string[] ReadModels(Stream file)
        {
            var names=new List<string>();
            using (var reader=JsonReaderWriterFactory.CreateJsonReader(file,new XmlDictionaryReaderQuotas()))
            {
                if (!reader.ReadToDescendant("models") || reader.Depth!=1) return names.ToArray();
                reader.ReadStartElement("models");
                while (reader.IsStartElement("item"))
                {
                    string slug=null, visibility=null;
                    reader.ReadStartElement("item");
                    while (reader.IsStartElement())
                    {
                        if (reader.LocalName=="slug") slug=reader.ReadElementContentAsString();
                        else if (reader.LocalName=="visibility") visibility=reader.ReadElementContentAsString();
                        else reader.Skip();
                    }
                    reader.ReadEndElement();
                    if (visibility=="list" && !string.IsNullOrWhiteSpace(slug)) names.Add(slug);
                }
                reader.ReadEndElement();
            }
            return names.ToArray();
        }
        private static readonly string CodexDirectory = Environment.GetEnvironmentVariable("CODEX_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        private static readonly string CatalogPath = Path.Combine(CodexDirectory,"models_cache.json");
        private static readonly string EditorHome = Path.Combine(CodexDirectory,"astra-prompt");
        private static DateTime catalogTime;
        private static string[] models = new string[0];

        internal static string[] ModelNames(string current)
        {
            try
            {
                var modified=File.GetLastWriteTimeUtc(CatalogPath);
                if (modified!=catalogTime && File.Exists(CatalogPath))
                {
                    using (var file=new FileStream(CatalogPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete))
                    {
                        models=ReadModels(file);
                        catalogTime=modified;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SerializationException) { }
            catch (System.Xml.XmlException) { }
            return models.Concat(new[] { current, "gpt-6.3-astra" }).Distinct().ToArray();
        }

        internal static bool IsAcknowledgment(string draft, int mode, string extra, string context)
        {
            return mode==0 && string.IsNullOrWhiteSpace(extra) && string.IsNullOrWhiteSpace(context)
                && Regex.IsMatch(draft.Trim(), @"\A(可以|好的?|行|收到|明白了?|谢谢|没问题|ok|yes)[。！!.]?\z", RegexOptions.IgnoreCase);
        }
        internal static readonly string[] Modes = { "智能优化", "精简表达", "深度优化", "编程开发", "科研仿真", "文献阅读", "学术写作", "自定义" };
        private static readonly string[] Guides = {
            "根据实际意图选择合适的表达。简单任务保持简短。科研、代码或文献任务只补充直接相关的约束。",
            "用最少的自然语言消除歧义和重复，尽量保留原句语气，不扩写任务。",
            "澄清任务目标、已知条件、边界和可验证的结果。只为复杂任务分步，重要缺口用待确认项，不推测答案。",
            "区分只读诊断与修改授权。明确入口、复现条件、最小修改范围和验证方式，保留用户的接口与文件限制。",
            "区分物理假设、数值方法与程序实现。保留参数、单位、符号和判据。对 MATLAB 按项目规范组织需求，不凭空添加物理机制、保存或仿真要求。",
            "辨别摘要、全文翻译、公式推导、单图和精读的范围。保留 DOI、原页码、公式编号与证据边界。不得擅自扩大到下载或归档。",
            "明确读者、论证目标、证据和体裁。保留实验数据、引用与不确定性，不虚构结果或文献。",
            "根据下方个人规则优化，未提供时忠实整理原意。"
        };

        internal static string ProjectNotes(string folder)
        {
            if (!Directory.Exists(folder)) throw new IOException("请先在偏好设置中选择项目目录。");
            var notes = new StringBuilder();
            string rules = Path.Combine(folder, "AGENTS.override.md");
            if (!File.Exists(rules)) rules = Path.Combine(folder, "AGENTS.md");
            if (File.Exists(rules))
            {
                using (var reader = new StreamReader(rules, Encoding.UTF8, true))
                {
                    var buf = new char[6001];
                    int n = reader.ReadBlock(buf, 0, buf.Length);
                    notes.AppendLine(Path.GetFileName(rules)).Append(buf, 0, Math.Min(n, 6000));
                    if (n > 6000) notes.Append("（已截取前 6000 字）");
                }
            }
            if (notes.Length==0) throw new IOException("该目录没有项目规则，可直接粘贴需要参考的内容。");
            return notes.ToString();
        }

        internal static string Instruction(string draft, int mode, string extra, string context)
        {
            var input=new StringBuilder();
            if (mode!=0) input.AppendLine(Guides[mode]);
            if (!string.IsNullOrWhiteSpace(extra)) input.AppendLine("编辑偏好：").AppendLine(extra);
            if (!string.IsNullOrWhiteSpace(context)) input.AppendLine("本次参考：").AppendLine(context);
            return input.AppendLine("草稿：").Append(draft).ToString();
        }

        internal static string LocateCli(string desktop)
        {
            string local = Path.Combine(Path.GetDirectoryName(desktop), "resources", "codex.exe");
            if (File.Exists(local)) return local;
            foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (!Path.IsPathRooted(path)) continue;
                string exe = Path.Combine(path, "codex.exe");
                if (File.Exists(exe)) return exe;
            }
            throw new FileNotFoundException("找不到本机 codex.exe，请检查 Codex 桌面端。");
        }

        [DataContract]
        private sealed class ResponseEvent
        {
            [DataMember(Name="type")] public string Type { get; set; }
            [DataMember(Name="item")] public ResponseEvent Item { get; set; }
            [DataMember(Name="phase")] public string Phase { get; set; }
            [DataMember(Name="text")] public string Text { get; set; }
            [DataMember(Name="error")] public ResponseEvent Error { get; set; }
            [DataMember(Name="message")] public string Message { get; set; }
        }

        private static async Task<string> LastError(StreamReader reader)
        {
            string error=null, line;
            while ((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null)
                if (line.StartsWith("ERROR:",StringComparison.OrdinalIgnoreCase))
                    error=line.Substring(0,Math.Min(line.Length,180));
            return error;
        }

        internal sealed class RewriteProgress
        {
            internal readonly string Stage, Preview;
            internal RewriteProgress(string stage, string preview=null) { Stage=stage; Preview=preview; }
        }

        private static ProcessStartInfo CreateStart(string cli,Preferences prefs,out DateTime rulesTime,out string common)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(prefs.Model, @"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,80}\z"))
                throw new ArgumentException("请检查模型标识。");
            if (!Efforts.Contains(prefs.Effort)) throw new ArgumentException("请检查推理强度。");
            var rules=Path.Combine(Path.GetDirectoryName(typeof(Engine).Assembly.Location),"editor.md");
            if (!File.Exists(rules)) throw new FileNotFoundException("请将 editor.md 和 AstraPrompt.exe 放在同一目录。");
            rulesTime=File.GetLastWriteTimeUtc(rules);
            if (!File.Exists(Path.Combine(EditorHome,"auth.json")))
                throw new InvalidOperationException("优化器的独立目录未连接本机 Codex 登录，请检查登录状态。");
            var utf8 = new UTF8Encoding(false);
            var start = new ProcessStartInfo {
                FileName = cli, UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
                Arguments = " --disable shell_tool --disable unified_exec --disable apps --disable plugins --disable hooks"
                    + " -c web_search=disabled -c project_doc_max_bytes=0 -c approval_policy=never"
                    + " -c skills.include_instructions=false -c skills.bundled.enabled=false -c skills.max_context_tokens=1"
                    + " -c \"model_instructions_file=" + rules.Replace('\\','/') + "\""
                    + " -c model_reasoning_effort=" + prefs.Effort
            };
            // project_doc_max_bytes 只限制项目规则，全局 AGENTS.md 由 CLI 的主目录独立加载。
            start.EnvironmentVariables["CODEX_HOME"]=EditorHome;
            ModelNames(prefs.Model);
            if (models.Contains(prefs.Model) && File.Exists(CatalogPath) && File.GetLastWriteTimeUtc(CatalogPath)==catalogTime)
                start.Arguments += " -c \"model_catalog_json=" + CatalogPath.Replace('\\','/') + "\"";
            common=start.Arguments;
            start.Arguments="app-server --stdio -c sandbox_mode=read-only -c analytics.enabled=false -c model="+prefs.Model+common;
            return start;
        }

        // 预连接只使用桌面端自带的 CLI，不传递草稿、个人改写规则或参考材料。
        internal static void Prepare(string desktop,Preferences prefs)
        {
            if (!prefs.Preconnect || File.Exists(Path.Combine(EditorHome,"config.toml"))) return;
            try
            {
                string cli=Path.Combine(Path.GetDirectoryName(desktop),"resources","codex.exe");
                if (!File.Exists(cli)) return;
                string common;
                DateTime rulesTime;
                var start=CreateStart(cli,prefs,out rulesTime,out common);
                OptimizerServer.Prepare(start,rulesTime,prefs.Model,prefs.Effort);
            }
            catch (Exception) { /* 点击优化时再执行完整检查并显示错误。 */ }
        }

        internal static async Task<string> Rewrite(string cli, Preferences prefs, string input, CancellationToken cancel,
            IProgress<RewriteProgress> progress)
        {
            if (input.Length > 100000) throw new ArgumentException("草稿和参考材料合计过长，请缩短后重试。");
            string common, model=prefs.Model, effort=prefs.Effort;
            DateTime rulesTime;
            var start=CreateStart(cli,prefs,out rulesTime,out common);
            // app-server 没有 exec 的 --ignore-user-config。独立目录有自定义配置时维持原有隔离。
            if (!File.Exists(Path.Combine(EditorHome,"config.toml")))
            {
                string answer=await OptimizerServer.TryRewrite(start,rulesTime,model,effort,input,cancel,progress);
                if (answer!=null) return answer;
                progress.Report(new RewriteProgress("正在切换到单次调用"));
            }
            start.Arguments="exec --json --ignore-user-config --ephemeral --skip-git-repo-check --color never --sandbox read-only"
                + common + " -m " + model + " -";
            var utf8=start.StandardOutputEncoding;
            cancel.ThrowIfCancellationRequested();
            using (var process = Process.Start(start))
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (deadline.Token.Register(delegate {
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {}
            }))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(3));
                var diagnostics = LastError(process.StandardError);
                string result = null;
                try
                {
                    byte[] data = utf8.GetBytes(input);
                    using (var stdin = process.StandardInput.BaseStream) await stdin.WriteAsync(data, 0, data.Length).ConfigureAwait(false);
                    progress.Report(new RewriteProgress("正在建立会话"));
                    var parser = new DataContractJsonSerializer(typeof(ResponseEvent));
                    string line;
                    while ((line=await process.StandardOutput.ReadLineAsync().ConfigureAwait(false))!=null)
                    {
                        if (!line.StartsWith("{",StringComparison.Ordinal)) continue;
                        ResponseEvent entry;
                        using (var stream=new MemoryStream(utf8.GetBytes(line)))
                            entry=(ResponseEvent)parser.ReadObject(stream);
                        if (deadline.IsCancellationRequested) break;
                        if (entry.Type=="thread.started") progress.Report(new RewriteProgress("会话已建立，正在提交草稿"));
                        if (entry.Type=="turn.started") progress.Report(new RewriteProgress("等待模型返回优化稿"));
                        if (entry.Type=="error" && entry.Message!=null && entry.Message.StartsWith("Reconnecting",StringComparison.OrdinalIgnoreCase))
                            progress.Report(new RewriteProgress("连接中断，正在重连"));
                        if (entry.Type=="item.completed" && entry.Item!=null && entry.Item.Type=="agent_message"
                            && entry.Item.Phase!="commentary")
                        {
                            result=(entry.Item.Text ?? "").Trim();
                            if (result.Length>0) progress.Report(new RewriteProgress("已收到优化稿，等待完成确认",result));
                        }
                        if (entry.Type=="turn.failed")
                        {
                            var failure=entry.Error==null ? null : entry.Error.Message;
                            throw new InvalidOperationException(string.IsNullOrEmpty(failure) ? "本轮优化失败，请重试。" :
                                failure.Substring(0,Math.Min(failure.Length,180)));
                        }
                        // 此时模型已完成输出，CLI 还可能花几秒钟清理会话。
                        if (entry.Type=="turn.completed" && !string.IsNullOrEmpty(result) && !deadline.IsCancellationRequested)
                            return result;
                    }
                }
                catch (IOException) { if (!deadline.IsCancellationRequested) throw; }
                cancel.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested) throw new TimeoutException("优化超过 3 分钟，请稍后重试。");
                string reason = await diagnostics;
                throw new InvalidOperationException(string.IsNullOrEmpty(reason) ? "Codex 未完成改写，请检查登录状态、模型和网络。" : reason.Substring(0, Math.Min(reason.Length, 180)));
            }
        }
    }
}
