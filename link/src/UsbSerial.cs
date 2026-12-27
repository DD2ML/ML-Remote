// Virtueller COM-Port: USB/IP-Server auf 127.0.0.1 mit nachgebildetem USB-Seriell-Adapter (CDC-ACM).
// Der Treiber usbip-win2 steckt das Gerät ein, Windows verwendet dafür den eigenen COM-Treiber usbser.sys.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MLLink
{
    class UsbSerial
    {
        public const int VID = 0x1209, PID = 0x0001;      // pid.codes: ausdrücklich für Tests freigegeben
        public readonly string BusId, Serial, Product;
        public event Action<byte[]> Received;
        public event Action<bool, bool> Lines;             // DTR, RTS
        public event Action<bool> Attached;
        public event Action Closed;                        // das Programm hat den Port geschlossen
        public event Action<string> Log;
        public bool Dtr, Rts, IsAttached; public int Baud = 9600;

        readonly object lk = new object();
        readonly Queue<byte> toHost = new Queue<byte>();
        readonly LinkedList<Urb> pendIn = new LinkedList<Urb>(), pendInt = new LinkedList<Urb>();
        NetworkStream net; TcpClient cli;
        byte[] coding = { 0x80, 0x25, 0, 0, 0, 0, 8 };
        byte config; int unread;

        class Urb { public uint Seq, Len, Packets; }

        public UsbSerial(string busId, string serial, string product) { BusId = busId; Serial = serial; Product = product; }

        // ----- Deskriptoren -----
        static byte[] DeviceDesc() { return new byte[] { 18, 1, 0x00, 0x02, 0xEF, 0x02, 0x01, 64, VID & 255, VID >> 8, PID & 255, PID >> 8, 0x00, 0x01, 1, 2, 3, 1 }; }
        static byte[] Qualifier() { return new byte[] { 10, 6, 0x00, 0x02, 0xEF, 0x02, 0x01, 64, 1, 0 }; }
        static byte[] ConfigDesc(byte type, bool full)
        {
            int bulk = full ? 64 : 512; byte iv = (byte)(full ? 16 : 8);
            var b = new List<byte> { 9, type, 0, 0, 2, 1, 0, 0x80, 50 };
            b.AddRange(new byte[] { 8, 11, 0, 2, 2, 2, 1, 0 });                      // Zusammengehörige Schnittstellen (IAD)
            b.AddRange(new byte[] { 9, 4, 0, 0, 1, 2, 2, 1, 0 });                    // Steuerung
            b.AddRange(new byte[] { 5, 0x24, 0, 0x10, 0x01, 5, 0x24, 1, 0, 1, 4, 0x24, 2, 2, 5, 0x24, 6, 0, 1 });
            b.AddRange(new byte[] { 7, 5, 0x82, 3, 16, 0, iv });
            b.AddRange(new byte[] { 9, 4, 1, 0, 2, 10, 0, 0, 0 });                   // Daten
            b.AddRange(new byte[] { 7, 5, 0x01, 2, (byte)(bulk & 255), (byte)(bulk >> 8), 0 });
            b.AddRange(new byte[] { 7, 5, 0x81, 2, (byte)(bulk & 255), (byte)(bulk >> 8), 0 });
            b[2] = (byte)b.Count; b[3] = (byte)(b.Count >> 8); return b.ToArray();
        }
        byte[] StringDesc(int i)
        {
            if (i == 0) return new byte[] { 4, 3, 9, 4 };
            string s = i == 1 ? "DD2ML" : i == 2 ? Product : i == 3 ? Serial : null; if (s == null) return null;
            var u = Encoding.Unicode.GetBytes(s); var r = new byte[u.Length + 2]; r[0] = (byte)r.Length; r[1] = 3; Array.Copy(u, 0, r, 2, u.Length); return r;
        }

        // ----- USB/IP: Gerätebeschreibung (312 Byte) -----
        public byte[] DeviceInfo()
        {
            var b = new byte[312]; var p = Encoding.ASCII.GetBytes("/ml-remote/" + BusId); Array.Copy(p, b, p.Length);
            var id = Encoding.ASCII.GetBytes(BusId); Array.Copy(id, 0, b, 256, id.Length);
            Be32(b, 288, 1); Be32(b, 292, (uint)DevNum); Be32(b, 296, 3);           // Bus, Gerät, High Speed
            b[300] = VID >> 8; b[301] = VID & 255; b[302] = PID >> 8; b[303] = PID & 255; b[304] = 1; b[305] = 0;
            b[306] = 0xEF; b[307] = 2; b[308] = 1; b[309] = config; b[310] = 1; b[311] = 2; return b;
        }
        int DevNum { get { return int.Parse(BusId.Substring(BusId.IndexOf('-') + 1)); } }

        // ----- Verbindung -----
        public bool Busy { get { lock (lk) return net != null; } }
        // Läuft im Thread der Verbindung, bis der Treiber das Gerät abzieht
        public void Run(TcpClient c)
        {
            lock (lk) { cli = c; net = c.GetStream(); config = 0; Clear(); }
            IsAttached = true; if (Attached != null) Attached(true);
            try
            {
                var h = new byte[48];
                while (UsbIpServer.ReadFull(net, h, 48))
                {
                    uint cmd = Rd32(h, 0), seq = Rd32(h, 4);
                    if (cmd == 1)
                    {
                        bool dirIn = Rd32(h, 12) == 1; uint ep = Rd32(h, 16), len = Rd32(h, 24), pk = Rd32(h, 32);
                        if (len > 1 << 20) throw new IOException("unplausible Länge " + len);
                        byte[] data = null; if (!dirIn && len > 0) { data = new byte[len]; if (!UsbIpServer.ReadFull(net, data, (int)len)) break; }
                        Submit(new Urb { Seq = seq, Len = len, Packets = pk }, dirIn, ep, h, data);
                    }
                    else if (cmd == 2) Unlink(seq, Rd32(h, 20));
                    else throw new IOException("unbekannter Befehl " + cmd);
                }
            }
            catch (IOException) { } catch (ObjectDisposedException) { } catch (SocketException) { }
            finally
            {
                lock (lk) { net = null; cli = null; Clear(); }
                try { c.Close(); } catch { }
                IsAttached = false; SetLines(false, false); if (Attached != null) Attached(false);
            }
        }
        void Clear() { toHost.Clear(); pendIn.Clear(); pendInt.Clear(); }
        public void Stop() { var c = cli; if (c != null) try { c.Close(); } catch { } }

        void Submit(Urb u, bool dirIn, uint ep, byte[] h, byte[] data)
        {
            if (ep == 0) { Control(u, h, data); return; }
            if (ep == 1 && !dirIn) { Reply(u, 0, data == null ? 0 : data.Length, null); if (data != null && Received != null) Received(data); return; }
            if (ep == 1) { lock (lk) { pendIn.AddLast(u); unread++; } Flush(); return; }
            if (ep == 2 && dirIn) { lock (lk) pendInt.AddLast(u); return; }          // Statusmeldungen gibt es nicht: Anfrage bleibt offen
            Reply(u, -32, 0, null);
        }
        void Unlink(uint seq, uint victim)
        {
            bool hit = false, last = false; int mark = 0;
            lock (lk) foreach (var l in new[] { pendIn, pendInt }) for (var n = l.First; n != null; n = n.Next) if (n.Value.Seq == victim) { l.Remove(n); hit = true; if (l == pendIn && pendIn.Count == 0) { last = true; mark = unread; } break; }
            var b = new byte[48]; Be32(b, 0, 4); Be32(b, 4, seq); Be32(b, 20, unchecked((uint)(hit ? -104 : 0))); Write(b);
            // Windows nimmt beim Schließen des Ports alle Leseanfragen zurück. Kommt 1,5 s lang keine neue, ist der Port zu –
            // auch wenn das Programm DTR nie gesetzt hatte.
            if (last) new Timer(x => { bool gone; lock (lk) { gone = unread == mark; if (gone) toHost.Clear(); } if (gone && Closed != null) Closed(); }, null, 1500, Timeout.Infinite);
        }
        void Control(Urb u, byte[] h, byte[] data)
        {
            byte rt = h[40], rq = h[41]; int val = h[42] | h[43] << 8, len = h[46] | h[47] << 8; byte[] r = null; bool ok = true;
            if (rt == 0x80 && rq == 6)
            {
                int t = val >> 8;
                r = t == 1 ? DeviceDesc() : t == 2 ? ConfigDesc(2, false) : t == 7 ? ConfigDesc(7, true) : t == 6 ? Qualifier() : t == 3 ? StringDesc(val & 255) : null; ok = r != null;
            }
            else if (rt == 0x80 && rq == 8) r = new[] { config };
            else if ((rt == 0x80 || rt == 0x81 || rt == 0x82) && rq == 0) r = new byte[] { 0, 0 };
            else if (rt == 0x81 && rq == 10) r = new byte[] { 0 };
            else if (rt == 0x00 && rq == 9) config = (byte)val;
            else if ((rt == 0x01 && rq == 11) || ((rt == 0x02 || rt == 0x00) && (rq == 1 || rq == 3))) { }
            else if (rt == 0x21 && rq == 0x20) { if (data != null && data.Length >= 7) { Array.Copy(data, coding, 7); Baud = BitConverter.ToInt32(coding, 0); } }
            else if (rt == 0xA1 && rq == 0x21) r = (byte[])coding.Clone();
            else if (rt == 0x21 && rq == 0x22) { Reply(u, 0, 0, null); SetLines((val & 1) != 0, (val & 2) != 0); return; }
            else if (rt == 0x21 && rq == 0x23) { }
            else ok = false;
            if (!ok) { Reply(u, -32, 0, null); return; }
            if ((rt & 0x80) == 0) { Reply(u, 0, data == null ? 0 : data.Length, null); return; }
            int n = Math.Min(Math.Min(len, (int)u.Len), r.Length); var o = new byte[n]; Array.Copy(r, o, n); Reply(u, 0, n, o);
        }
        void SetLines(bool dtr, bool rts)
        {
            if (dtr == Dtr && rts == Rts) return;
            if (!dtr && Dtr) lock (lk) toHost.Clear();                               // Port geschlossen: alte Antworten verwerfen
            Dtr = dtr; Rts = rts; if (Lines != null) Lines(dtr, rts);
        }

        // ----- Daten zum Programm am COM-Port -----
        public void Send(byte[] d) { lock (lk) { if (net == null) return; if (toHost.Count > 65536) toHost.Clear(); foreach (var b in d) toHost.Enqueue(b); } Flush(); }
        void Flush()
        {
            while (true)
            {
                Urb u; byte[] o;
                lock (lk)
                {
                    if (toHost.Count == 0 || pendIn.Count == 0) return;
                    u = pendIn.First.Value; pendIn.RemoveFirst(); o = new byte[Math.Min((int)u.Len, toHost.Count)]; for (int i = 0; i < o.Length; i++) o[i] = toHost.Dequeue();
                    Reply(u, 0, o.Length, o);                                         // im Lock, damit die Reihenfolge stimmt
                }
            }
        }
        void Reply(Urb u, int status, int actual, byte[] data)
        {
            var b = new byte[48 + (data == null ? 0 : data.Length)];
            Be32(b, 0, 3); Be32(b, 4, u.Seq); Be32(b, 20, unchecked((uint)status)); Be32(b, 24, (uint)actual); Be32(b, 32, u.Packets);
            if (data != null) Array.Copy(data, 0, b, 48, data.Length); Write(b);
        }
        void Write(byte[] b)
        {
            lock (lk) { if (net == null) return; try { net.Write(b, 0, b.Length); } catch (IOException e) { if (Log != null) Log("USB/IP: " + e.Message); Stop(); } catch (ObjectDisposedException) { } }
        }
        public static void Be32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
        public static uint Rd32(byte[] b, int o) { return (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]); }
    }

    class UsbIpServer
    {
        readonly List<UsbSerial> devs = new List<UsbSerial>(); TcpListener l; public int Port; public event Action<string> Log;
        public void Add(UsbSerial d) { lock (devs) devs.Add(d); }
        public void Remove(UsbSerial d) { lock (devs) devs.Remove(d); }
        // Nur auf 127.0.0.1: von anderen Rechnern nicht erreichbar
        public void Start(int first)
        {
            for (int p = first; ; p++) try { l = new TcpListener(IPAddress.Loopback, p); l.Start(); Port = p; break; } catch (SocketException) { if (p >= first + 20) throw; }
            var t = new Thread(() => { try { while (true) { var c = l.AcceptTcpClient(); c.NoDelay = true; new Thread(() => Client(c)) { IsBackground = true }.Start(); } } catch (SocketException) { } catch (ObjectDisposedException) { } }) { IsBackground = true }; t.Start();
        }
        public void Stop() { try { if (l != null) l.Stop(); } catch { } lock (devs) foreach (var d in devs) d.Stop(); }
        public static bool ReadFull(NetworkStream s, byte[] b, int n) { int o = 0; while (o < n) { int k = s.Read(b, o, n - o); if (k <= 0) return false; o += k; } return true; }
        void Client(TcpClient c)
        {
            try
            {
                var s = c.GetStream(); var h = new byte[8]; if (!ReadFull(s, h, 8)) { c.Close(); return; }
                int code = h[2] << 8 | h[3];
                if (code == 0x8005)
                {
                    var o = new List<byte> { 1, 0x11, 0, 5, 0, 0, 0, 0 }; lock (devs) { o.AddRange(new byte[] { 0, 0, 0, (byte)devs.Count }); foreach (var d in devs) { o.AddRange(d.DeviceInfo()); o.AddRange(new byte[] { 2, 2, 1, 0, 10, 0, 0, 0 }); } }
                    s.Write(o.ToArray(), 0, o.Count); c.Close();
                }
                else if (code == 0x8003)
                {
                    var id = new byte[32]; if (!ReadFull(s, id, 32)) { c.Close(); return; }
                    string bus = Encoding.ASCII.GetString(id).TrimEnd('\0'); UsbSerial dev; lock (devs) dev = devs.Find(x => x.BusId == bus);
                    bool ok = dev != null && !dev.Busy; var r = new List<byte> { 1, 0x11, 0, 3, 0, 0, 0, (byte)(ok ? 0 : dev == null ? 4 : 2) }; if (ok) r.AddRange(dev.DeviceInfo());
                    s.Write(r.ToArray(), 0, r.Count); if (ok) dev.Run(c); else c.Close();
                }
                else c.Close();
            }
            catch (IOException e) { if (Log != null) Log("USB/IP: " + e.Message); try { c.Close(); } catch { } }
            catch (ObjectDisposedException) { }
        }
    }
}
