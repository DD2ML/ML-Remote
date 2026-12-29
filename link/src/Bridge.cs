// Bridge: zeigt ein Radio aus ML-Remote als FlexRadio im Netz dieses PCs (Maestro, AetherSDR).
// Programme verbinden sich mit diesem PC (TCP 4992, UDP 4991). Der Verkehr läuft über eine eigene Verbindung zum Gateway, dort wird er geprüft
// und zum echten Flex oder zur Flex-Emulation geführt. Gegenstück: bridge.js im Gateway, dort steht auch der Aufbau der Rahmen.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Concentus.Structs;

namespace MLLink
{
    class BridgeRadio { public string Id, Name, By; public bool Off, Mine; }
    class NetCard { public string Name, Ip, Mask; public override string ToString() { return Name + "  " + Ip; } }

    class Bridge
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        const int TCP = 1, OPEN = 2, CLOSE = 3, UDP = 4, OPUS = 5, FFT = 6, WF = 7, METER = 8, ACK = 10, OPUSF = 11;
        const int HOLD = 30000, TARGET = 200; const int PORT = 4992, UPORT = 4991;

        class Conn { public int Id, Port; public TcpClient C; public IPAddress Ip; public NetworkStream S; public BlockingQ Out = new BlockingQ(); public volatile bool Dead; public readonly Dictionary<uint, Play> Plays = new Dictionary<uint, Play>(); public readonly Dictionary<uint, int> Cnt = new Dictionary<uint, int>(); }
        class BlockingQ { readonly Queue<byte[]> q = new Queue<byte[]>(); bool done; public void Add(byte[] b) { lock (q) { q.Enqueue(b); Monitor.Pulse(q); } } public byte[] Take() { lock (q) { while (q.Count == 0) { if (done) return null; Monitor.Wait(q); } return q.Dequeue(); } } public void Done() { lock (q) { done = true; Monitor.PulseAll(q); } } }
        // Ton eines Stroms: Puffer gegen Schwankungen der Leitung, gleichmäßige Ausgabe
        class Play { public readonly Queue<KeyValuePair<byte[], double>> Q = new Queue<KeyValuePair<byte[], double>>(); public double Ms, Next; public bool Run; public OpusDecoder Dec; public ulong Samples; }
        class Line { public double At; public Conn C; public byte[] B; }

        readonly Gateway gw; readonly object lk = new object(), wlk = new object(); readonly Stopwatch clock = Stopwatch.StartNew(); double Now { get { return clock.Elapsed.TotalMilliseconds; } }
        public readonly string Id = Guid.NewGuid().ToString("N"); public event Action<string> Log; public event Action Changed;
        // Einstellungen
        bool on; string radio = "", ip = "", mode = "eco"; NetCard card; volatile int gen;
        // Stand vom Gateway
        List<BridgeRadio> radios = new List<BridgeRadio>(); string disc = "";
        // Netz
        TcpListener tl; UdpClient us, bs, ds; double direct = -1e9, portAt = -1e9; string portErr = ""; int pkt;
        readonly Dictionary<int, Conn> conns = new Dictionary<int, Conn>(); int nextId = 1; string prog = "";
        // Tunnel
        ClientWebSocket ws; Thread tun; volatile bool up, gone; string deny = ""; double denyAt; uint txSeq, rxSeq; readonly LinkedList<KeyValuePair<uint, byte[]>> keep = new LinkedList<KeyValuePair<uint, byte[]>>(); int keepN; long got, acked; double ackAt, lastRx, rateAt; long rateN; int rate;
        readonly List<byte[]> outb = new List<byte[]>(); int outN; readonly AutoResetEvent kick = new AutoResetEvent(false); readonly List<Line> lines = new List<Line>();

        public Bridge(Gateway g)
        {
            gw = g; g.BridgeMsg += OnInfo; g.StateChanged += () => { if (gw.State == Net.Online) Tell(); else lock (lk) { radios = new List<BridgeRadio>(); disc = ""; } };
            Bg(BeaconLoop); Bg(PlayLoop); Bg(SendLoop);
        }
        static void Bg(ThreadStart f) { new Thread(f) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start(); }
        void Say(string s) { if (Log != null) Log("Bridge: " + s); }
        void Fire() { if (Changed != null) Changed(); }

