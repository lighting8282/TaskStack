using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;

namespace TaskStack
{
    internal static class Program
    {
        // One running copy per user session and data folder.
        private static readonly string InstanceName = "TaskStack." + System.Diagnostics.Process.GetCurrentProcess().SessionId + "." +
            BitConverter.ToString(MD5.Create().ComputeHash(Encoding.UTF8.GetBytes(Store.Home.ToLowerInvariant()))).Replace("-", "").Substring(0, 8);

        [STAThread]
        private static void Main(string[] args)
        {
            // Without this, starting from a pinned group would make our own windows stack into that group.
            Native.SetCurrentProcessExplicitAppUserModelID("TaskStack.App");
            var self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            using (var mutex = new Mutex(false, @"Local\" + InstanceName))
            {
                if (!string.Equals(self, Store.Exe, StringComparison.OrdinalIgnoreCase))
                {
                    HandOver(self, args, mutex);
                    return;
                }
                if (!Acquire(mutex, 0))
                {
                    if (!Send(args)) MessageBox.Show(NotResponding, "TaskStack");
                    return;
                }
                try
                {
                    var app = new App();
                    app.Startup += (s, e) => { Listen(app); app.Begin(args); };
                    app.Run();
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private const string NotResponding = "TaskStack is running but isn't responding. End it in Task Manager and try again.";

        /// <summary>
        /// Started from a download or build folder: install this copy if it's different, then run the
        /// installed one, so anything pinned to the taskbar points at a file that stays put.
        /// </summary>
        private static void HandOver(string self, string[] args, Mutex mutex)
        {
            if (!SameFile(self, Store.Exe))
            {
                if (!Acquire(mutex, 0))
                {
                    Send(new[] { "--quit" });
                    if (!Acquire(mutex, 8000)) { MessageBox.Show(NotResponding, "TaskStack"); return; }
                }
                try { Install(self); } finally { mutex.ReleaseMutex(); }
            }
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Store.Exe, string.Join(" ", args)) { UseShellExecute = false }))
                Native.AllowSetForegroundWindow(p.Id);
        }

        private static bool Acquire(Mutex m, int ms)
        {
            try { return m.WaitOne(ms); } catch (AbandonedMutexException) { return true; }
        }

        private static bool SameFile(string a, string b) => File.Exists(b) && File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));

        /// <summary>Shortcuts need an exe that stays put, so keep a copy in the data folder.</summary>
        private static void Install(string self)
        {
            Directory.CreateDirectory(Store.Home);
            foreach (var old in Directory.GetFiles(Store.Home, "TaskStack.old-*.exe")) try { File.Delete(old); } catch (UnauthorizedAccessException) { } catch (IOException) { }
            // An exe that's still in use can be renamed but not overwritten.
            if (File.Exists(Store.Exe)) File.Move(Store.Exe, Path.Combine(Store.Home, "TaskStack.old-" + DateTime.Now.Ticks + ".exe"));
            File.Copy(self, Store.Exe);
        }

        // ---- passing commands to the running copy ----

        private static bool Send(string[] args)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", InstanceName, PipeDirection.Out))
                {
                    pipe.Connect(3000);
                    Native.AllowSetForegroundWindow(-1); // let it bring its window to the front
                    var data = Encoding.UTF8.GetBytes(string.Join("\n", args));
                    pipe.Write(data, 0, data.Length);
                    return true;
                }
            }
            catch (Exception ex) when (ex is TimeoutException || ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        private static void Listen(App app)
        {
            var onlyMe = new PipeSecurity();
            onlyMe.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using (var pipe = new NamedPipeServerStream(InstanceName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, onlyMe))
                        {
                            pipe.WaitForConnection();
                            string text;
                            using (var r = new StreamReader(pipe, Encoding.UTF8)) text = r.ReadToEnd();
                            app.Dispatcher.BeginInvoke((Action)(() => app.Run(text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))));
                        }
                    }
                    catch (IOException ex) { App.Log(ex); Thread.Sleep(200); }
                }
            }) { IsBackground = true, Name = "Commands" }.Start();
        }
    }
}
