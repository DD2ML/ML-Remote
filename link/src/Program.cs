// ML-Remote Link: verbindet Logprogramme auf diesem PC mit ML-Remote.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("ML-Remote Link")]
[assembly: AssemblyProduct("ML-Remote Link")]
[assembly: AssemblyCompany("DD2ML")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace MLLink
{
    class Settings
    {
        public string Url = "", User = "", Pass = "", UdpHost = "127.0.0.1", UdpFormat = "N1MM"; public bool Udp, Audio, Bridge; public string BridgeRadio = "", BridgeName = "", BridgeIp = "", BridgeMode = "eco"; public string AudioProg = ""; public int AudioLevel = 100; public int UdpPort = 12060; public List<PortCfg> Ports = new List<PortCfg>();
        static string Dir { get { return Environment.GetEnvironmentVariable("MLLINK_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ML-Remote Link"); } }
        static string FileName { get { return Path.Combine(Dir, "settings.json"); } }
        public static Settings Load() { try { return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FileName, Encoding.UTF8)) ?? new Settings(); } catch (Exception) { return new Settings(); } }
        public void Save() { Directory.CreateDirectory(Dir); string t = FileName + ".tmp"; File.WriteAllText(t, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false)); if (File.Exists(FileName)) File.Delete(FileName); File.Move(t, FileName); }
        // Das Passwort liegt verschlüsselt: nur dieser Windows-Benutzer kann es wieder lesen
        public string GetPass() { try { return Pass == "" ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Pass), null, DataProtectionScope.CurrentUser)); } catch (Exception) { return ""; } }
        public void SetPass(string p) { Pass = p == "" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(p), null, DataProtectionScope.CurrentUser)); }
    }

    // Alles ohne Fenster
    class Core
    {
        public readonly Settings Cfg; public readonly Gateway Gw = new Gateway(); public readonly ProgramAudio Au = new ProgramAudio(); public readonly Bridge Br; public readonly List<LogPort> Ports = new List<LogPort>();
        public event Action Changed; public event Action<string> Notice; public event Action<string> Line; public string UdpState = "";
        readonly StringBuilder full = new StringBuilder(); readonly HashSet<string> seen = new HashSet<string>(), unknown = new HashSet<string>(); public bool Verbose;
        public Core(Settings s)
        {
            Cfg = s; Gw.Log += Add; Gw.Notice += t => { if (Notice != null) Notice(t); }; Gw.StateChanged += Fire; Gw.Qso += Udp; Au.Log += Add; Au.Changed += Fire; Au.Block += Gw.AudioBlock; Gw.AudioLive = () => Au.Live;
            Br = new Bridge(Gw); Br.Log += Add; Br.Changed += Fire;
            Gw.Changed += () => { LogPort[] a; lock (Ports) a = Ports.ToArray(); foreach (var p in a) p.RigChanged(); Fire(); };
        }
        void Fire() { if (Changed != null) Changed(); }
        public void SetBridge() { Br.Set(Cfg.Bridge, Cfg.BridgeRadio, Cfg.BridgeIp, Cfg.BridgeMode); }
        public void Start() { Audio(); SetBridge(); Gw.Start(Cfg.Url, Cfg.User, Cfg.GetPass()); foreach (var p in Cfg.Ports) Open(p); }
        public void Audio() { Gw.AudioOn = Cfg.Audio; Au.Gain = Math.Max(0, Math.Min(200, Cfg.AudioLevel)) / 100f; if (Cfg.Audio) Au.Start(Cfg.AudioProg); else Au.Stop(); }
        public void Open(PortCfg c) { var p = new LogPort(c, Gw, Add, Cat); p.Changed += Fire; lock (Ports) Ports.Add(p); p.Start(); }
        public void Close(int id) { LogPort p; lock (Ports) { p = Ports.Find(x => x.Cfg.Id == id); Ports.Remove(p); } if (p != null) p.Stop(); }
        public void Stop() { LogPort[] a; lock (Ports) { a = Ports.ToArray(); Ports.Clear(); } foreach (var p in a) p.Stop(); Usb.Server.Stop(); Au.Stop(); Br.Stop(); Gw.Stop(); }
        void Udp(Dictionary<string, object> m)
        {
            if (!Cfg.Udp) return; string call = Gateway.Str(m, "call");
            try
            {
                var l = new List<byte[]>(); if (Cfg.UdpFormat == "WSJT-X") foreach (var x in (System.Collections.IEnumerable)m["wsjtx"]) l.Add(Convert.FromBase64String((string)x)); else l.Add(Encoding.UTF8.GetBytes(Gateway.Str(m, "n1mm")));
                using (var u = new UdpClient(AddressFamily.InterNetwork)) { u.EnableBroadcast = true; foreach (var b in l) u.Send(b, b.Length, Cfg.UdpHost, Cfg.UdpPort); }
                UdpState = T.L("Zuletzt gesendet: ", "Last sent: ") + call + "  " + DateTime.Now.ToString("HH:mm"); Add("UDP " + Cfg.UdpHost + ":" + Cfg.UdpPort + " " + Cfg.UdpFormat + ": " + call);
            }
            catch (SocketException e) { UdpState = T.L("Fehler: ", "Error: ") + e.Message; Add("UDP: " + e.Message); }
            Fire();
        }
        // ----- Protokoll -----
        void Cat(string q, string a)
        {
            bool fresh; lock (full) { if (seen.Count > 2000) seen.Clear(); fresh = seen.Add(q); if (a == "?;") unknown.Add(q); }
            if (a == null || fresh || Verbose) Add(q + (a == null ? "" : "  →  " + a) + (a == "?;" ? T.L("   (nicht unterstützt)", "   (not supported)") : ""));
        }
        public void Add(string s) { string l = DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"; lock (full) { if (full.Length > 3000000) full.Remove(0, 1500000); full.Append(l); } if (Line != null) Line(l); }
        public string Full() { lock (full) return "ML-Remote Link " + Program.VERSION + ", " + Environment.OSVersion + ", Gateway " + Gw.Version + "\r\n" + T.L("Nicht unterstützt: ", "Not supported: ") + (unknown.Count == 0 ? "-" : string.Join(" ", unknown)) + "\r\n\r\n" + full; }
        public string Tail() { lock (full) return full.Length > 30000 ? full.ToString(full.Length - 30000, 30000) : full.ToString(); }
    }

    static class Program
    {
        public const string VERSION = "1.2.0";
        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls; ServicePointManager.Expect100Continue = false; ServicePointManager.DefaultConnectionLimit = 10;
            T.De = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" || Array.IndexOf(args, "--de") >= 0;
            if (Array.IndexOf(args, "--console") >= 0) { Headless(); return; }
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            bool first; using (var m = new Mutex(true, "ML-Remote-Link", out first))
            {
                if (!first) { MessageBox.Show(T.L("ML-Remote Link läuft bereits (Symbol neben der Uhr).", "ML-Remote Link is already running (icon next to the clock)."), "ML-Remote Link"); return; }
                Application.Run(new Tray()); GC.KeepAlive(m);
            }
        }
        // Ohne Fenster, nur für die Entwicklung
        static void Headless() { var c = new Core(Settings.Load()); string pw = Environment.GetEnvironmentVariable("MLLINK_PASS"); if (pw != null) c.Cfg.SetPass(pw); c.Verbose = true; c.Line += Console.Write; c.Start(); string l; while ((l = Console.ReadLine()) != null) if (l == "stop") break; c.Stop(); }
        public static Icon AppIcon() { try { using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ml-remote.ico")) return new Icon(s); } catch (Exception) { return SystemIcons.Application; } }
    }

    class Tray : ApplicationContext
    {
        readonly Core core; readonly NotifyIcon ni; readonly MainForm f; DateTime tipT = DateTime.MinValue; string tip = ""; readonly ContextMenuStrip left = new ContextMenuStrip();
        public Tray()
        {
            core = new Core(Settings.Load()); f = new MainForm(core); var h = f.Handle; GC.KeepAlive(h);
            ni = new NotifyIcon { Icon = f.Icon, Text = "ML-Remote Link", Visible = true }; var menu = new ContextMenuStrip();
            menu.Items.Add(T.L("Öffnen", "Open"), null, (s, e) => Open()); menu.Items.Add(T.L("Beenden", "Exit"), null, (s, e) => Quit()); ni.ContextMenuStrip = menu;
            // Linksklick: Liste der Radios, Fenster öffnen, Programm beenden
            left.ShowCheckMargin = true; left.ShowImageMargin = false; ni.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) ShowLeft(); };
            core.Changed += () => f.Ui(Status);
            core.Notice += t => f.Ui(() => { if (tip == t && (DateTime.Now - tipT).TotalSeconds < 20) return; tip = t; tipT = DateTime.Now; ni.ShowBalloonTip(4000, "ML-Remote Link", t, ToolTipIcon.Warning); });
            f.Quit = Quit; core.Start(); Status(); if (core.Cfg.Url == "") Open();
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        void ShowLeft()
        {
            left.Items.Clear(); var l = f.RadioItems();
            foreach (var r in l) { string id = r.Id, name = r.Name; var it = new ToolStripMenuItem(r.Text.Replace("&", "&&")) { Checked = core.Cfg.Bridge && id == core.Cfg.BridgeRadio }; it.Click += (s, e) => f.PickRadio(id, name); left.Items.Add(it); }
            if (l.Count == 0) left.Items.Add(new ToolStripMenuItem(T.L("Keine Verbindung zu ML-Remote", "Not connected to ML-Remote")) { Enabled = false });
            left.Items.Add(new ToolStripSeparator()); left.Items.Add(T.L("Öffnen", "Open"), null, (s, e) => Open()); left.Items.Add(T.L("Schließen", "Close"), null, (s, e) => Quit());
            try { SetForegroundWindow(left.Handle); } catch (Exception) { }     // sonst klappt die Liste nicht zu, wenn man daneben klickt
            left.Show(Cursor.Position, ToolStripDropDownDirection.AboveLeft);
        }
        void Open() { f.Show(); if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Normal; f.Activate(); }
        void Status() { string s = "ML-Remote Link – " + f.StateText(); ni.Text = s.Length > 63 ? s.Substring(0, 63) : s; }
        void Quit() { ni.Visible = false; f.Really = true; Cursor.Current = Cursors.WaitCursor; core.Stop(); f.Close(); ExitThread(); }
    }

    class MainForm : Form
    {
        readonly Core core; public Action Quit; public bool Really; LogForm logf; string shown = "";
        readonly TextBox url = new TextBox(), user = new TextBox(), pass = new TextBox(), uh = new TextBox(); readonly Label state = new Label(), rig = new Label(), drv = new Label(), us = new Label(); readonly Button con = new Button(), page = new Button();
        readonly ListView list = new ListView(); readonly CheckBox udp = new CheckBox(); readonly NumericUpDown up = new NumericUpDown(); readonly ComboBox uf = new ComboBox(), ap = new ComboBox(); readonly CheckBox au = new CheckBox(); readonly TrackBar al = new TrackBar(); readonly Label alt = new Label(), ast = new Label(); readonly Meter am = new Meter(); bool setting;
        readonly CheckBox br = new CheckBox(); readonly ComboBox bro = new ComboBox(), bn = new ComboBox(), bm = new ComboBox(); readonly Label bs = new Label(); string bshown = "";
        const string DOTS = "••••••••";
        public MainForm(Core c)
        {
            core = c; Text = "ML-Remote Link " + Program.VERSION; Icon = Program.AppIcon(); Font = new Font("Segoe UI", 9.5f); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(680, 814); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            int y = 14; Head(T.L("ML-Remote", "ML-Remote"), y);
            Lab(T.L("Adresse", "Address"), 16, y + 30); url.SetBounds(100, y + 27, 270, 26); Lab(T.L("Benutzer", "User"), 16, y + 62); user.SetBounds(100, y + 59, 100, 26); Lab(T.L("Passwort", "Password"), 212, y + 62); pass.SetBounds(282, y + 59, 88, 26); pass.UseSystemPasswordChar = true;
            Put(con, T.L("Verbinden", "Connect"), 386, y + 58, 120, Connect); state.SetBounds(386, y + 30, 280, 24); rig.SetBounds(16, y + 94, 650, 24); rig.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold); y += 136;
            Head(T.L("Radio im Netz bereitstellen", "Provide a radio in the network"), y); br.SetBounds(16, y + 28, 640, 24); br.Text = T.L("Als Flex im Netz dieses PCs anzeigen (Maestro, AetherSDR)", "Show as a Flex in this PC's network (Maestro, AetherSDR)");
            Lab("Radio", 16, y + 62); bro.SetBounds(100, y + 59, 220, 26); Lab(T.L("Netzwerk", "Network"), 336, y + 62); bn.SetBounds(410, y + 59, 256, 26); Lab(T.L("Datenmenge", "Data volume"), 16, y + 94); bm.SetBounds(100, y + 91, 220, 26); bs.SetBounds(336, y + 94, 330, 24); bs.AutoEllipsis = true; foreach (var x in new[] { bro, bn, bm }) x.DropDownStyle = ComboBoxStyle.DropDownList;
            bm.Items.AddRange(new object[] { T.L("Sparsam (LTE)", "Economical (LTE)"), T.L("Nur Ton, ohne Spektrum", "Audio only, no spectrum"), T.L("Voll (DSL/Kabel)", "Full (DSL/cable)") }); y += 130;
            Head(T.L("Ports für Logprogramme", "Ports for logging programs"), y); list.SetBounds(16, y + 28, 650, 116); list.View = View.Details; list.FullRowSelect = true; list.MultiSelect = false; list.HideSelection = false; list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.Columns.Add("Name", 150); list.Columns.Add(T.L("Art", "Type"), 70); list.Columns.Add(T.L("Protokoll", "Protocol"), 110); list.Columns.Add(T.L("Zustand", "Status"), 298); list.DoubleClick += (s, e) => Edit();
            Put(new Button(), T.L("Hinzufügen …", "Add …"), 16, y + 152, 120, Add); Put(new Button(), T.L("Ändern …", "Edit …"), 144, y + 152, 110, Edit); Put(new Button(), T.L("Löschen", "Delete"), 262, y + 152, 100, Del);
            drv.SetBounds(16, y + 186, 460, 24); Put(page, T.L("Downloadseite öffnen", "Open download page"), 486, y + 182, 180, () => { try { Process.Start(Usb.URL); } catch (Exception) { MessageBox.Show(Usb.URL); } }); y += 222;
            Head(T.L("Ton aus dem Logprogramm", "Audio from the logging program"), y); au.SetBounds(16, y + 28, 640, 24); au.Text = T.L("Bei PTT vom Logprogramm dessen Ton senden, z. B. SSB-CQ (nicht das Mikrofon im Browser)", "On PTT from the logging program transmit its audio, e.g. SSB CQ (not the browser microphone)");
            Lab(T.L("Programm", "Program"), 16, y + 62); ap.SetBounds(100, y + 59, 220, 26); ap.DropDownStyle = ComboBoxStyle.DropDownList; Lab(T.L("Pegel", "Level"), 336, y + 62); al.AutoSize = false; al.SetBounds(378, y + 58, 150, 30); al.Minimum = 0; al.Maximum = 200; al.TickFrequency = 50; al.SmallChange = 5; al.LargeChange = 10; alt.SetBounds(530, y + 62, 48, 22); am.SetBounds(580, y + 66, 86, 12); ast.SetBounds(16, y + 90, 650, 22); y += 126;
            Head("UDP-Logging", y); udp.SetBounds(16, y + 28, 640, 24); udp.Text = T.L("Jedes neue QSO aus ML-Remote per UDP weitergeben, z. B. an HamAward", "Send every new QSO logged in ML-Remote by UDP, e.g. to HamAward");
            Lab(T.L("Empfänger", "Receiver"), 16, y + 62); uh.SetBounds(100, y + 59, 130, 26); Lab("Port", 242, y + 62); up.SetBounds(278, y + 59, 76, 26); up.Minimum = 1; up.Maximum = 65535; Lab("Format", 370, y + 62); uf.SetBounds(426, y + 59, 90, 26); uf.DropDownStyle = ComboBoxStyle.DropDownList; uf.Items.AddRange(new object[] { "N1MM", "WSJT-X" }); us.SetBounds(16, y + 90, 640, 22); y += 120;
            Put(new Button(), T.L("Protokoll …", "Log …"), 16, y, 110, () => { if (logf == null || logf.IsDisposed) logf = new LogForm(core); logf.Show(); logf.Activate(); }); Put(new Button(), T.L("Beenden", "Exit"), 556, y, 110, () => Quit());
            Controls.AddRange(new Control[] { url, user, pass, state, rig, list, drv, udp, uh, up, uf, us, au, ap, al, alt, am, ast, br, bro, bn, bm, bs });
            setting = true; url.Text = c.Cfg.Url; user.Text = c.Cfg.User; pass.Text = c.Cfg.Pass == "" ? "" : DOTS; udp.Checked = c.Cfg.Udp; uh.Text = c.Cfg.UdpHost; up.Value = Math.Max(1, Math.Min(65535, c.Cfg.UdpPort)); uf.SelectedItem = c.Cfg.UdpFormat == "WSJT-X" ? "WSJT-X" : "N1MM"; au.Checked = c.Cfg.Audio; al.Value = Math.Max(0, Math.Min(200, c.Cfg.AudioLevel)); alt.Text = al.Value + " %"; if (c.Cfg.AudioProg != "") { ap.Items.Add(c.Cfg.AudioProg); ap.SelectedIndex = 0; } br.Checked = c.Cfg.Bridge; bm.SelectedIndex = c.Cfg.BridgeMode == "audio" ? 1 : c.Cfg.BridgeMode == "full" ? 2 : 0; FillNet(); setting = false;
            EventHandler sb = (s, e) => SaveBridge(); br.CheckedChanged += sb; bro.SelectedIndexChanged += sb; bn.SelectedIndexChanged += sb; bm.SelectedIndexChanged += sb; bn.DropDown += (s, e) => { setting = true; FillNet(); setting = false; };
            ap.DropDown += (s, e) => Programs(); ap.SelectedIndexChanged += (s, e) => SaveAudio(); au.CheckedChanged += (s, e) => SaveAudio(); al.ValueChanged += (s, e) => { alt.Text = al.Value + " %"; if (setting) return; core.Cfg.AudioLevel = al.Value; core.Au.Gain = al.Value / 100f; dirty = true; };
            var mt = new System.Windows.Forms.Timer { Interval = 60 }; mt.Tick += (s, e) => { if (Visible) am.Put(core.Au.TakePeak()); }; mt.Start();
            EventHandler su = (s, e) => SaveUdp(); udp.CheckedChanged += su; up.ValueChanged += su; uf.SelectedIndexChanged += su; uh.Leave += su; AcceptButton = con;
            pass.Enter += (s, e) => { if (pass.Text == DOTS) pass.Text = ""; }; pass.Leave += (s, e) => { if (pass.Text == "" && core.Cfg.Pass != "") pass.Text = DOTS; };
            // Kleiner Bildschirm: rollen statt abschneiden
            Load += (s, e) => { var w = Screen.FromControl(this).WorkingArea; if (Height > w.Height) { AutoScroll = true; AutoScrollMinSize = new Size(0, ClientSize.Height); SetBounds(Left, w.Top, Width + SystemInformation.VerticalScrollBarWidth, w.Height); } };
            core.Changed += () => Ui(Render); FormClosing += (s, e) => { SaveUdp(); if (dirty) { dirty = false; Save(); } if (!Really && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } }; var t = new System.Windows.Forms.Timer { Interval = 2000 }; t.Tick += (s, e) => { Render(); if (dirty && Control.MouseButtons == MouseButtons.None) { dirty = false; Save(); } }; t.Start(); Render();
        }
        void Head(string t, int y) { Controls.Add(new Label { Text = t, AutoSize = true, Location = new Point(16, y), Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) }); }
        void Lab(string t, int x, int y) { Controls.Add(new Label { Text = t, AutoSize = true, Location = new Point(x, y) }); }
        void Put(Button b, string t, int x, int y, int w, Action a) { b.Text = t; b.SetBounds(x, y, w, 28); b.Click += (s, e) => a(); Controls.Add(b); }
        public void Ui(Action a) { if (!IsHandleCreated || IsDisposed) return; try { BeginInvoke(a); } catch (InvalidOperationException) { } }
        public string StateText()
        {
            var g = core.Gw; switch (g.State) { case Net.Off: return T.L("nicht verbunden", "not connected"); case Net.Connecting: return T.L("verbinde …", "connecting …"); case Net.Online: return T.L("verbunden", "connected") + (g.HasRadio ? " · " + g.Radio : ""); default: return g.Why; }
        }
        void Render()
        {
            var g = core.Gw; bool on = g.State == Net.Online; state.Text = StateText(); state.ForeColor = on ? Color.SeaGreen : g.State == Net.BadLogin || g.State == Net.Error ? Color.Firebrick : SystemColors.ControlText; con.Text = g.State == Net.Off || g.State == Net.BadLogin ? T.L("Verbinden", "Connect") : T.L("Trennen", "Disconnect");
            rig.Text = !on ? "" : !g.HasRadio && core.Br.On ? T.L("Kein Radio aktiv. Die Ports folgen dem unten bereitgestellten Radio.", "No radio active. The ports follow the radio provided below.") : !g.HasRadio ? T.L("Kein Radio verbunden. Bitte ML-Remote im Browser öffnen und ein Radio wählen.", "No radio connected. Open ML-Remote in the browser and select a radio.") :
                g.Radio + "   " + (g.FreqA / 1000m).ToString("0.00", CultureInfo.InvariantCulture) + " kHz  " + g.Mode + (g.Split ? "  Split " + (g.FreqB / 1000m).ToString("0.00", CultureInfo.InvariantCulture) : "") + (g.Rit ? "  RIT " + g.RitHz.ToString("+0;-0;0") : "") + (g.Xit ? "  XIT " + g.XitHz.ToString("+0;-0;0") : "") + (g.Tx ? "   TX" : "") + (g.Control ? "" : T.L("   nur Anzeige, keine Kontrolle", "   read only, no control"));
            RenderBridge(); rig.ForeColor = g.Tx ? Color.Firebrick : SystemColors.ControlText;
            LogPort[] a; lock (core.Ports) a = core.Ports.ToArray(); var sb = new StringBuilder(); foreach (var p in a) sb.Append(p.Cfg.Id).Append(p.Cfg.Name).Append(p.Cfg.Type).Append(p.Cfg.Proto).Append(p.Cfg.Line).Append(p.Status).Append('|');
            if (sb.ToString() != shown)
            {
                shown = sb.ToString(); int sel = Sel(); list.BeginUpdate(); list.Items.Clear();
                foreach (var p in a) { var it = new ListViewItem(new[] { p.Cfg.Name, p.Cfg.Type, p.Cfg.Proto == "WK" ? "WinKeyer" : p.Cfg.Proto == "PTT" ? "PTT (" + PortForm.LineText(p.Cfg.Line) + ")" : "CAT", p.Status }) { Tag = p.Cfg }; if (p.Error != "") it.ForeColor = Color.Firebrick; list.Items.Add(it); if (p.Cfg.Id == sel) it.Selected = true; }
                list.EndUpdate();
            }
            bool d = Usb.Exe() != null; drv.Text = d ? T.L("USBip ist installiert, COM-Ports sind möglich.", "USBip is installed, COM ports are available.") : T.L("Für COM-Ports fehlt USBip. TCP geht ohne.", "COM ports need USBip. TCP works without it."); drv.ForeColor = d ? SystemColors.GrayText : Color.Firebrick; page.Visible = !d; us.Text = core.UdpState; ast.Text = core.Cfg.Audio ? core.Au.Status + (g.AudioSending ? T.L("  ·  wird gesendet", "  ·  transmitting") : "") : ""; ast.ForeColor = core.Cfg.Audio && !core.Au.Live ? Color.Firebrick : SystemColors.GrayText;
        }
        int Sel() { return list.SelectedItems.Count == 0 ? 0 : ((PortCfg)list.SelectedItems[0].Tag).Id; }
        void Connect()
        {
            if (core.Gw.State != Net.Off && core.Gw.State != Net.BadLogin) { core.Gw.Stop(); return; }
            var c = core.Cfg; c.Url = url.Text.Trim(); c.User = user.Text.Trim(); if (pass.Text != DOTS) c.SetPass(pass.Text); if (!Save()) return;
            if (c.Url == "" || c.User == "" || c.GetPass() == "") { MessageBox.Show(this, T.L("Bitte Adresse, Benutzer und Passwort eingeben.", "Please enter address, user and password."), "ML-Remote Link"); return; }
            if (pass.Text != "") pass.Text = DOTS; core.Gw.Start(c.Url, c.User, c.GetPass());
        }
        bool Save() { try { core.Cfg.Save(); return true; } catch (Exception e) { MessageBox.Show(this, e.Message, "ML-Remote Link"); return false; } }
        void SaveUdp() { if (setting) return; var c = core.Cfg; string h = uh.Text.Trim(); if (h == "") { h = "127.0.0.1"; uh.Text = h; } string f = (string)uf.SelectedItem; if (c.Udp == udp.Checked && c.UdpHost == h && c.UdpPort == (int)up.Value && c.UdpFormat == f) return; c.Udp = udp.Checked; c.UdpHost = h; c.UdpPort = (int)up.Value; c.UdpFormat = f; Save(); }
        bool dirty;
        // ----- Bridge -----
        public class Item { public string Id, Name, Text; public override string ToString() { return Text; } }
        void FillNet()
        {
            string w = core.Cfg.BridgeIp; bn.Items.Clear(); bn.Items.Add(new Item { Id = "", Text = T.L("automatisch", "automatic") + (Bridge.DefaultIp() == "" ? "" : "  " + Bridge.DefaultIp()) }); foreach (var k in Bridge.Cards()) bn.Items.Add(new Item { Id = k.Ip, Text = k.ToString() }); int i = 0; for (int j = 1; j < bn.Items.Count; j++) if (((Item)bn.Items[j]).Id == w) i = j;
            if (w != "" && i == 0) { bn.Items.Add(new Item { Id = w, Text = w + T.L("  (nicht verbunden)", "  (not connected)") }); i = bn.Items.Count - 1; } bn.SelectedIndex = i;
        }
        public List<Item> RadioItems()
        {
            var l = new List<Item>(); string w = core.Cfg.BridgeRadio; foreach (var r in core.Br.Radios) l.Add(new Item { Id = r.Id, Name = r.Name, Text = r.Name + (r.Mine ? "" : r.Off ? T.L("  (aus)", "  (off)") : r.By != "" ? T.L("  (belegt: ", "  (in use: ") + r.By + ")" : T.L("  (frei)", "  (free)")) }); if (w != "" && !l.Exists(x => x.Id == w)) l.Insert(0, new Item { Id = w, Name = core.Cfg.BridgeName, Text = core.Cfg.BridgeName });
            return l;
        }
        // Radio aus der Liste am Symbol: wählen und bereitstellen
        public void PickRadio(string id, string name) { var c = core.Cfg; if (c.Bridge && c.BridgeRadio == id) return; c.Bridge = true; c.BridgeRadio = id; c.BridgeName = name; setting = true; br.Checked = true; setting = false; Save(); core.SetBridge(); RenderBridge(); }
        void RenderBridge()
        {
            var l = RadioItems(); string w = core.Cfg.BridgeRadio;
            string k = w + "|" + string.Join("|", l); if (k != bshown && !bro.DroppedDown) { bshown = k; setting = true; bro.BeginUpdate(); bro.Items.Clear(); foreach (var x in l) bro.Items.Add(x); bro.SelectedIndex = l.FindIndex(x => x.Id == w); bro.EndUpdate(); setting = false; }
            string s = core.Br.Status(); if (bs.Text != s) bs.Text = s; bs.ForeColor = core.Br.Bad ? Color.Firebrick : Color.SeaGreen;
        }
        void SaveBridge()
        {
            if (setting) return; var c = core.Cfg; c.Bridge = br.Checked; var r = bro.SelectedItem as Item; if (r != null) { c.BridgeRadio = r.Id; c.BridgeName = r.Name; } var n = bn.SelectedItem as Item; c.BridgeIp = n == null ? "" : n.Id; c.BridgeMode = bm.SelectedIndex == 1 ? "audio" : bm.SelectedIndex == 2 ? "full" : "eco"; Save(); core.SetBridge(); RenderBridge();
        }
        // Programme mit Fenster; das gewählte bleibt in der Liste, auch wenn es gerade nicht läuft
        void Programs()
        {
            setting = true; string cur = ap.SelectedItem as string ?? ""; var l = new SortedSet<string>(StringComparer.OrdinalIgnoreCase); if (cur != "") l.Add(cur); int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses()) using (p) try { if (p.Id != me && p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle != "") l.Add(p.ProcessName); } catch (Exception) { }
            ap.Items.Clear(); foreach (var n in l) ap.Items.Add(n); if (cur != "") ap.SelectedItem = cur; setting = false;
        }
        void SaveAudio() { if (setting) return; core.Cfg.Audio = au.Checked; core.Cfg.AudioProg = ap.SelectedItem as string ?? ""; Save(); core.Audio(); Render(); }
        void Add()
        {
            var ps = core.Cfg.Ports; int id = 1; while (ps.Exists(p => p.Id == id)) id++; if (id > 8) { MessageBox.Show(this, T.L("Mehr als acht Ports sind nicht möglich.", "No more than eight ports."), "ML-Remote Link"); return; }
            int tcp = 5002; while (ps.Exists(p => p.Type == "TCP" && p.Tcp == tcp)) tcp++; var n = new PortCfg { Id = id, Tcp = tcp, Name = "Port " + id }; using (var d = new PortForm(n, ps)) if (d.ShowDialog(this) != DialogResult.OK) return; ps.Add(n); Save(); core.Open(n); Render();
        }
        void Edit()
        {
            int id = Sel(); var o = core.Cfg.Ports.Find(p => p.Id == id); if (o == null) return; var n = new PortCfg { Id = o.Id, Name = o.Name, Type = o.Type, Proto = o.Proto, Line = o.Line, Tcp = o.Tcp };
            using (var d = new PortForm(n, core.Cfg.Ports)) if (d.ShowDialog(this) != DialogResult.OK) return; core.Cfg.Ports[core.Cfg.Ports.IndexOf(o)] = n; Save(); Busy(() => { core.Close(id); core.Open(n); });
        }
        void Del() { int id = Sel(); var o = core.Cfg.Ports.Find(p => p.Id == id); if (o == null || MessageBox.Show(this, T.L("Port „" + o.Name + "“ löschen?", "Delete port \"" + o.Name + "\"?"), "ML-Remote Link", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return; core.Cfg.Ports.Remove(o); Save(); Busy(() => core.Close(id)); }
        void Busy(Action a) { Cursor = Cursors.WaitCursor; try { a(); } finally { Cursor = Cursors.Default; Render(); } }
    }

    // Pegelanzeige −50 bis 0 dB; rot kurz vor Vollaussteuerung
    class Meter : Control
    {
        float v; public Meter() { DoubleBuffered = true; }
        public void Put(float p) { float n = p <= 0 ? 0 : (float)Math.Max(0, Math.Min(1, (20 * Math.Log10(p) + 50) / 50)); n = Math.Max(n, v - 0.06f); if (n == v) return; v = n; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Color.Gainsboro); using (var b = new SolidBrush(v > 0.98f ? Color.Firebrick : Color.SeaGreen)) e.Graphics.FillRectangle(b, 0, 0, (int)(Width * v), Height); }
    }

    class PortForm : Form
    {
        public static string LineText(string l) { return l == "BOTH" ? "DTR/RTS" : l; }
        public PortForm(PortCfg c, List<PortCfg> all)
        {
            Text = T.L("Port für Logprogramm", "Port for logging program"); Font = new Font("Segoe UI", 9.5f); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(400, 262); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
            var name = new TextBox { Text = c.Name, MaxLength = 30 }; var type = Combo("COM", "TCP"); var proto = Combo("CAT (FlexRadio)", "PTT", "WinKeyer"); var line = Combo("DTR", "RTS", T.L("DTR oder RTS", "DTR or RTS")); var tcp = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = Math.Max(1024, Math.Min(65535, c.Tcp)) };
            var ln = Lab(T.L("Leitung", "Line"), 116); var tn = Lab(T.L("TCP-Port", "TCP port"), 116); var hint = new Label { ForeColor = SystemColors.GrayText }; hint.SetBounds(16, 150, 370, 62);
            Lab("Name", 20); name.SetBounds(130, 17, 254, 26); Lab(T.L("Art", "Type"), 52); type.SetBounds(130, 49, 254, 26); Lab(T.L("Protokoll", "Protocol"), 84); proto.SetBounds(130, 81, 254, 26); line.SetBounds(130, 113, 254, 26); tcp.SetBounds(130, 113, 110, 26);
            type.SelectedIndex = c.Type == "TCP" ? 1 : 0; proto.SelectedIndex = c.Proto == "PTT" ? 1 : c.Proto == "WK" ? 2 : 0; line.SelectedIndex = c.Line == "RTS" ? 1 : c.Line == "BOTH" ? 2 : 0;
            Action upd = () =>
            {
                bool t = type.SelectedIndex == 1, p = proto.SelectedIndex == 1; if (p && t) { type.SelectedIndex = 0; return; } type.Enabled = !p; tn.Visible = tcp.Visible = t; ln.Visible = line.Visible = !t && p;
                hint.Text = proto.SelectedIndex == 0 ? T.L("Im Logprogramm als Radio FlexRadio 6xxx wählen, egal welches Radio in ML-Remote gewählt ist. Baudrate beliebig.", "Select FlexRadio 6xxx in the logging program, whatever radio is selected in ML-Remote. Any baud rate.") : p ? T.L("Leitung ein = senden. In SSB kommt der Ton vom Mikrofon im Browser oder aus dem Logprogramm, je nach Einstellung.", "Line on = transmit. In SSB the audio comes from the browser microphone or the logging program, as set.") : T.L("Im Logprogramm als WinKeyer einstellen. Gesendet wird der CW-Text vom Radio.", "Set up as WinKeyer in the logging program. The radio sends the CW text.");
            };
            type.SelectedIndexChanged += (s, e) => upd(); proto.SelectedIndexChanged += (s, e) => upd(); upd();
            var ok = new Button { Text = "OK" }; ok.SetBounds(190, 220, 92, 28); var no = new Button { Text = T.L("Abbrechen", "Cancel"), DialogResult = DialogResult.Cancel }; no.SetBounds(292, 220, 92, 28); AcceptButton = ok; CancelButton = no;
            ok.Click += (s, e) =>
            {
                string ty = type.SelectedIndex == 1 ? "TCP" : "COM"; if (ty == "TCP" && all.Exists(x => x.Id != c.Id && x.Type == "TCP" && x.Tcp == (int)tcp.Value)) { MessageBox.Show(this, T.L("Diesen TCP-Port verwendet schon ein anderer Eintrag.", "Another entry already uses this TCP port."), Text); return; }
                c.Name = name.Text.Trim() == "" ? "Port " + c.Id : name.Text.Trim(); c.Type = ty; c.Proto = proto.SelectedIndex == 1 ? "PTT" : proto.SelectedIndex == 2 ? "WK" : "CAT"; c.Line = line.SelectedIndex == 1 ? "RTS" : line.SelectedIndex == 2 ? "BOTH" : "DTR"; c.Tcp = (int)tcp.Value; DialogResult = DialogResult.OK;
            };
            Controls.AddRange(new Control[] { name, type, proto, line, tcp, hint, ok, no });
        }
        Label Lab(string t, int y) { var l = new Label { Text = t, AutoSize = true, Location = new Point(16, y) }; Controls.Add(l); return l; }
        static ComboBox Combo(params string[] a) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; c.Items.AddRange(a); return c; }
    }

    class LogForm : Form
    {
        public LogForm(Core core)
        {
            Text = "ML-Remote Link – " + T.L("Protokoll", "Log"); Icon = Program.AppIcon(); Font = new Font("Segoe UI", 9.5f); ClientSize = new Size(680, 460); StartPosition = FormStartPosition.CenterScreen;
            var t = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f), BackColor = Color.White, Dock = DockStyle.Fill }; var p = new Panel { Dock = DockStyle.Top, Height = 40 };
            var v = new CheckBox { Text = T.L("auch wiederholte Abfragen zeigen", "show repeated queries too"), AutoSize = true, Location = new Point(12, 10), Checked = core.Verbose }; v.CheckedChanged += (s, e) => core.Verbose = v.Checked; var b = new Button { Text = T.L("Speichern …", "Save …"), Anchor = AnchorStyles.Top | AnchorStyles.Right }; b.SetBounds(558, 6, 110, 28);
            p.Width = 680; p.Controls.Add(v); p.Controls.Add(b); Controls.Add(t); Controls.Add(p);
            b.Click += (s, e) => { using (var d = new SaveFileDialog { Filter = "Text|*.txt", FileName = "ML-Remote-Link_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".txt" }) if (d.ShowDialog(this) == DialogResult.OK) try { File.WriteAllText(d.FileName, core.Full(), new UTF8Encoding(true)); } catch (Exception x) { MessageBox.Show(this, x.Message); } };
            var buf = new StringBuilder(); Action<string> on = l => { lock (buf) buf.Append(l); }; t.Text = core.Tail(); core.Line += on; FormClosed += (s, e) => core.Line -= on;
            var tm = new System.Windows.Forms.Timer { Interval = 200 }; tm.Tick += (s, e) => { string x; lock (buf) { x = buf.ToString(); buf.Length = 0; } if (x == "") return; if (t.TextLength > 80000) t.Text = t.Text.Substring(40000); t.AppendText(x); }; tm.Start(); FormClosed += (s, e) => tm.Dispose(); Shown += (s, e) => { t.SelectionStart = t.TextLength; t.ScrollToCaret(); };
        }
    }
}