        public static List<NetCard> Cards()
        {
            var l = new List<NetCard>();
            string lo = Environment.GetEnvironmentVariable("MLLINK_LO"); if (lo != null) { l.Add(new NetCard { Name = "Test", Ip = lo, Mask = "255.0.0.0" }); return l; }   // nur für die Entwicklung
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up && n.OperationalStatus != OperationalStatus.Unknown || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in n.GetIPProperties().UnicastAddresses) { if (a.Address.AddressFamily != AddressFamily.InterNetwork || a.Address.ToString().StartsWith("169.254.")) continue; string m = "255.255.255.0"; try { if (a.IPv4Mask != null && a.IPv4Mask.ToString() != "0.0.0.0") m = a.IPv4Mask.ToString(); } catch (NotImplementedException) { } l.Add(new NetCard { Name = n.Name, Ip = a.Address.ToString(), Mask = m }); }
            }
            return l;
        }
        // Netz mit Verbindung nach außen: das übliche Heimnetz
        public static string DefaultIp() { try { using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.Connect("192.0.2.1", 9); return ((IPEndPoint)s.LocalEndPoint).Address.ToString(); } } catch (SocketException) { return ""; } }

        // ----- Einstellungen -----
        public void Set(bool o, string r, string i, string m)
        {
            lock (lk)
            {
                if (m != "audio" && m != "full") m = "eco"; r = r ?? ""; i = i ?? ""; if (o == on && r == radio && i == ip && m == mode) return;
                bool restart = on; on = o; radio = r; ip = i; mode = m; gen++; deny = ""; direct = -1e9; portErr = ""; portAt = -1e9; if (restart) Drop(T.L("Einstellung geändert", "settings changed")); CloseNet();
            }
            Tell(); Fire();
        }
        public bool On { get { return on; } }
        public void Stop() { bool w; lock (lk) { w = up; on = false; gen++; Drop(""); CloseNet(); } for (int i = 0; w && i < 40 && !gone; i++) Thread.Sleep(50); }
        public List<BridgeRadio> Radios { get { lock (lk) return new List<BridgeRadio>(radios); } }
        void Tell() { gw.SendBridge(Id, on, radio); }
        void OnInfo(Dictionary<string, object> m)
        {
            var l = new List<BridgeRadio>(); foreach (var x in (System.Collections.IEnumerable)m["radios"]) { var d = (Dictionary<string, object>)x; l.Add(new BridgeRadio { Id = Gateway.Str(d, "id"), Name = Gateway.Str(d, "name"), By = Gateway.Str(d, "by"), Off = Gateway.Str(d, "off") == "True", Mine = Gateway.Str(d, "mine") == "True" }); }
            lock (lk) { radios = l; if (Gateway.Str(m, "radio") == (on ? radio : "")) disc = Gateway.Str(m, "disc"); }
            Fire();
        }
        BridgeRadio Sel() { return radios.Find(x => x.Id == radio); }

        // ----- Zustand für das Fenster -----
        public bool Bad;
        public string Status()
        {
            lock (lk)
            {
                Bad = false; if (!on) return ""; Conn c = null; foreach (var x in conns.Values) c = x; var r = Sel();
                if (c != null) { if (!up) { Bad = true; return T.L("Leitung unterbrochen, verbinde neu …", "Connection interrupted, reconnecting …"); } return (prog == "" ? T.L("Programm", "Program") : prog) + " (" + c.Ip + ")" + T.L(" verbunden · empfängt ", " connected · receiving ") + rate + " kbit/s"; }
                Bad = true; if (gw.State != Net.Online) return T.L("wartet auf die Verbindung zu ML-Remote", "waiting for the connection to ML-Remote"); if (portErr != "") return portErr;
                if (gw.Old) return T.L("Auf dem Gateway ist ML-Remote 1.9.52 oder neuer nötig", "ML-Remote 1.9.52 or newer is required on the gateway"); if (radios.Count == 0) { Bad = false; return "…"; }
                if (radio == "" || r == null) return T.L("Bitte ein Radio wählen", "Please select a radio"); if (r.Off) return r.Name + T.L(" ist ausgeschaltet", " is switched off");
                if (Now - direct < 10000) return T.L("Dieses Radio ist hier schon direkt im Netz zu sehen", "This radio is already visible in this network"); if (r.By != "") return r.Name + T.L(" ist belegt: ", " is in use: ") + r.By;
                if (deny != "" && Now - denyAt < 15000) return deny; if (disc == "") return T.L("Das Flex meldet sich im Netz der Station nicht", "The Flex is not announcing itself in the station network"); if (card == null) return T.L("Netzwerk nicht verfügbar", "Network not available");
                Bad = false; return T.L("Bereit: ", "Ready: ") + r.Name + T.L(" ist als Flex unter ", " is visible as a Flex at ") + card.Ip + T.L(" sichtbar", "");
            }
        }

        // ----- Netz dieses PCs -----
        void CloseNet() { var a = tl; tl = null; var b = us; us = null; var c = bs; bs = null; var d = ds; ds = null; card = null; try { if (a != null) a.Stop(); if (b != null) b.Close(); if (c != null) c.Close(); if (d != null) d.Close(); } catch (SocketException) { } }
        void OpenNet()
        {
            var l = Cards(); string w = ip != "" ? ip : DefaultIp(); var k = l.Find(x => x.Ip == w); if (k == null && ip == "" && l.Count > 0) k = l[0]; if (k == null) return; var a = IPAddress.Parse(k.Ip); int g = gen;
            try
            {
                var t = new TcpListener(a, PORT); if (Environment.OSVersion.Platform == PlatformID.Win32NT) t.ExclusiveAddressUse = true; else t.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); t.Start(); tl = t; us = new UdpClient(new IPEndPoint(a, UPORT)); NoReset(us.Client); us.Client.SendBufferSize = 1 << 20; bs = new UdpClient(new IPEndPoint(a, 0)) { EnableBroadcast = true };
                card = k; portErr = ""; var u = us; Bg(() => AcceptLoop(t, g)); Bg(() => UdpLoop(u, g)); Say(T.L("erreichbar unter ", "listening on ") + k.Ip);
            }
            catch (SocketException e) { CloseNet(); string s = T.L("Port 4992/4991 ist auf diesem PC belegt: ", "Port 4992/4991 is in use on this PC: ") + e.Message; if (portErr != s) Say(s); portErr = s; portAt = Now; return; }
            if (Environment.GetEnvironmentVariable("MLLINK_DEAF") != null) return;
            // Hört dieser PC das Radio schon direkt? Fremde Meldungen mitlesen (gemeinsam mit anderen Programmen)
            try { var d = new UdpClient(AddressFamily.InterNetwork); d.ExclusiveAddressUse = false; d.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); d.Client.Bind(new IPEndPoint(IPAddress.Any, PORT)); NoReset(d.Client); ds = d; Bg(() => HearLoop(d, g)); } catch (SocketException) { }
        }
        // Windows meldet sonst „Verbindung zurückgesetzt“ beim Empfang, wenn ein Programm seinen UDP-Port schließt
        static void NoReset(Socket s) { try { s.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { } }
        static string Val(string t, string k) { int i = (" " + t).IndexOf(" " + k + "="); if (i < 0) return ""; i += k.Length + 1; int e = t.IndexOf(' ', i); return e < 0 ? t.Substring(i) : t.Substring(i, e - i); }
        static string Put(string t, string k, string v) { int i = (" " + t).IndexOf(" " + k + "="); if (i < 0) return t; int a = i + k.Length + 1, e = t.IndexOf(' ', a); return t.Substring(0, a) + v + (e < 0 ? "" : t.Substring(e)); }
        void HearLoop(UdpClient d, int g)
        {
            while (g == gen) try
                {
                    var ep = new IPEndPoint(IPAddress.Any, 0); var b = d.Receive(ref ep); if (b.Length < 40 || b[14] != 0xFF || b[15] != 0xFF) continue; string t = Encoding.ASCII.GetString(b, 28, b.Length - 28).Trim('\0', ' ');
                    bool hit; lock (lk) { if (card == null || ep.Address.ToString() == card.Ip || Val(t, "ip") == card.Ip || conns.Count > 0) continue; string s = Val(disc, "serial"); hit = s != "" && s == Val(t, "serial"); if (hit) { bool f = Now - direct > 10000; direct = Now; if (!f) hit = false; } } if (hit) { Say(T.L("Radio ist hier direkt sichtbar (", "radio is directly visible here (") + ep.Address + ")"); Fire(); }
                }
                catch (SocketException) { if (g != gen) return; Thread.Sleep(50); }
                catch (ObjectDisposedException) { return; }
                catch (NullReferenceException) { return; }
        }
        bool Free() { var r = Sel(); return r != null && !r.Off && r.By == "" && disc != "" && Now - direct > 10000 && gw.State == Net.Online; }
        void BeaconLoop()
        {
            while (true)
            {
                Thread.Sleep(1000); byte[] p = null; UdpClient u = null; NetCard k = null;
                try
                {
                    lock (lk)
                    {
                        if (!on) continue; if (tl == null) { if (Now - portAt > 5000) OpenNet(); } if (card == null) continue;
                        if (Now - rateAt > 2000) { rate = (int)((got - rateN) * 8 / Math.Max(1, Now - rateAt)); rateAt = Now; rateN = got; }
                        if (Free() || conns.Count > 0 && disc != "") { p = Beacon(); u = bs; k = card; }
                    }
                    if (p != null) { var a = IPAddress.Parse(k.Ip).GetAddressBytes(); var m = IPAddress.Parse(k.Mask).GetAddressBytes(); for (int i = 0; i < 4; i++) a[i] |= (byte)~m[i]; foreach (var x in new[] { new IPAddress(a), IPAddress.Broadcast }) try { u.Send(p, p.Length, new IPEndPoint(x, PORT)); } catch (SocketException) { } }
                }
                catch (ObjectDisposedException) { }
                catch (Exception e) { Say(e.Message); }
                Fire();
            }
        }
        byte[] Beacon()
        {
            string t = Put(disc, "ip", card.Ip); if (conns.Count > 0) t = Put(Put(t, "status", "In_Use"), "available_clients", "0"); var s = Encoding.ASCII.GetBytes(t); int n = 28 + (s.Length + 3 & ~3); var b = new byte[n]; int w = n / 4;
            b[0] = 0x38; b[1] = (byte)(0xD0 | pkt++ & 15); b[2] = (byte)(w >> 8); b[3] = (byte)w; b[6] = 8; b[12] = 0x53; b[13] = 0x4C; b[14] = b[15] = 0xFF; s.CopyTo(b, 28); return Fix(b);
        }
        static byte[] Fix(byte[] b) { b[8] = 0; b[9] = 0; b[10] = 0x1C; b[11] = 0x2D; return b; }
        void AcceptLoop(TcpListener t, int g)
        {
            while (g == gen)
            {
                TcpClient c; try { c = t.AcceptTcpClient(); } catch (Exception) { return; }
                try
                {
                    var a = ((IPEndPoint)c.Client.RemoteEndPoint).Address; Conn n;
                    lock (lk)
                    {
                        if (g != gen) { c.Close(); return; } string why = ""; foreach (var x in conns.Values) if (!x.Ip.Equals(a)) why = T.L("ein anderes Gerät ist schon verbunden", "another device is already connected"); if (why == "" && conns.Count == 0 && !Free()) why = Status(); if (conns.Count >= 4) why = "max 4";
                        if (why != "") { Say(a + T.L(" abgewiesen: ", " refused: ") + why); c.Close(); continue; }
                        c.NoDelay = true; c.SendTimeout = 5000; while (conns.ContainsKey(nextId)) nextId = nextId % 250 + 1; n = new Conn { Id = nextId, C = c, Ip = a, S = c.GetStream() }; nextId = nextId % 250 + 1; conns[n.Id] = n; Say(a + T.L(" verbunden", " connected")); Rel(OPEN, n.Id, Encoding.ASCII.GetBytes(a.ToString()), 0, a.ToString().Length);
                        if (tun == null) { tun = new Thread(() => Tunnel(g)) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; tun.Start(); }
                    }
                    Bg(() => ReadLoop(n)); Bg(() => WriteLoop(n)); Fire();
                }
                catch (Exception e) { Say(e.Message); c.Close(); }
            }
        }
        void ReadLoop(Conn n)
        {
            var b = new byte[8192]; var sb = new StringBuilder();
            try { int k; while ((k = n.S.Read(b, 0, b.Length)) > 0) { lock (lk) { if (n.Dead) return; if (sb != null) { sb.Append(Encoding.ASCII.GetString(b, 0, k)); int i = sb.ToString().IndexOf("|client program ", StringComparison.OrdinalIgnoreCase); if (i >= 0) { string s = sb.ToString().Substring(i + 16); int e = s.IndexOfAny(new[] { '\r', '\n' }); if (e >= 0) { prog = s.Substring(0, e).Trim(); sb = null; Say(prog); } } else if (sb.Length > 4000) sb = null; } Rel(TCP, n.Id, b, 0, k); } } } catch (Exception) { }
            lock (lk) { if (n.Dead) return; n.Dead = true; conns.Remove(n.Id); n.Out.Done(); Rel(CLOSE, n.Id, b, 0, 0); if (conns.Count == 0) prog = ""; Say(n.Ip + T.L(" getrennt", " disconnected")); } n.C.Close(); Fire();
        }
        void WriteLoop(Conn n) { byte[] b; try { while ((b = n.Out.Take()) != null) n.S.Write(b, 0, b.Length); } catch (Exception) { n.C.Close(); } }
        void UdpLoop(UdpClient u, int g)
        {
            while (g == gen) try
                {
                    var ep = new IPEndPoint(IPAddress.Any, 0); var b = u.Receive(ref ep); if (b.Length < 28 || b.Length > 8000) continue;
                    lock (lk) { Conn n = null; foreach (var x in conns.Values) if (x.Ip.Equals(ep.Address)) { if (n == null || x.Port == ep.Port || n.Port == 0 && x.Port > 0) n = x; if (x.Port == ep.Port) break; } if (n == null || !up || outN > 24000) continue; var f = Head(UDP, b.Length + 1); f[3] = (byte)n.Id; b.CopyTo(f, 4); Vol(f); if (b[14] != 0x80 || b[15] != 0x05) kick.Set(); }
                }
                catch (SocketException) { if (g != gen) return; Thread.Sleep(20); }
                catch (ObjectDisposedException) { return; }
                catch (NullReferenceException) { return; }
        }

        // ----- Verbindung zum Gateway -----
        static byte[] Head(int type, int len) { var f = new byte[3 + len]; f[0] = (byte)type; f[1] = (byte)(len >> 8); f[2] = (byte)len; return f; }
        static void P32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
        static uint G32(byte[] b, int o) { return (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]); }
        static int G16(byte[] b, int o) { return b[o] << 8 | b[o + 1]; }
        // Befehle: mit laufender Nummer, werden nach einer Unterbrechung wiederholt
        void Rel(int type, int id, byte[] d, int o, int n) { var f = Head(type, 5 + n); P32(f, 3, ++txSeq); f[7] = (byte)id; Buffer.BlockCopy(d, o, f, 8, n); keep.AddLast(new KeyValuePair<uint, byte[]>(txSeq, f)); keepN += f.Length; if (keepN > 1 << 20) { Say("Rückstand"); Drop(""); return; } if (up) { Vol(f); kick.Set(); } }
        void Vol(byte[] f) { outb.Add(f); outN += f.Length; }
        void SendLoop()
        {
            while (true)
            {
                kick.WaitOne(20); ClientWebSocket w; byte[] b;
                lock (lk)
                {
                    if (!up || ws == null) { outb.Clear(); outN = 0; continue; } double n = Now; bool ack = got != acked && n - ackAt > 100 || n - ackAt > 400; if (outN == 0 && !ack) continue;
                    if (ack) { var f = Head(ACK, 8); P32(f, 3, (uint)got); P32(f, 7, rxSeq); Vol(f); acked = got; ackAt = n; }
                    b = new byte[outN]; int o = 0; foreach (var x in outb) { x.CopyTo(b, o); o += x.Length; } outb.Clear(); outN = 0; w = ws;
                }
                try { lock (wlk) if (!w.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Binary, true, CancellationToken.None).Wait(8000)) w.Abort(); } catch (Exception) { try { w.Abort(); } catch (Exception) { } }
            }
        }
        void Drop(string why)
        {
            foreach (var c in new List<Conn>(conns.Values)) { c.Dead = true; c.Out.Done(); var x = c.C; ThreadPool.QueueUserWorkItem(o => { Thread.Sleep(50); x.Close(); }); } if (conns.Count > 0 && why != "") Say(why); conns.Clear(); lines.Clear(); prog = "";
            keep.Clear(); keepN = 0; txSeq = rxSeq = 0; outb.Clear(); outN = 0; bool bye = up; up = false; gone = false; var w = ws; ws = null; if (w != null) ThreadPool.QueueUserWorkItem(o => { try { if (bye) lock (wlk) w.SendAsync(new ArraySegment<byte>(Encoding.ASCII.GetBytes("{\"t\":\"bye\"}")), WebSocketMessageType.Text, true, CancellationToken.None).Wait(1500); if (bye) { w.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(500); for (int i = 0; i < 30 && w.State != WebSocketState.Closed && w.State != WebSocketState.Aborted; i++) Thread.Sleep(50); } } catch (Exception) { } try { w.Abort(); w.Dispose(); } catch (Exception) { } gone = true; });
        }
        void Tunnel(int g)
        {
            double lost = Now; try { timeBeginPeriod(1); } catch (Exception) { }
            while (true)
            {
                lock (lk) { if (g != gen || conns.Count == 0 && txSeq == 0) break; if (Now - lost > HOLD) { Drop(T.L("Leitung nicht wiederhergestellt", "connection not restored")); break; } }
                ClientWebSocket w = null; bool end = false, was = false;
                try
                {
                    w = gw.Dial("bridge=1"); if (w == null) { Thread.Sleep(500); continue; }
                    uint rx, tx; lock (lk) { rx = rxSeq; tx = keep.Count > 0 && keep.First.Value.Key == 1 && rxSeq == 0 ? 0 : txSeq; }
                    var js = Encoding.UTF8.GetBytes("{\"t\":\"open\",\"id\":\"" + Id + "\",\"radio\":" + Gateway.Quote(radio) + ",\"mode\":\"" + mode + "\",\"pc\":\"" + (card == null ? "" : card.Ip) + "\",\"rx\":" + rx + ",\"tx\":" + tx + "}"); if (!w.SendAsync(new ArraySegment<byte>(js), WebSocketMessageType.Text, true, CancellationToken.None).Wait(8000)) throw new TimeoutException();
                    var buf = new byte[65536]; var ms = new MemoryStream(); lastRx = Now;
                    while (g == gen)
                    {
                        var ct = new CancellationTokenSource(); var t = w.ReceiveAsync(new ArraySegment<byte>(buf), ct.Token); if (!t.Wait(5000)) { ct.Cancel(); break; } var r = t.Result; if (r.MessageType == WebSocketMessageType.Close) break; ms.Write(buf, 0, r.Count); if (!r.EndOfMessage) { if (ms.Length > 8 << 20) break; continue; }
                        var d = ms.ToArray(); ms.SetLength(0); lastRx = Now; if (r.MessageType == WebSocketMessageType.Binary) { lock (lk) { got += d.Length; if (up) Frames(d); } continue; }
                        var m = Gateway.Parse(Encoding.UTF8.GetString(d)); string k = Gateway.Str(m, "t");
                        if (k == "open")
                        {
                            if (Gateway.Str(m, "ok") != "True") { string by = Gateway.Str(m, "by"), c = Gateway.Str(m, "code"); lock (lk) { deny = c == "busy" ? T.L("Radio ist belegt: ", "Radio is in use: ") + by : c == "rights" ? T.L("Dieser Benutzer darf nur zuhören", "This user may only listen") : c == "offline" ? T.L("Radio ist nicht erreichbar", "Radio is not reachable") : c == "gone" ? T.L("Reservierung abgelaufen", "Reservation expired") : T.L("Radio nicht verfügbar", "Radio not available"); denyAt = Now; if (g == gen) Drop(deny); } end = true; break; }
                            uint have = Convert.ToUInt32(m["rx"]); lock (lk) { if (g != gen) break; ws = w; up = was = true; got = acked = 0; rateN = 0; rateAt = Now; outb.Clear(); outN = 0; foreach (var x in keep) if (x.Key > have) Vol(x.Value); lost = Now; deny = ""; } kick.Set(); Say(T.L("Leitung steht, Radio ", "connected, radio ") + Gateway.Str(m, "radio")); Fire();
                        }
                        else if (k == "port") lock (lk) { Conn c; if (conns.TryGetValue(Convert.ToInt32(m["conn"]), out c)) c.Port = Convert.ToInt32(m["port"]); }
                        else if (k == "notice") { string s = Gateway.Str(m, "text"); gw.Hint(s == "dax" ? T.L("DAX gibt es an der Bridge nur mit der Datenmenge „Voll“", "DAX over the bridge needs the data volume \"Full\"") : s); }
                        else if (k == "end") { lock (lk) if (g == gen) { if (conns.Count > 0) { deny = T.L("Beendet: ", "Ended: ") + Gateway.Str(m, "text"); denyAt = Now; } Drop(deny); } end = true; break; }
                    }
                }
                catch (Exception e) { var x = e; while (x.InnerException != null) x = x.InnerException; Say(x.Message); }
                lock (lk) { if (ws == w) ws = null; if (g == gen) { if (up) { lost = Now; foreach (var c in conns.Values) foreach (var p in c.Plays.Values) { p.Q.Clear(); p.Ms = 0; p.Run = false; } if (!end) Say(T.L("Leitung unterbrochen", "connection interrupted")); } up = false; } } Fire();
                if (w != null && (g == gen || !was)) try { w.Abort(); w.Dispose(); } catch (Exception) { }     // sonst meldet Drop erst ab
                if (end) break; Thread.Sleep(700);
            }
            try { timeEndPeriod(1); } catch (Exception) { }
            lock (lk) { if (tun == Thread.CurrentThread) tun = null; if (g == gen && conns.Count > 0 && tun == null) { tun = new Thread(() => Tunnel(g)) { IsBackground = true }; tun.Start(); } }
        }
        void Frames(byte[] d)
        {
            for (int o = 0; o + 3 <= d.Length;)
            {
                int type = d[o], n = G16(d, o + 1); o += 3; if (o + n > d.Length) return; int p = o; o += n; Conn c;
                if (type == ACK) { if (n < 4) continue; uint s = G32(d, p); while (keep.Count > 0 && keep.First.Value.Key <= s) { keepN -= keep.First.Value.Value.Length; keep.RemoveFirst(); } continue; }
                if (type == TCP || type == CLOSE)
                {
                    uint s = G32(d, p); if (s <= rxSeq) continue; rxSeq = s; if (!conns.TryGetValue(d[p + 4], out c)) continue;
                    if (type == TCP) { var b = new byte[n - 5]; Buffer.BlockCopy(d, p + 5, b, 0, b.Length); c.Out.Add(b); } else { c.Dead = true; conns.Remove(c.Id); c.Out.Done(); var x = c.C; ThreadPool.QueueUserWorkItem(q => { Thread.Sleep(100); x.Close(); }); Say(T.L("vom Radio getrennt", "disconnected by the radio")); }
                    continue;
                }
                if (n < 5 || !conns.TryGetValue(d[p], out c) || c.Port == 0) continue; uint st = G32(d, p + 1);
                try
                {
                    if (type == UDP) { var b = new byte[n - 1]; Buffer.BlockCopy(d, p + 1, b, 0, b.Length); if (b.Length < 28) continue; int pcc = G16(b, 14), len = b.Length - 28; if (pcc == 0x8005) Audio(c, G32(b, 4), b, Dur(b, 28)); else if (pcc == 0x03E3 && b[0] >> 4 == 1) Audio(c, G32(b, 4), b, len / 8 / 24.0); else Tx(c, b); }
                    else if (type == OPUS) { var b = Vita(c, 3, 0x8005, st, n - 5, true); Buffer.BlockCopy(d, p + 5, b, 28, n - 5); Audio(c, st, b, Dur(b, 28)); }
                    else if (type == OPUSF) Unpack(c, st, d, p + 5, n - 5);
                    else if (type == METER) { var b = Vita(c, 3, 0x8002, st, n - 5, false); Buffer.BlockCopy(d, p + 5, b, 28, n - 5); Tx(c, b); }
                    else if (type == FFT) Fft(c, st, d, p, n); else if (type == WF) Wf(c, st, d, p, n);
                }
                catch (Exception e) { Say(e.GetType().Name + " " + type); }
            }
        }
        // ----- Pakete wie vom Radio -----
        static byte[] Vita(Conn c, int type, int pcc, uint st, int len, bool exact)
        {
            int w = (28 + len + 3) / 4; var b = new byte[exact ? 28 + len : w * 4]; int k; c.Cnt.TryGetValue(st, out k); c.Cnt[st] = k + 1; b[0] = (byte)(type << 4 | 8); b[1] = (byte)(0xD0 | k & 15); b[2] = (byte)(w >> 8); b[3] = (byte)w; P32(b, 4, st); Fix(b); b[12] = 0x53; b[13] = 0x4C; b[14] = (byte)(pcc >> 8); b[15] = (byte)pcc;
            P32(b, 16, (uint)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds); return b;
        }
        void Tx(Conn c, byte[] b) { var u = us; if (u != null && !c.Dead && c.Port > 0) try { u.Send(b, b.Length, new IPEndPoint(c.Ip, c.Port)); } catch (SocketException) { } catch (ObjectDisposedException) { } }
        // Länge eines Opus-Pakets in ms, aus dem ersten Byte
        static double Dur(byte[] b, int o)
        {
            if (b.Length <= o) return 0; int t = b[o] >> 3, c = b[o] & 3; double f = t >= 16 ? new[] { 2.5, 5, 10, 20 }[t & 3] : t >= 12 ? new[] { 10.0, 20 }[t & 1] : new[] { 10.0, 20, 40, 60 }[t & 3]; return f * (c == 0 ? 1 : c < 3 ? 2 : b.Length > o + 1 ? b[o + 1] & 63 : 1);
        }
        Play Pl(Conn c, uint st) { Play p; if (!c.Plays.TryGetValue(st, out p)) c.Plays[st] = p = new Play(); return p; }
        void Audio(Conn c, uint st, byte[] b, double ms) { if (ms <= 0) return; var p = Pl(c, st); p.Q.Enqueue(new KeyValuePair<byte[], double>(b, ms)); p.Ms += ms; if (p.Ms > TARGET * 2.5) while (p.Ms > TARGET) p.Ms -= p.Q.Dequeue().Value; }
        void Unpack(Conn c, uint st, byte[] d, int o, int n)
        {
            var p = Pl(c, st); if (p.Dec == null) p.Dec = new OpusDecoder(24000, 2); var f = new short[5760]; int k = p.Dec.Decode(d, o, n, f, 0, 2880, false);
            for (int i = 0; i < k; i += 120) { int m = Math.Min(120, k - i); var b = Vita(c, 1, 0x03E3, st, m * 8, false); p.Samples += (ulong)m; P32(b, 24, (uint)p.Samples); for (int j = 0; j < m * 2; j++) { var x = BitConverter.GetBytes(f[(i * 2) + j] / 32768f); int q = 28 + j * 4; b[q] = x[3]; b[q + 1] = x[2]; b[q + 2] = x[1]; b[q + 3] = x[0]; } Audio(c, st, b, m / 24.0); }
        }
        static int[] Inflate(byte[] d, int o, int n, int cnt)
        {
            var v = new int[cnt]; using (var s = new DeflateStream(new MemoryStream(d, o, n), CompressionMode.Decompress)) using (var m = new MemoryStream()) { s.CopyTo(m); var b = m.ToArray(); int p = 0, k = 0; for (int i = 0; i < cnt; i++) { int z = b[k++]; if (z < 255) p += (z & 1) == 0 ? z / 2 : -(z + 1) / 2; else { p = (short)(b[k] << 8 | b[k + 1]); k += 2; } v[i] = p; } } return v;
        }
        // Zwischenwerte: Die gesparten Punkte liegen auf der Geraden zwischen den Nachbarn
        static int At(int[] v, int i, int k, int q) { if (k == 1) return v[i] * q; double x = (i - (k - 1) / 2.0) / k; if (x <= 0) return v[0] * q; int a = (int)x; if (a >= v.Length - 1) return v[v.Length - 1] * q; return (int)Math.Round((v[a] + (v[a + 1] - v[a]) * (x - a)) * q); }
        void Fft(Conn c, uint st, byte[] d, int p, int n)
        {
            uint fr = G32(d, p + 5); int bs = G16(d, p + 9), total = G16(d, p + 11), k = d[p + 13], q = G16(d, p + 14), m = G16(d, p + 16); var v = Inflate(d, p + 18, n - 18, m);
            for (int s = 0; s < total; s += 680) { int w = Math.Min(680, total - s); var b = Vita(c, 3, 0x8003, st, 12 + w * 2, false); b[28] = (byte)(s >> 8); b[29] = (byte)s; b[30] = (byte)(w >> 8); b[31] = (byte)w; b[32] = (byte)(bs >> 8); b[33] = (byte)bs; b[34] = (byte)(total >> 8); b[35] = (byte)total; P32(b, 36, fr); for (int i = 0; i < w; i++) { int y = At(v, s + i, k, q); b[40 + i * 2] = (byte)(y >> 8); b[41 + i * 2] = (byte)y; } Tx(c, b); }
        }
        // Wasserfall: Ausgelassene Zeilen werden wiederholt und verteilt, das Bild läuft so schnell wie am Radio
        void Wf(Conn c, uint st, byte[] d, int p, int n)
        {
            int reps = Math.Max(1, (int)d[p + 5]), k = d[p + 14], q = d[p + 15], m = G16(d, p + 16), h = p + 18, total = G16(d, p + 42); long low = (long)((ulong)G32(d, p + 6) << 32 | G32(d, p + 10)), bw = (long)((ulong)G32(d, h) << 32 | G32(d, h + 4)); uint tc = G32(d, h + 16); var v = Inflate(d, p + 44, n - 44, m);
            for (int r = 0; r < reps; r++) for (int s = 0; s < total; s += 698)
                {
                    int w = Math.Min(698, total - s); var b = Vita(c, 3, 0x8004, st, 36 + w * 2, false); ulong f = (ulong)(low + bw * s); P32(b, 28, (uint)(f >> 32)); P32(b, 32, (uint)f); Buffer.BlockCopy(d, h, b, 36, 24); b[48] = (byte)(w >> 8); b[49] = (byte)w; P32(b, 52, (uint)(tc - (uint)(reps - 1 - r))); b[60] = (byte)(total >> 8); b[61] = (byte)total; b[62] = (byte)(s >> 8); b[63] = (byte)s;
                    for (int i = 0; i < w; i++) { int y = At(v, s + i, k, q); b[64 + i * 2] = (byte)(y >> 8); b[65 + i * 2] = (byte)y; }
                    if (r == 0) Tx(c, b); else lines.Add(new Line { At = Now + 200.0 * r / reps, C = c, B = b });
                }
        }
        void PlayLoop()
        {
            while (true)
            {
                Thread.Sleep(up ? 5 : 50); if (!up) continue;
                lock (lk)
                {
                    double n = Now; foreach (var c in conns.Values) foreach (var p in c.Plays.Values)
                        {
                            if (!p.Run) { if (p.Ms < TARGET) continue; p.Run = true; p.Next = n; }
                            while (p.Q.Count > 0 && p.Next <= n) { var x = p.Q.Dequeue(); p.Ms -= x.Value; p.Next += x.Value; Tx(c, x.Key); } if (p.Q.Count == 0) { p.Run = false; p.Ms = 0; }
                        }
                    for (int i = 0; i < lines.Count; i++) if (lines[i].At <= n) { Tx(lines[i].C, lines[i].B); lines.RemoveAt(i--); }
                }
            }
        }
    }
}
