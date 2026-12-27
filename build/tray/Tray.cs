// ML-Remote Tray – startet und überwacht den ML-Remote-Server (node.exe) und zeigt ein Symbol im Infobereich.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("ML-Remote")]
[assembly: AssemblyProduct("ML-Remote")]
[assembly: AssemblyCompany("DD2ML")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace MLRemote
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Global\\ML-Remote-Tray", out created))
            {
                if (!created)
                {
                    // läuft schon: nur den Browser öffnen
                    try { Process.Start(TrayApp.ReadUrl()); } catch { }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
                GC.KeepAlive(mutex);
            }
        }
    }

    class TrayApp : ApplicationContext
    {
        static readonly bool De = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";
        static string T(string de, string en) { return De ? de : en; }

        readonly string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        readonly string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ML-Remote");
        readonly NotifyIcon icon;
        readonly Control ui;
        readonly ToolStripMenuItem statusItem;
        Process node;
        IntPtr job = IntPtr.Zero;
        bool stopping;
        bool openOnReady;
        string url;
        string lastError = "";
        readonly List<DateTime> crashes = new List<DateTime>();
        readonly System.Windows.Forms.Timer restartTimer = new System.Windows.Forms.Timer();

        public TrayApp()
        {
            ui = new Control(); ui.CreateControl();
            url = ReadUrl();

            var menu = new ContextMenuStrip();
            var open = new ToolStripMenuItem(T("Station öffnen", "Open station"), null, (s, e) => OpenPath("/"));
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add(open);
            menu.Items.Add(T("Op Desk öffnen", "Open Op Desk"), null, (s, e) => OpenPath("/desk"));
            menu.Items.Add(T("Admin öffnen", "Open admin"), null, (s, e) => OpenPath("/admin"));
            menu.Items.Add(new ToolStripSeparator());
            statusItem = new ToolStripMenuItem("") { Enabled = false };
            menu.Items.Add(statusItem);
            menu.Items.Add(T("Protokoll anzeigen", "Show log"), null, (s, e) => ShowLog());
            menu.Items.Add(T("Datenordner öffnen", "Open data folder"), null, (s, e) => { Directory.CreateDirectory(dataDir); Process.Start("explorer.exe", "\"" + dataDir + "\""); });
            menu.Items.Add(T("Neu starten", "Restart"), null, (s, e) => Restart());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(T("Beenden", "Exit"), null, (s, e) => ExitApp());

            Icon ico;
            try { ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { ico = SystemIcons.Application; }
            icon = new NotifyIcon { Icon = ico, ContextMenuStrip = menu, Visible = true, Text = "ML-Remote" };
            icon.DoubleClick += (s, e) => OpenPath("/");
            icon.BalloonTipClicked += (s, e) => { if (lastError != "") ShowLog(); else OpenPath("/"); };

            restartTimer.Interval = 3000;
            restartTimer.Tick += (s, e) => { restartTimer.Stop(); StartNode(); };

            SystemEvents.SessionEnding += (s, e) => StopNode();
            CreateJob();
            StartNode();
        }

        public static string ReadUrl()
        {
            // Port aus config.json lesen (http.port), sonst 8080
            int port = 8080;
            try
            {
                string cfg = File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ML-Remote", "config.json"));
                var m = Regex.Match(cfg, "\"http\"\\s*:\\s*\\{[^}]*?\"port\"\\s*:\\s*(\\d+)", RegexOptions.Singleline);
                if (m.Success) port = int.Parse(m.Groups[1].Value);
            }
            catch { }
            return "http://localhost:" + port;
        }

        void SetStatus(string s)
        {
            statusItem.Text = s;
            string tip = "ML-Remote – " + s;
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        void OpenPath(string p)
        {
            try { Process.Start(url + p); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "ML-Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void ShowLog()
        {
            string f = Path.Combine(dataDir, "ml-remote.log");
            if (File.Exists(f)) Process.Start("notepad.exe", "\"" + f + "\"");
            else MessageBox.Show(T("Noch kein Protokoll vorhanden.", "No log yet.") + "\n" + f, "ML-Remote");
        }

        void StartNode()
        {
            string exe = Path.Combine(baseDir, "node", "node.exe");
            string script = Path.Combine(baseDir, "app", "src", "main.js");
            if (!File.Exists(exe) || !File.Exists(script))
            {
                Fail(T("Installation unvollständig – bitte ML-Remote neu installieren.", "Installation incomplete – please reinstall ML-Remote.") + "\n" + exe);
                return;
            }
            lastError = "";
            SetStatus(T("startet …", "starting …"));
            var psi = new ProcessStartInfo(exe, "\"" + script + "\"")
            {
                WorkingDirectory = Path.Combine(baseDir, "app"),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["MLR_TRAY"] = "1";
            psi.EnvironmentVariables["MLR_NO_BROWSER"] = "1";
            try
            {
                node = new Process { StartInfo = psi, EnableRaisingEvents = true };
                node.OutputDataReceived += (s, e) => OnLine(e.Data);
                node.ErrorDataReceived += (s, e) => OnLine(e.Data);
                node.Exited += (s, e) => ui.BeginInvoke(new Action(OnExited));
                node.Start();
                AssignJob(node);
                node.BeginOutputReadLine();
                node.BeginErrorReadLine();
            }
            catch (Exception ex) { Fail(T("Server konnte nicht gestartet werden: ", "Could not start server: ") + ex.Message); }
        }

        void OnLine(string line)
        {
            if (line == null) return;
            ui.BeginInvoke(new Action(() =>
            {
                var m = Regex.Match(line, @"HTTP:\s+(http://localhost:\d+)");
                if (m.Success)
                {
                    url = m.Groups[1].Value;
                    SetStatus(T("läuft · ", "running · ") + url);
                    if (openOnReady) { openOnReady = false; OpenPath("/"); }
                }
                if (line.Contains("Ersteinrichtung")) { if (url != null && statusItem.Text.Contains("localhost")) OpenPath("/"); else openOnReady = true; }
                if (line.Contains("STARTFEHLER:")) lastError = line.Substring(line.IndexOf("STARTFEHLER:") + 12).Trim();
            }));
        }

        void OnExited()
        {
            int code = 0;
            try { code = node.ExitCode; } catch { }
            if (stopping) return;
            if (code == 3) { url = ReadUrl(); StartNode(); return; } // Neustart aus der Weboberfläche
            if (code == 2)
            {
                Fail(lastError != "" ? lastError : T("Port belegt – läuft ML-Remote schon?", "Port in use – is ML-Remote already running?"));
                return;
            }
            crashes.Add(DateTime.Now);
            crashes.RemoveAll(t => (DateTime.Now - t).TotalMinutes > 3);
            if (crashes.Count >= 4)
            {
                Fail(T("Server stürzt wiederholt ab und wird nicht mehr neu gestartet. Details im Protokoll.", "Server keeps crashing and will not be restarted. See log.") + (lastError != "" ? "\n" + lastError : ""));
                return;
            }
            SetStatus(T("abgestürzt, Neustart …", "crashed, restarting …"));
            icon.ShowBalloonTip(5000, "ML-Remote", T("Server beendet (Code ", "Server exited (code ") + code + T("). Neustart in 3 s.", "). Restarting in 3 s.") + (lastError != "" ? "\n" + lastError : ""), ToolTipIcon.Warning);
            restartTimer.Start();
        }

        void Fail(string msg)
        {
            SetStatus(T("gestoppt", "stopped"));
            lastError = msg;
            icon.ShowBalloonTip(15000, "ML-Remote", msg + "\n" + T("Klicken: Protokoll anzeigen", "Click: show log"), ToolTipIcon.Error);
        }

        void StopNode()
        {
            stopping = true;
            restartTimer.Stop();
            var p = node;
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    // sauber beenden: Sender aus, Radio trennen
                    try { p.StandardInput.WriteLine("quit"); p.StandardInput.Flush(); } catch { }
                    if (!p.WaitForExit(4000)) p.Kill();
                }
            }
            catch { }
        }

        void Restart()
        {
            StopNode();
            stopping = false;
            crashes.Clear();
            url = ReadUrl();
            StartNode();
        }

        void ExitApp()
        {
            StopNode();
            icon.Visible = false;
            icon.Dispose();
            ExitThread();
        }

        // ----- Job-Objekt: node.exe endet automatisch, wenn das Tray-Programm endet (auch bei Absturz/Taskmanager) -----
        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit; public long PerJobUserTimeLimit; public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize; public UIntPtr MaximumWorkingSetSize; public uint ActiveProcessLimit;
            public UIntPtr Affinity; public uint PriorityClass; public uint SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit; public UIntPtr JobMemoryLimit; public UIntPtr PeakProcessMemoryUsed; public UIntPtr PeakJobMemoryUsed;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoType, IntPtr info, uint len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        void CreateJob()
        {
            try
            {
                job = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr ptr = Marshal.AllocHGlobal(len);
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(job, 9, ptr, (uint)len);
                Marshal.FreeHGlobal(ptr);
            }
            catch { job = IntPtr.Zero; }
        }
        void AssignJob(Process p)
        {
            try { if (job != IntPtr.Zero) AssignProcessToJobObject(job, p.Handle); } catch { }
        }
    }
}
