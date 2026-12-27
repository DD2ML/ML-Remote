// Ports für Logprogramme: virtueller COM-Port (über USBip) oder TCP auf diesem PC; Protokoll CAT, PTT oder WinKeyer.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace MLLink
{
    static class T { public static bool De = true; public static string L(string de, string en) { return De ? de : en; } }

    class PortCfg { public int Id; public string Name = "", Type = "COM", Proto = "CAT", Line = "DTR"; public int Tcp = 5002; }

    // Treiber usbip-win2: Adapter einstecken, abziehen, COM-Nummer suchen
    static class Usb
    {
        public const string URL = "https://github.com/vadimgrn/usbip-win2/releases"; const string KEY = @"SYSTEM\CurrentControlSet\Enum\USB", ID = "VID_1209&PID_0001";
        public static readonly UsbIpServer Server = new UsbIpServer(); public static readonly object Lock = new object();
        public static string Exe()
        {
            foreach (var d in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }) { if (string.IsNullOrEmpty(d)) continue; string p = Path.Combine(Path.Combine(d, "USBip"), "usbip.exe"); if (File.Exists(p)) return p; }
            return null;
        }
        public static string Run(string args)
        {
            string exe = Exe(); if (exe == null) throw new Exception(T.L("USBip ist nicht installiert", "USBip is not installed"));
            var si = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; var sb = new StringBuilder();
            using (var p = new Process { StartInfo = si })
            {
                DataReceivedEventHandler h = (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); }; p.OutputDataReceived += h; p.ErrorDataReceived += h; p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } throw new Exception(T.L("usbip.exe antwortet nicht", "usbip.exe does not answer")); } p.WaitForExit(); lock (sb) return sb.ToString();
            }
        }
        // Alle gerade vorhandenen COM-Ports der eigenen Adapter: Seriennummer → COM. Ein Adapter mit mehreren Schnittstellen hat seinen
        // COM-Port im Untergerät (&MI_00), das über ParentIdPrefix zum Adapter mit der Seriennummer gehört.
        public static Dictionary<string, string> Coms()
        {
            var o = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM")) { if (k == null) return o; foreach (var n in k.GetValueNames()) live.Add(Convert.ToString(k.GetValue(n))); }
                using (var usb = Registry.LocalMachine.OpenSubKey(KEY))
                {
                    if (usb == null) return o; var kids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var n in usb.GetSubKeyNames()) if (n.StartsWith(ID + "&MI_", StringComparison.OrdinalIgnoreCase)) using (var v = usb.OpenSubKey(n)) foreach (var i in v.GetSubKeyNames()) { string c = PortName(v, i); if (c != "" && live.Contains(c)) kids[i] = c; }
                    foreach (var n in usb.GetSubKeyNames()) if (n.Equals(ID, StringComparison.OrdinalIgnoreCase)) using (var v = usb.OpenSubKey(n)) foreach (var i in v.GetSubKeyNames())
                                {
                                    string c = PortName(v, i); if (c != "" && live.Contains(c)) { o[i] = c; continue; }
                                    string pre; using (var d = v.OpenSubKey(i)) pre = d == null ? "" : Convert.ToString(d.GetValue("ParentIdPrefix")); if (string.IsNullOrEmpty(pre)) continue;
                                    foreach (var x in kids) if (x.Key.StartsWith(pre + "&", StringComparison.OrdinalIgnoreCase)) o[i] = x.Value;
                                }
                    foreach (var x in kids) if (!o.ContainsValue(x.Value)) o["?" + x.Key] = x.Value;         // ohne Zuordnung: entscheidet die Reihenfolge des Einsteckens
                }
            }
            catch (System.Security.SecurityException) { } catch (UnauthorizedAccessException) { } catch (IOException) { }
            return o;
        }
        static string PortName(RegistryKey v, string i) { try { using (var p = v.OpenSubKey(i + @"\Device Parameters")) return p == null ? "" : Convert.ToString(p.GetValue("PortName") ?? ""); } catch (System.Security.SecurityException) { return ""; } }
    }

    // Protokoll auf einem Port
    class Proto : IDisposable
    {
        readonly FlexCat cat; readonly WinKey wk; readonly IRig rig; readonly string kind; readonly PortCfg cfg; bool key, dtrWas;
        public Proto(PortCfg c, IRig r, Action<byte[]> send, Action<string> log, Action<string, string> traffic)
        {
            cfg = c; kind = c.Proto; rig = r;
            if (kind == "CAT") { cat = new FlexCat(r, s => send(Encoding.ASCII.GetBytes(s))); cat.Traffic += traffic; }
            else if (kind == "WK") { wk = new WinKey(r, send); wk.Log += log; }
        }
        public void Feed(byte[] d) { if (cat != null) cat.Feed(d); else if (wk != null) wk.Feed(d); }
        public void Lines(bool dtr, bool rts)
        {
            if (kind == "PTT") Key(cfg.Line == "RTS" ? rts : cfg.Line == "BOTH" ? dtr || rts : dtr);
            else if (dtrWas && !dtr) Reset();                   // nur beim Abfallen: manche Programme setzen DTR nie
            dtrWas = dtr;
        }
        void Key(bool on) { if (key == on) return; key = on; rig.Ptt(this, on); }
        public void Reset() { if (cat != null) cat.Reset(); if (wk != null) wk.Reset(); Key(false); }
        public void Changed() { if (cat != null) cat.Changed(); }
        public void Dispose() { Reset(); if (wk != null) wk.Dispose(); }
    }

    class LogPort
    {
        public readonly PortCfg Cfg; readonly Gateway rig; readonly Action<string> log; readonly Action<string, string> traffic; UsbSerial dev; Proto com; TcpListener lis; int hub = -1; volatile bool stop;
        readonly List<TcpClient> cons = new List<TcpClient>(); readonly List<Proto> protos = new List<Proto>(); public string Com = "", Error = ""; public event Action Changed;
        public LogPort(PortCfg c, Gateway r, Action<string> l, Action<string, string> t) { Cfg = c; rig = r; log = s => l(c.Name + ": " + s); traffic = t; }
        void Fire() { if (Changed != null) Changed(); }
        public string Status
        {
            get
            {
                if (Error != "") return Error;
                if (Cfg.Type == "TCP") { int n; lock (cons) n = cons.Count; return "127.0.0.1:" + Cfg.Tcp + (n > 0 ? T.L("  verbunden", "  connected") : T.L("  bereit", "  ready")); }
                return Com == "" ? T.L("wird eingerichtet …", "setting up …") : Com + (Cfg.Proto == "PTT" ? (dev != null && dev.Dtr ? "  DTR" : "") + (dev != null && dev.Rts ? "  RTS" : "") : "");
            }
        }
        public void Start() { new Thread(() => { if (Cfg.Type == "TCP") Tcp(); else Serial(); }) { IsBackground = true }.Start(); }
        public void Stop()
        {
            stop = true;
            if (lis != null) { try { lis.Stop(); } catch (SocketException) { } lock (cons) foreach (var c in cons) try { c.Close(); } catch { } }
            if (dev != null) { lock (Usb.Lock) { if (hub > 0 && dev.IsAttached) try { Usb.Run("detach -p " + hub); } catch (Exception e) { log(e.Message); } for (int i = 0; i < 20 && dev.IsAttached; i++) Thread.Sleep(50); dev.Stop(); Usb.Server.Remove(dev); } }
            if (com != null) com.Dispose();
        }
        public void RigChanged() { if (com != null) com.Changed(); lock (protos) foreach (var p in protos) p.Changed(); }

        // ----- COM -----
        void Serial()
        {
            dev = new UsbSerial("1-" + Cfg.Id, "MLLINK" + Cfg.Id, "ML-Remote Link " + Cfg.Id); com = new Proto(Cfg, rig, dev.Send, log, traffic);
            dev.Received += com.Feed; dev.Lines += (d, r) => { com.Lines(d, r); Fire(); }; dev.Closed += com.Reset; dev.Log += log; dev.Attached += on => { if (!on) { com.Reset(); Com = ""; } Fire(); };
            Usb.Server.Add(dev);
            while (!stop)
            {
                if (!dev.IsAttached) { try { Attach(); if (Error != "") { Error = ""; Fire(); } } catch (Exception e) { if (Error != e.Message) { Error = e.Message; log(e.Message); Fire(); } } }
                else if (Com == "") { string c; if (Usb.Coms().TryGetValue(dev.Serial, out c)) { Com = c; log(c + T.L(" ist bereit", " is ready")); Fire(); } }
                for (int i = 0; i < (Error != "" ? 50 : 10) && !stop; i++) Thread.Sleep(100);
            }
        }
        void Attach()
        {
            // Nacheinander: so gehört ein neu auftauchender COM-Port sicher zu diesem Adapter, auch wenn Windows ihn nicht zuordnet
            lock (Usb.Lock)
            {
                if (stop) return; if (Usb.Exe() == null) throw new Exception(T.L("USBip ist nicht installiert", "USBip is not installed")); if (Usb.Server.Port == 0) Usb.Server.Start(32411);
                var old = new HashSet<string>(Usb.Coms().Values);
                string o = Usb.Run("-t " + Usb.Server.Port + " attach -r 127.0.0.1 -b " + dev.BusId + " --once --terse"); var m = Regex.Match(o, @"^\s*(\d+)\s*$", RegexOptions.Multiline); hub = m.Success ? int.Parse(m.Groups[1].Value) : -1;
                for (int i = 0; i < 60 && !dev.IsAttached; i++) Thread.Sleep(100);
                if (!dev.IsAttached) throw new Exception(T.L("USBip steckt den Adapter nicht ein: ", "USBip does not attach the adapter: ") + (o.Trim() == "" ? T.L("Windows nach der Installation neu gestartet?", "Windows restarted after the installation?") : Regex.Replace(o.Trim(), @"\s+", " ")));
                for (int i = 0; i < 100 && Com == "" && !stop; i++) { var now = Usb.Coms(); string c; if (now.TryGetValue(dev.Serial, out c)) Com = c; else foreach (var x in now) if (x.Key.StartsWith("?") && !old.Contains(x.Value)) Com = x.Value; if (Com == "") Thread.Sleep(100); }
                if (Com != "") log(Com + T.L(" ist bereit", " is ready"));
            }
            Fire();
        }

        // ----- TCP, nur von diesem PC aus erreichbar -----
        void Tcp()
        {
            while (!stop)
            {
                try { lis = new TcpListener(IPAddress.Loopback, Cfg.Tcp); lis.ExclusiveAddressUse = true; lis.Start(); Error = ""; Fire(); break; }
                catch (SocketException) { lis = null; string e = T.L("Port " + Cfg.Tcp + " ist belegt", "Port " + Cfg.Tcp + " is in use"); if (Error != e) { Error = e; log(e); Fire(); } for (int i = 0; i < 50 && !stop; i++) Thread.Sleep(100); }
            }
            try { while (!stop) { var c = lis.AcceptTcpClient(); c.NoDelay = true; new Thread(() => Client(c)) { IsBackground = true }.Start(); } } catch (SocketException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }
        void Client(TcpClient c)
        {
            Proto p = null; lock (cons) cons.Add(c); Fire();
            try
            {
                var s = c.GetStream(); s.WriteTimeout = 3000; var w = new object(); p = new Proto(Cfg, rig, d => { lock (w) try { s.Write(d, 0, d.Length); } catch (IOException) { } catch (ObjectDisposedException) { } }, log, traffic);
                lock (protos) protos.Add(p); var b = new byte[2048]; int n; while ((n = s.Read(b, 0, b.Length)) > 0) { var d = new byte[n]; Array.Copy(b, d, n); p.Feed(d); }
            }
            catch (IOException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
            finally { lock (protos) protos.Remove(p); if (p != null) p.Dispose(); lock (cons) cons.Remove(c); try { c.Close(); } catch { } Fire(); }
        }
    }
}
