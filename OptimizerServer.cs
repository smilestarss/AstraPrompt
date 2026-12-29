using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AstraPrompt
{
    // 只复用本机 stdio 进程和它的连接池。每次提交新建临时 thread，完成后立即退订。
    internal sealed class OptimizerServer : IDisposable
    {
        private const int IdleMilliseconds=60000;
        private static readonly object Sync=new object();
        private static OptimizerServer idle, active;
        private static Task preparing;
        private static bool closing;
        private readonly Process process;
        private readonly StreamWriter writer;
        private readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=8000000 };
        private readonly DateTime rulesTime;
        private readonly string arguments;
        private Timer expiry;
        private int serial;
        private string lastThread;
        private string emptyThread;
        private bool submitted;
        private readonly object noticeLock=new object();
        private IProgress<Engine.RewriteProgress> connectionProgress;
        private bool connectionProblem;

        private OptimizerServer(ProcessStartInfo start,DateTime rules)
        {
            arguments=start.Arguments;
            rulesTime=rules;
            // 只接收本进程的连接事件，不写入用户配置，不记录原始诊断内容。
            start.EnvironmentVariables["RUST_LOG"]="error,codex_core::session::startup_prewarm=info,codex_core::responses_retry=warn,codex_core::client=warn";
            process=Process.Start(start);
            try
            {
                process.ErrorDataReceived+=OnDiagnostic;
                process.BeginErrorReadLine();
                writer=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)) { AutoFlush=true, NewLine="\n" };
            }
            catch { Abort(); process.Dispose(); throw; }
        }

        private void OnDiagnostic(object sender,DataReceivedEventArgs e)
        {
            string line=e.Data;
            if (string.IsNullOrEmpty(line)) return;
            string notice=null;
            if (line.Contains("codex_core::session::startup_prewarm") &&
                (line.Contains("startup websocket prewarm timed out") || Routing(line)))
                notice="预连接超时，正在重连。请检查网络或代理节点";
            else if (line.Contains("codex_core::responses_retry") && line.Contains("retrying response stream") &&
                line.Contains("\"error_kind\":\"io\""))
                notice="网络连接异常，正在重试。请检查代理节点";
            else if (line.Contains("codex_core::client") && line.Contains("falling back to HTTP"))
                notice="连接重试未成功，正在改用 HTTP";
            if (notice==null) return;
            lock (noticeLock)
            {
                if (connectionProgress==null) return;
                connectionProblem=true;
                connectionProgress.Report(new Engine.RewriteProgress(notice));
            }
        }

        private void EndConnectionWait()
        {
            lock (noticeLock) connectionProgress=null;
        }

        private void Abort()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void Dispose()
        {
            if (expiry!=null) expiry.Dispose();
            try { writer.Close(); } catch (IOException) { }
            if (!process.WaitForExit(500)) Abort();
            process.Dispose();
        }

        internal static void Shutdown()
        {
            OptimizerServer old;
            lock (Sync)
            {
                closing=true;
                old=idle;
                idle=null;
                if (active!=null) active.Abort();
            }
            if (old!=null) old.Dispose();
        }

        private void Expire(Timer timer)
        {
            lock (Sync)
            {
                if (idle!=this || expiry!=timer) return;
                idle=null;
            }
            Dispose();
        }

        private void Release(bool reusable)
        {
            lock (Sync)
            {
                active=null;
                if (reusable && !closing && !process.HasExited)
                {
                    idle=this;
                    Timer timer=null;
                    timer=new Timer(delegate { Expire(timer); },null,Timeout.Infinite,Timeout.Infinite);
                    expiry=timer;
                    timer.Change(IdleMilliseconds,Timeout.Infinite);
                    return;
                }
            }
            Dispose();
        }

        // thread/start 会让 CLI 提前建立连接。此路径没有文本输入，也不会发送 turn/start。
        internal static void Prepare(ProcessStartInfo start,DateTime rules,string model,string effort)
        {
            lock (Sync)
            {
                if (closing || active!=null || idle!=null || (preparing!=null && !preparing.IsCompleted)) return;
                preparing=Task.Run(delegate {
                    OptimizerServer server=null;
                    bool ready=false;
                    try
                    {
                        lock (Sync)
                        {
                            if (closing || active!=null || idle!=null) return;
                            active=server=new OptimizerServer(start,rules);
                        }
                        using (var deadline=new CancellationTokenSource(3000))
                        using (deadline.Token.Register(server.Abort))
                        {
                            server.emptyThread=server.Begin(model,effort,null);
                            ready=!deadline.IsCancellationRequested;
                        }
                    }
                    catch (Exception) { /* 预连接失败时由正常优化流程重新启动。 */ }
                    finally { if (server!=null) server.Release(ready); }
                });
            }
        }

        internal static Task<string> TryRewrite(ProcessStartInfo start,DateTime rules,string model,string effort,
            string input,CancellationToken cancel,IProgress<Engine.RewriteProgress> progress)
        {
            return Task.Run(delegate {
                cancel.ThrowIfCancellationRequested();
                Task pending;
                lock (Sync) pending=preparing;
                if (pending!=null && !pending.IsCompleted)
                {
                    progress.Report(new Engine.RewriteProgress("正在接入预连接"));
                    pending.Wait(cancel);
                }
                cancel.ThrowIfCancellationRequested();
                OptimizerServer server;
                lock (Sync)
                {
                    if (closing) throw new OperationCanceledException();
                    if (active!=null) throw new InvalidOperationException("正在结束上次优化，请稍后重试。");
                    server=idle;
                    idle=null;
                    if (server!=null)
                    {
                        server.expiry.Dispose();
                        if (server.process.HasExited || server.arguments!=start.Arguments || server.rulesTime!=rules ||
                            !string.Equals(Path.GetFullPath(server.process.StartInfo.FileName),
                                Path.GetFullPath(start.FileName),StringComparison.OrdinalIgnoreCase))
                        {
                            server.Dispose();
                            server=null;
                        }
                    }
                    if (server==null) server=new OptimizerServer(start,rules);
                    active=server;
                    server.submitted=false;
                }
                bool keep=false;
                try
                {
                    using (var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    using (deadline.Token.Register(server.Abort))
                    {
                        deadline.CancelAfter(15000);
                        try
                        {
                            string thread=server.emptyThread;
                            server.emptyThread=null;
                            if (thread==null) thread=server.Begin(model,effort,progress);
                            else progress.Report(new Engine.RewriteProgress("已接入预建的空会话"));
                            deadline.Token.ThrowIfCancellationRequested();
                            deadline.CancelAfter(TimeSpan.FromMinutes(3));
                            string answer=server.Generate(thread,model,effort,input,progress);
                            // 已收到完成信号。清理失败只丢弃进程，不丢弃已确认的优化稿。
                            deadline.CancelAfter(1000);
                            try { keep=server.Call("thread/unsubscribe",new { threadId=thread }).Text("status")=="unsubscribed"; }
                            catch (IOException) { }
                            catch (InvalidOperationException) { }
                            catch (ArgumentException) { }
                            cancel.ThrowIfCancellationRequested();
                            return answer;
                        }
                        catch (Exception ex)
                        {
                            cancel.ThrowIfCancellationRequested();
                            // 只允许在发送 turn/start 之前兼容回退。管道中途断开也不能重发。
                            if (!server.submitted) return null;
                            if (deadline.IsCancellationRequested) throw new TimeoutException("优化超过 3 分钟，请检查网络或代理后重试。");
                            if (ex is IOException) throw new InvalidOperationException("优化连接已断开。为避免重复提交，请手动重试。");
                            throw;
                        }
                    }
                }
                finally { server.EndConnectionWait(); server.Release(keep); }
            },cancel);
        }

        // 不同通知中的同名字段可能是字符串或对象。只读取当前事件需要的字段。
        private sealed class Fields
        {
            private readonly System.Collections.Generic.IDictionary<string,object> values;
            internal Fields(object value) { values=value as System.Collections.Generic.IDictionary<string,object>; }
            internal object this[string key]
            {
                get { object v; return values!=null && values.TryGetValue(key,out v) ? v : null; }
            }
            internal string Text(string key) { return this[key] as string; }
            internal Fields Object(string key) { return new Fields(this[key]); }
        }

        private Fields Read()
        {
            string line=process.StandardOutput.ReadLine();
            if (line==null) throw new EndOfStreamException();
            var message=new Fields(json.DeserializeObject(line));
            if (message["id"]!=null && message["method"]!=null)
                throw new InvalidOperationException("收到意外的工具或授权请求，已停止优化。");
            return message;
        }

        private static Exception Failed(Fields response)
        {
            string reason=response.Object("error").Text("message");
            if (string.IsNullOrEmpty(reason)) reason="本轮优化未完成，请重试。";
            if (Routing(reason)) reason="工作区路由连接失败，请检查网络或代理后重试。";
            return new InvalidOperationException(reason.Substring(0,Math.Min(180,reason.Length)));
        }

        private static bool Routing(string message)
        {
            return message!=null && message.IndexOf("workspace routing",StringComparison.OrdinalIgnoreCase)>=0;
        }

        private Fields Call(string method,object parameters)
        {
            int id=++serial;
            writer.WriteLine(json.Serialize(new { id,method,@params=parameters }));
            while (true)
            {
                var msg=Read();
                if (!Equals(msg["id"],id)) continue;
                if (msg["error"]!=null || msg["result"]==null) throw Failed(msg);
                return msg.Object("result");
            }
        }

        private string Begin(string model,string effort,IProgress<Engine.RewriteProgress> progress)
        {
            if (serial==0)
            {
                if (progress!=null) progress.Report(new Engine.RewriteProgress("正在启动优化服务"));
                Call("initialize",new { clientInfo=new { name="astraprompt",version=App.Version } });
                writer.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
            }
            else progress.Report(new Engine.RewriteProgress("复用优化服务，正在新建临时会话"));
            var result=Call("thread/start",new { model,ephemeral=true,approvalPolicy="never",sandbox="read-only",cwd=Path.GetTempPath() });
            var thread=result.Object("thread");
            string id=thread.Text("id");
            if (!Equals(thread["ephemeral"],true) || string.IsNullOrEmpty(id) || id==lastThread ||
                result.Text("model")!=model || result.Text("reasoningEffort")!=effort ||
                result.Object("sandbox").Text("type")!="readOnly")
                throw new InvalidOperationException("临时会话设置不匹配。");
            return lastThread=id;
        }

        private string Generate(string threadId,string model,string effort,string input,IProgress<Engine.RewriteProgress> progress)
        {
            progress.Report(new Engine.RewriteProgress("正在连接工作区，等待模型响应"));
            lock (noticeLock)
            {
                connectionProblem=false;
                connectionProgress=progress;
            }
            submitted=true;
            var ack=Call("turn/start",new { threadId,model,effort,input=new[] { new { type="text",text=input,text_elements=new object[0] } } });
            string turn=ack.Object("turn").Text("id");
            if (string.IsNullOrEmpty(turn)) throw Failed(ack);
            string answer=null;
            bool generating=false;
            string previewId=null;
            var preview=new StringBuilder();
            var throttle=new Stopwatch();
            int retries=0;
            while (true)
            {
                var msg=Read();
                string method=msg.Text("method");
                var p=msg.Object("params");
                if (p.Text("threadId")!=threadId || (p.Text("turnId")!=null && p.Text("turnId")!=turn)) continue;
                if (method=="error")
                {
                    if (!Equals(p["willRetry"],true)) throw Failed(p);
                    string message=p.Object("error").Text("message");
                    var count=System.Text.RegularExpressions.Regex.Match(message ?? "",@"Reconnecting\.*\s+(\d+/\d+)");
                    retries++;
                    string attempt=count.Success ? count.Groups[1].Value : retries.ToString();
                    string reason=Routing(message) ? "工作区路由暂不可用" : "连接中断";
                    lock (noticeLock)
                    {
                        connectionProgress=progress;
                        progress.Report(new Engine.RewriteProgress(reason+"，正在重连（"+attempt+"）"
                            +(connectionProblem ? "。请检查网络或代理节点" : "")));
                    }
                    generating=false;
                    previewId=answer=null;
                }
                // 只有明确标作最终答案的片段才预览。采用时仍以成功结束后的整条消息为准。
                var item=p.Object("item");
                if (method=="item/started" && item.Text("type")=="agentMessage" && item.Text("phase")=="final_answer")
                {
                    previewId=item.Text("id");
                    preview.Clear();
                    throttle.Reset();
                }
                if (method=="item/agentMessage/delta")
                {
                    if (!generating) EndConnectionWait();
                    string partial=null;
                    if (previewId!=null && p.Text("itemId")==previewId)
                    {
                        preview.Append(p.Text("delta"));
                        if (!throttle.IsRunning || throttle.ElapsedMilliseconds>=250)
                        {
                            partial=preview.ToString();
                            throttle.Restart();
                        }
                    }
                    if (!generating || partial!=null)
                        progress.Report(new Engine.RewriteProgress("已收到模型响应，正在生成优化稿",partial));
                    generating=true;
                }
                if (method=="item/completed" && item.Text("type")=="agentMessage" &&
                    (item.Text("phase")==null || item.Text("phase")=="final_answer"))
                {
                    answer=(item.Text("text") ?? "").Trim();
                    if (answer.Length>0) progress.Report(new Engine.RewriteProgress("已收到优化稿，等待完成确认",answer));
                }
                if (method=="turn/completed" && p.Object("turn").Text("id")==turn)
                {
                    var final=p.Object("turn");
                    if (final.Text("status")!="completed" || string.IsNullOrEmpty(answer)) throw Failed(final);
                    return answer;
                }
            }
        }
    }
}
