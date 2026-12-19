using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace CollaborationChatPreview
{
    internal sealed class LiveBridge : IDisposable
    {
        private readonly Dispatcher dispatcher;
        private readonly Action<IDictionary<string, object>> receive;
        private readonly string directory;
        private Process process;
        private BlockingCollection<string> outgoing;
        private static readonly object logLock = new object();
        private void Log(string summary)
        {
            try
            {
                lock (logLock)
                {
                    string file = Path.Combine(directory, "desktop.log");
                    if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024)
                    {
                        File.Copy(file, file + ".1", true);
                        File.WriteAllText(file, "");
                    }
                    File.AppendAllText(file, DateTime.UtcNow.ToString("o") + " " + summary + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Reset()
        {
            var child = process;
            if (child == null) return;
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception error) { Log("kill-failed " + error.NativeErrorCode); }
        }
        public bool IsRunning { get { return process != null && !process.HasExited; } }

        public LiveBridge(Dispatcher dispatcher, Action<IDictionary<string, object>> receive)
        {
            this.dispatcher = dispatcher;
            this.receive = receive;
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CollaborationChatPreview", "bridge-1.01");
        }

        public void Send(object message)
        {
            Start();
            if (!outgoing.TryAdd(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(message)))
                throw new IOException("本机桥接正在关闭或待写入队列已满。");
        }

        private void Start()
        {
            if (process != null && !process.HasExited) return;
            DisposeProcess();
            string node = FindNode();
            if (node == null) throw new InvalidOperationException("找不到本机 Node.js。Agent 连接需要 Node.js 20 或更新版本。");
            Directory.CreateDirectory(directory);
            string script = Path.Combine(directory, "agent-bridge-1.1.cjs");
            string endpoint = Path.Combine(directory, "endpoint-" + Guid.NewGuid().ToString("N") + ".json");
            foreach (string name in new[] { "AgentBridge.cjs", "BridgeState.cjs" })
            using (Stream resource = typeof(LiveBridge).Assembly.GetManifestResourceStream(name))
            using (var content = new MemoryStream())
            {
                resource.CopyTo(content);
                byte[] bytes = content.ToArray();
                string dest = name == "AgentBridge.cjs" ? script : Path.Combine(directory, name);
                if (!File.Exists(dest) || !File.ReadAllBytes(dest).SequenceEqual(bytes)) File.WriteAllBytes(dest, bytes);
            }
            var child = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = node, Arguments = "\"" + script + "\" \"" + endpoint + "\"", WorkingDirectory = directory,
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                    RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                },
                EnableRaisingEvents = true
            };
            child.OutputDataReceived += (sender, args) =>
            {
                if (args.Data == null) { Dispatch(child, new Dictionary<string, object> { { "type", "pipeClosed" } }); return; }
                IDictionary<string, object> payload;
                try { payload = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(args.Data); }
                catch (Exception error)
                {
                    if (!(error is ArgumentException || error is InvalidOperationException)) throw;
                    Log("host-output invalid-json");
                    Dispatch(child, new Dictionary<string, object> { { "type", "pipeClosed" } });
                    return;
                }
                Dispatch(child, payload);
            };
            child.ErrorDataReceived += (sender, args) => { if (args.Data != null) Log("host-stderr " + System.Text.RegularExpressions.Regex.Match(args.Data, @"EPIPE|ECONNRESET|ENOENT|ENOSPC|SyntaxError|TypeError|RangeError|Unhandled|MODULE_NOT_FOUND").Value); };
            child.Exited += (sender, args) => {
                try { Log("host-exit " + child.ExitCode); } catch (InvalidOperationException) { }
                Dispatch(child, new Dictionary<string, object> { { "type", "offline" } });
            };
            process = child;
            try { if (!child.Start()) throw new InvalidOperationException("无法启动 Agent 连接。"); }
            catch { process = null; child.Dispose(); throw; }
            var writer = new StreamWriter(child.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            var queue = new BlockingCollection<string>(256);
            outgoing = queue;
            var pump = new Thread(() => {
                try
                {
                    using (writer)
                        foreach (string line in queue.GetConsumingEnumerable()) writer.WriteLine(line);
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is InvalidOperationException)) throw;
                    Log("host-input " + error.GetType().Name);
                    Dispatch(child, new Dictionary<string, object> { { "type", "pipeClosed" } });
                }
            }) { IsBackground = true };
            pump.Start();
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
        }

        private void Dispatch(Process owner, IDictionary<string, object> payload)
        {
            if (!dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(() => { if (process == owner && payload != null) receive(payload); }));
        }

        private static string FindNode()
        {
            string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
            if (File.Exists(standard)) return standard;
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(entry)) continue;
                    string candidate = Path.Combine(entry.Trim().Trim('"'), "node.exe");
                    if (Path.IsPathRooted(candidate) && File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        public void Dispose()
        {
            DisposeProcess();
        }

        private void DisposeProcess()
        {
            Process child = process;
            process = null;
            if (outgoing != null) { outgoing.CompleteAdding(); outgoing = null; }
            if (child != null) child.Dispose();
        }
    }
}
