// ML-Remote COM-Test: legt einen virtuellen COM-Port an, an dem sich ein Flex-6600 meldet. Keine Verbindung zu ML-Remote.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("ML-Remote COM-Test")]
[assembly: AssemblyProduct("ML-Remote COM-Test")]
[assembly: AssemblyCompany("DD2ML")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace MLLink
{
    // Gedachtes Radio
    class TestRig : IRig
    {
        long a = 14200000, b = 14205000; string mode = "USB"; bool split, tx; int wpm = 28; DateTime cwEnd = DateTime.MinValue;
        public event Action Changed; public event Action<string> Cw;
        void Fire() { if (Changed != null) Changed(); }
        public long FreqA { get { return a; } set { if (a != value) { a = value; Fire(); } } }
        public long FreqB { get { return b; } set { if (b != value) { b = value; Fire(); } } }
        public string Mode { get { return mode; } set { if (mode != value) { mode = value; Fire(); } } }
        public bool Split { get { return split; } set { if (split != value) { split = value; Fire(); } } }
        public bool Tx { get { return tx; } }
        public int Wpm { get { return wpm; } set { if (wpm != value) { wpm = value; Fire(); } } }
        public bool CwBusy { get { return DateTime.UtcNow < cwEnd; } }
        public void Ptt(bool on) { if (tx != on) { tx = on; Fire(); } }
        public void SendCw(string t) { var n = DateTime.UtcNow; cwEnd = (cwEnd > n ? cwEnd : n).AddMilliseconds(t.Length * 12000.0 / wpm); if (Cw != null) Cw(t); }
        public void Set(long fa, long fb, string m) { a = fa; b = fb; mode = m; split = false; Fire(); }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--server") { Headless(args); return; }
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            bool first; using (var m = new Mutex(true, "ML-Remote-COM-Test", out first)) { if (!first) { MessageBox.Show("Das Testprogramm läuft bereits.", "ML-Remote COM-Test"); return; } Application.Run(new MainForm()); }
        }
        // Ohne Fenster, nur für die Entwicklung
        static void Headless(string[] args)
        {
            var rig = new TestRig(); var dev = new UsbSerial("1-1", "MLTEST1", "ML-Remote COM-Test"); FlexCat cat = null; cat = new FlexCat(rig, s => dev.Send(Encoding.ASCII.GetBytes(s)));
            dev.Received += cat.Feed; dev.Lines += (d, r) => { Console.WriteLine("DTR={0} RTS={1} {2} Bd", d, r, dev.Baud); if (!d) cat.Reset(); }; dev.Attached += x => Console.WriteLine("eingesteckt=" + x); rig.Changed += () => { Console.WriteLine("{0} {1} split={2} tx={3}", rig.FreqA, rig.Mode, rig.Split, rig.Tx); cat.Changed(); }; rig.Cw += t => Console.WriteLine("CW: " + t);
            var s1 = new UsbIpServer(); s1.Add(dev); s1.Start(args.Length > 1 ? int.Parse(args[1]) : 32401); Console.WriteLine("Port " + s1.Port);
            string l; while ((l = Console.ReadLine()) != null) { if (l == "k3") rig.Set(7030000, 7031000, "CW"); if (l == "stop") { s1.Stop(); return; } }
            Thread.Sleep(Timeout.Infinite);
        }
    }

    class MainForm : Form
    {
        readonly TestRig rig = new TestRig(); readonly UsbSerial dev = new UsbSerial("1-1", "MLTEST1", "ML-Remote COM-Test"); readonly UsbIpServer srv = new UsbIpServer(); readonly FlexCat cat;
        readonly Label drv = new Label(), com = new Label(), freq = new Label(), info = new Label(), lines = new Label(); readonly Button go = new Button(), page = new Button(), save = new Button();
        readonly ComboBox mode = new ComboBox(); readonly NumericUpDown khz = new NumericUpDown(); readonly TextBox log = new TextBox(); readonly CheckBox poll = new CheckBox();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer(); readonly StringBuilder full = new StringBuilder(); readonly HashSet<string> seen = new HashSet<string>(), unknown = new HashSet<string>();
        string usbip, port = ""; bool busy, setting; string cw = ""; int count;
        const string URL = "https://github.com/vadimgrn/usbip-win2/releases";

        public MainForm()
        {
            Text = "ML-Remote COM-Test 0.1"; Font = new Font("Segoe UI", 9.5f); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(640, 610); MinimumSize = new Size(560, 520); StartPosition = FormStartPosition.CenterScreen;
            cat = new FlexCat(rig, s => dev.Send(Encoding.ASCII.GetBytes(s)));
            int y = 14;
            Head("1. Treiber", y); drv.SetBounds(16, y + 24, 430, 40); page.SetBounds(460, y + 22, 164, 28); page.Text = "Downloadseite öffnen"; page.Anchor = AnchorStyles.Top | AnchorStyles.Right; y += 76;
            Head("2. COM-Port", y); com.SetBounds(16, y + 24, 430, 40); go.SetBounds(460, y + 22, 164, 28); go.Anchor = AnchorStyles.Top | AnchorStyles.Right; y += 76;
            Head("3. Gedachtes Radio (Flex-6600)", y); freq.SetBounds(12, y + 20, 330, 46); freq.Font = new Font("Consolas", 24f, FontStyle.Bold); info.SetBounds(16, y + 68, 330, 22); lines.SetBounds(16, y + 90, 600, 22);
            khz.SetBounds(356, y + 28, 110, 26); khz.Minimum = 30; khz.Maximum = 54000; khz.DecimalPlaces = 2; khz.Increment = 1; mode.SetBounds(474, y + 28, 70, 26); mode.DropDownStyle = ComboBoxStyle.DropDownList; mode.Items.AddRange(new object[] { "LSB", "USB", "CW", "AM", "FM", "DIGU", "DIGL", "RTTY" });
            var r1 = Btn("wie Flex: 14.200 USB", 356, y + 60, 134, () => rig.Set(14200000, 14205000, "USB")); var r2 = Btn("wie K3S: 7.030 CW", 494, y + 60, 130, () => rig.Set(7030000, 7031000, "CW")); y += 122;
            Head("4. Verkehr mit dem Logprogramm", y); poll.SetBounds(250, y - 2, 240, 24); poll.Text = "auch wiederholte Abfragen zeigen"; save.SetBounds(500, y - 4, 124, 28); save.Text = "Protokoll speichern"; save.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            log.SetBounds(16, y + 28, 608, ClientSize.Height - y - 42); log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical; log.Font = new Font("Consolas", 9f); log.BackColor = Color.White; log.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.AddRange(new Control[] { drv, page, com, go, freq, info, lines, khz, mode, r1, r2, poll, save, log });
            page.Click += (s, e) => { try { Process.Start(URL); } catch { MessageBox.Show(URL); } }; go.Click += (s, e) => Toggle(); save.Click += (s, e) => Save();
            khz.ValueChanged += (s, e) => { if (!setting) rig.FreqA = (long)Math.Round(khz.Value * 1000); }; mode.SelectedIndexChanged += (s, e) => { if (!setting && mode.SelectedItem != null) rig.Mode = (string)mode.SelectedItem; };
            rig.Changed += () => { cat.Changed(); Ui(ShowRig); }; rig.Cw += t => { cw = (cw + t); if (cw.Length > 60) cw = cw.Substring(cw.Length - 60); Add("CW-Text: " + t); Ui(ShowRig); };
            dev.Received += cat.Feed; dev.Log += Add; srv.Log += Add; cat.Traffic += OnCat;
            dev.Lines += (d, r) => { if (!d) cat.Reset(); Add("Leitungen: DTR " + (d ? "ein" : "aus") + ", RTS " + (r ? "ein" : "aus") + ", " + dev.Baud + " Bd"); Ui(ShowRig); };
            dev.Attached += on => { Add(on ? "Windows hat den Adapter eingesteckt" : "Adapter abgezogen"); if (!on) { cat.Reset(); port = ""; } Ui(ShowState); };
            tick.Interval = 1500; tick.Tick += (s, e) => { if (!busy) ShowState(); }; tick.Start();
            FormClosing += (s, e) => { if (dev.IsAttached) Detach(); srv.Stop(); };
            Add("ML-Remote COM-Test 0.1, " + Environment.OSVersion + (Environment.Is64BitOperatingSystem ? " 64 Bit" : " 32 Bit")); ShowRig(); ShowState();
        }
        void Head(string t, int y) { Controls.Add(new Label { Text = t, AutoSize = true, Location = new Point(16, y), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }); }
        Button Btn(string t, int x, int y, int w, Action a) { var b = new Button { Text = t, Font = new Font("Segoe UI", 8.25f) }; b.SetBounds(x, y, w, 28); b.Click += (s, e) => a(); return b; }
        void Ui(Action a) { if (!IsHandleCreated || IsDisposed) return; try { BeginInvoke(a); } catch (InvalidOperationException) { } }

        void ShowRig()
        {
            setting = true; string f = rig.FreqA.ToString("D8", CultureInfo.InvariantCulture); freq.Text = f.Substring(0, 2).TrimStart('0').PadLeft(1, '0') + "." + f.Substring(2, 3) + "." + f.Substring(5, 3);
            freq.ForeColor = rig.Tx ? Color.Firebrick : Color.Black; khz.Value = Math.Max(khz.Minimum, Math.Min(khz.Maximum, rig.FreqA / 1000m)); mode.SelectedItem = rig.Mode;
            info.Text = rig.Mode + (rig.Split ? "  ·  Split, TX " + (rig.FreqB / 1000m).ToString("0.00") + " kHz" : "") + "  ·  " + (rig.Tx ? "SENDEN (nur angezeigt)" : "Empfang");
            lines.Text = "DTR " + (dev.Dtr ? "ein" : "aus") + "  ·  RTS " + (dev.Rts ? "ein" : "aus") + (cw == "" ? "" : "  ·  CW: " + cw); setting = false;
        }
        void ShowState()
        {
            usbip = FindUsbip(); drv.Text = usbip == null ? "USBip ist nicht installiert. Bitte die x64-Datei laden,\ninstallieren und Windows neu starten." : "USBip gefunden."; drv.ForeColor = usbip == null ? Color.Firebrick : Color.DarkGreen;
            page.Visible = usbip == null; go.Enabled = !busy && (usbip != null || dev.IsAttached); go.Text = dev.IsAttached ? "COM-Port entfernen" : "COM-Port anlegen";
            if (dev.IsAttached && port == "") { port = FindCom(); if (port != "") Add("Windows hat " + port + " vergeben"); }
            com.Text = busy ? "Bitte warten …" : !dev.IsAttached ? "Kein COM-Port angelegt." : port == "" ? "Adapter eingesteckt, Windows richtet den COM-Port ein …" : port + " ist bereit. Im Logprogramm: Flex 6xxx, " + port + ",\nBaudrate beliebig."; com.ForeColor = port != "" ? Color.DarkGreen : Color.Black; ShowRig();
        }
        static string FindUsbip()
        {
            foreach (var d in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }) { if (string.IsNullOrEmpty(d)) continue; string p = Path.Combine(Path.Combine(d, "USBip"), "usbip.exe"); if (File.Exists(p)) return p; }
            return null;
        }
        // COM-Nummer: Windows trägt sie beim Adapter ein (VID/PID des Testgeräts), gültig nur, wenn der Port gerade vorhanden ist
        static string FindCom()
        {
            try
            {
                var live = new HashSet<string>(); using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM")) { if (k == null) return ""; foreach (var n in k.GetValueNames()) live.Add(Convert.ToString(k.GetValue(n)).TrimEnd('\0')); }
                using (var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB"))
                    foreach (var n in usb.GetSubKeyNames()) if (n.StartsWith("VID_1209&PID_0001", StringComparison.OrdinalIgnoreCase)) using (var v = usb.OpenSubKey(n)) foreach (var i in v.GetSubKeyNames()) using (var p = v.OpenSubKey(i + @"\Device Parameters")) { string c = p == null ? null : p.GetValue("PortName") as string; if (c != null && live.Contains(c)) return c; }
            }
            catch (System.Security.SecurityException) { } catch (UnauthorizedAccessException) { } catch (NullReferenceException) { }
            return "";
        }

        void Toggle()
        {
            busy = true; bool off = dev.IsAttached; ShowState();
            new Thread(() =>
            {
                try { if (off) Detach(); else Attach(); } catch (Exception e) { Add("Fehler: " + e.Message); Ui(() => MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)); }
                busy = false; Ui(ShowState);
            }) { IsBackground = true }.Start();
        }
        int hub = -1;
        void Attach()
        {
            if (srv.Port == 0) { srv.Add(dev); srv.Start(32401); Add("Adapter bereit auf 127.0.0.1:" + srv.Port); }
            string o = Run("-t " + srv.Port + " attach -r 127.0.0.1 -b " + dev.BusId + " --once --terse"); var m = Regex.Match(o, @"^\s*(\d+)\s*$", RegexOptions.Multiline); hub = m.Success ? int.Parse(m.Groups[1].Value) : -1;
            for (int i = 0; i < 60 && !dev.IsAttached; i++) Thread.Sleep(100);
            if (!dev.IsAttached) throw new Exception("USBip hat den Adapter nicht eingesteckt.\n\n" + (o.Trim() == "" ? "Wurde Windows nach der Installation neu gestartet?" : o.Trim()));
        }
        void Detach() { if (hub > 0 && usbip != null) try { Run("detach -p " + hub); } catch (Exception e) { Add(e.Message); } for (int i = 0; i < 20 && dev.IsAttached; i++) Thread.Sleep(100); dev.Stop(); hub = -1; }
        string Run(string args)
        {
            var si = new ProcessStartInfo(usbip, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; var sb = new StringBuilder();
            using (var p = new Process { StartInfo = si })
            {
                DataReceivedEventHandler h = (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); }; p.OutputDataReceived += h; p.ErrorDataReceived += h; p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } throw new Exception("usbip.exe antwortet nicht."); } p.WaitForExit();
                string o; lock (sb) o = sb.ToString(); Add("usbip " + args + " → " + p.ExitCode + (o.Trim() == "" ? "" : ": " + o.Trim())); return o;
            }
        }

        // ----- Protokoll -----
        void OnCat(string q, string a)
        {
            bool set = a == null; bool fresh; lock (full) { count++; fresh = seen.Add(q); if (a == "?;") unknown.Add(q); }
            string l = q + (a == null ? "" : "  →  " + a) + (a == "?;" ? "   (nicht unterstützt)" : ""); if (set || fresh || poll.Checked) Add(l); else lock (full) if (full.Length < 4000000) full.Append(DateTime.Now.ToString("HH:mm:ss.fff ")).Append(l).Append("\r\n");
        }
        void Add(string s)
        {
            string l = DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"; lock (full) if (full.Length < 4000000) full.Append(l);
            Ui(() => { if (log.TextLength > 60000) log.Text = log.Text.Substring(30000); log.AppendText(l); });
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (log.TextLength == 0) lock (full) log.Text = full.ToString(); }
        void Save()
        {
            using (var d = new SaveFileDialog { Filter = "Textdatei|*.txt", FileName = "ML-Remote-COM-Test_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".txt" })
                if (d.ShowDialog(this) == DialogResult.OK) { string t; lock (full) t = "Befehle gesamt: " + count + "\r\nNicht unterstützt: " + (unknown.Count == 0 ? "keine" : string.Join(" ", unknown)) + "\r\nCOM-Port: " + port + "\r\n\r\n" + full; File.WriteAllText(d.FileName, t, Encoding.UTF8); }
        }
    }
}
