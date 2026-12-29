// Verbindung zum ML-Remote-Gateway: Anmeldung wie im Browser, danach WebSocket. Das Radio dahinter ist immer das im Browser gewählte.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MLLink
{
    enum Net { Off, Connecting, Online, BadLogin, Error }

    class Gateway : IRig
    {
        const int HOLD = 1500, TAIL = 120; const string MIN = "1.9.30";
        class Held { public object V; public DateTime Until; }
        readonly object lk = new object(); readonly Dictionary<string, Held> held = new Dictionary<string, Held>(); readonly HashSet<object> keys = new HashSet<object>();
        BlockingCollection<object> outq; Thread th; volatile int run; string url = "", user = "", pass = ""; CookieContainer jar;
        // letzter Stand vom Gateway
        bool sOn, sCtl, sOwnB, sSplit, sTx, sMine, sCw, sRit, sXit; long sA, sB; int sWpm, sRitHz, sXitHz; string sMode = "USB"; public string Radio = "";
        long virtB; bool muteB, ptt, pttSeen, quiet, snd, tail; int tailId; Adpcm enc = new Adpcm();
        // Ton aus dem Logprogramm: eingeschaltet und wird gerade abgehört
        public bool AudioOn; public Func<bool> AudioLive = () => false; DateTime lastOn = DateTime.MinValue, quietT;
        public Net State = Net.Off; public string Why = "", Version = "";
        public event Action Changed, StateChanged; public event Action<string> Log; public event Action<string> Notice; public event Action<Dictionary<string, object>> Qso, BridgeMsg;
        readonly Timer beat;
        public Gateway() { beat = new Timer(x => { bool p; lock (lk) p = ptt; if (p) Send("ptt", "on", true, "hb", true); }, null, 300, 300); GC.KeepAlive(beat); }
        void Say(string s) { if (Log != null) Log(s); }
        static JavaScriptSerializer Js() { return new JavaScriptSerializer { MaxJsonLength = 8 << 20 }; }

        // ----- Verbindung -----
        public void Start(string u, string n, string p)
        {
            Stop(); u = (u ?? "").Trim().TrimEnd('/'); if (u != "" && !u.Contains("://")) u = "https://" + u; url = u; user = n ?? ""; pass = p ?? "";
            if (url == "" || user == "" || pass == "") { Set(Net.Off, ""); return; }
            int id = ++run; th = new Thread(() => Loop(id)) { IsBackground = true }; th.Start();
        }
        public void Stop() { run++; var q = outq; if (q != null) try { q.CompleteAdding(); } catch (ObjectDisposedException) { } Gone(); Set(Net.Off, ""); var t = th; if (t != null && t != Thread.CurrentThread) t.Join(1500); }
        void Set(Net s, string why) { if (State == s && Why == why) return; State = s; Why = why; Say("Gateway: " + s + (why == "" ? "" : " – " + why)); if (StateChanged != null) StateChanged(); }
        void Gone() { lock (lk) { sOn = false; sCtl = false; sTx = sMine = sCw = false; ptt = tail = snd = false; held.Clear(); } if (Changed != null) Changed(); }
        void Loop(int id)
        {
            while (id == run)
            {
                try
                {
                    Set(Net.Connecting, ""); var st = Http("GET", "/api/status", null); Version = Str(st, "version");
                    if (Cmp(Version, MIN) < 0) { Set(Net.Error, T.L("ML-Remote auf dem Gateway ist zu alt (" + Version + "), nötig ist " + MIN, "ML-Remote on the gateway is too old (" + Version + "), " + MIN + " required")); Wait(id, 30000); continue; }
                    jar = new CookieContainer(); Http("POST", "/api/login", Js().Serialize(new Dictionary<string, object> { { "name", user }, { "password", pass } }));
                    Socket(id); if (id == run) Set(Net.Error, T.L("Verbindung getrennt", "Connection lost"));
                }
                catch (LoginException e) { if (id != run) return; if (e.Seconds == 0) { Set(Net.BadLogin, T.L("Benutzer oder Passwort falsch", "Wrong user name or password")); return; } Set(Net.Error, T.L("Anmeldung gesperrt für ", "Login locked for ") + e.Seconds + " s"); Wait(id, e.Seconds * 1000 + 1000); continue; }
                catch (Exception e) { if (id != run) return; var x = e; while (x.InnerException != null) x = x.InnerException; Set(Net.Error, x.Message); }
                if (id == run) Gone(); Wait(id, 3000);
            }
        }
        void Wait(int id, int ms) { for (int i = 0; i < ms && id == run; i += 100) Thread.Sleep(100); }
        class LoginException : Exception { public int Seconds; }
        Dictionary<string, object> Http(string m, string path, string body)
        {
            var r = (HttpWebRequest)WebRequest.Create(url + path); r.Method = m; r.Timeout = 10000; r.ReadWriteTimeout = 10000; r.UserAgent = "ML-Remote-Link"; r.AllowAutoRedirect = false; if (jar != null) r.CookieContainer = jar;
            if (body != null) { var b = Encoding.UTF8.GetBytes(body); r.ContentType = "application/json"; r.ContentLength = b.Length; using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length); }
            try { using (var a = (HttpWebResponse)r.GetResponse()) { if ((int)a.StatusCode >= 300) throw new Exception(T.L("Umleitung auf ", "Redirect to ") + a.Headers["Location"] + T.L(" – bitte diese Adresse eintragen", " – please enter that address")); return Read(a); } }
            catch (WebException e)
            {
                var a = e.Response as HttpWebResponse; if (a == null) throw; int c = (int)a.StatusCode;
                if (path == "/api/login" && c == 401) throw new LoginException();
                if (c == 429) { int s = 60; try { s = Math.Max(1, Int(Read(a), "seconds")); } catch (Exception) { } throw new LoginException { Seconds = s }; }
                throw new Exception("HTTP " + c);
            }
        }
        static Dictionary<string, object> Read(HttpWebResponse a)
        {
            using (var s = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) try { return Js().Deserialize<Dictionary<string, object>>(s.ReadToEnd()) ?? new Dictionary<string, object>(); } catch (ArgumentException) { throw new Exception(T.L("Unter dieser Adresse antwortet kein ML-Remote", "No ML-Remote at this address")); }
        }
        ClientWebSocket NewSocket() { var ws = new ClientWebSocket(); var c = new CookieContainer(); foreach (Cookie k in jar.GetCookies(new Uri(url))) c.Add(new Cookie(k.Name, k.Value, "/", new Uri(url).Host)); ws.Options.Cookies = c; return ws; }
        // Weitere Verbindung für die Bridge, mit derselben Anmeldung
        public ClientWebSocket Dial(string q)
        {
            if (State == Net.Off || State == Net.BadLogin || jar == null || url == "") return null; var ws = NewSocket(); try { ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(5); if (!ws.ConnectAsync(new Uri("ws" + url.Substring(4) + "/ws?" + q), CancellationToken.None).Wait(8000)) throw new TimeoutException(T.L("Keine Antwort vom Gateway", "No answer from the gateway")); return ws; } catch (Exception) { ws.Abort(); ws.Dispose(); throw; }
        }
        public static string Quote(string s) { return Js().Serialize(s ?? ""); }
        public static Dictionary<string, object> Parse(string s) { return Js().Deserialize<Dictionary<string, object>>(s); }
        public bool Old { get { return State == Net.Online && Cmp(Version, "1.9.52") < 0; } }
        public void SendBridge(string id, bool on, string radio) { if (State == Net.Online && !Old) Send("bridge", "id", id, "on", on, "radio", radio); }
        public void Hint(string s) { Say(s); if (Notice != null) Notice(s); }
        void Socket(int id)
        {
            using (var ws = NewSocket()) using (var stop = new CancellationTokenSource())
            {
                if (!ws.ConnectAsync(new Uri("ws" + url.Substring(4) + "/ws?link=1"), stop.Token).Wait(10000)) throw new TimeoutException(T.L("Keine Antwort vom Gateway", "No answer from the gateway"));
                var q = new BlockingCollection<object>(); outq = q; DateTime rx = DateTime.UtcNow; Set(Net.Online, "");
                var snd = new Thread(() =>
                {
                    try
                    {
                        var ping = DateTime.UtcNow;
                        while (!q.IsCompleted && id == run)
                        {
                            object s; if (!q.TryTake(out s, 1000)) { if ((DateTime.UtcNow - ping).TotalSeconds < 8) continue; s = "{\"t\":\"ping\"}"; }
                            ping = DateTime.UtcNow; if ((ping - rx).TotalSeconds > 25) break;
                            var bin = s as byte[]; var b = bin ?? Encoding.UTF8.GetBytes((string)s); if (!ws.SendAsync(new ArraySegment<byte>(b), bin != null ? WebSocketMessageType.Binary : WebSocketMessageType.Text, true, stop.Token).Wait(5000)) break;
                        }
                    }
                    catch (Exception) { }
                    Cancel(stop);
                }) { IsBackground = true }; snd.Start();
                try
                {
                    var buf = new byte[16384]; var ms = new MemoryStream();
                    while (id == run && ws.State == WebSocketState.Open)
                    {
                        var r = ws.ReceiveAsync(new ArraySegment<byte>(buf), stop.Token).Result; if (r.MessageType == WebSocketMessageType.Close) break; rx = DateTime.UtcNow;
                        ms.Write(buf, 0, r.Count); if (!r.EndOfMessage) { if (ms.Length > 4 << 20) break; continue; }
                        string s = Encoding.UTF8.GetString(ms.ToArray()); ms.SetLength(0); if (r.MessageType == WebSocketMessageType.Text) On(Js().Deserialize<Dictionary<string, object>>(s));
                    }
                }
                catch (AggregateException) { }
                finally { outq = null; q.CompleteAdding(); Cancel(stop); snd.Join(1000); }
            }
        }
        // Beim Abbrechen kann das Schließen der Leitung selbst einen Fehler werfen – der ist hier ohne Bedeutung
        static void Cancel(CancellationTokenSource c) { try { c.Cancel(); } catch (ObjectDisposedException) { } catch (AggregateException) { } }
        static int Cmp(string a, string b) { var x = (a ?? "").Split('.'); var y = b.Split('.'); for (int i = 0; i < 3; i++) { int p = 0, q = 0; if (i < x.Length) int.TryParse(x[i], out p); if (i < y.Length) int.TryParse(y[i], out q); if (p != q) return p.CompareTo(q); } return 0; }
        static object Get(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v : null; }
        public static string Str(Dictionary<string, object> d, string k) { return Convert.ToString(Get(d, k) ?? ""); }
        static bool Yes(Dictionary<string, object> d, string k) { var v = Get(d, k); return v is bool && (bool)v; }
        static int Int(Dictionary<string, object> d, string k) { var v = Get(d, k); return v == null ? 0 : Convert.ToInt32(v); }

        void On(Dictionary<string, object> m)
        {
            switch (Str(m, "t"))
            {
                case "link":
                    lock (lk)
                    {
                        bool on = Yes(m, "on"); string rn = Str(m, "radio"); if (rn != Radio) { held.Clear(); virtB = 0; muteB = false; Radio = rn; } sCtl = Yes(m, "ctl"); sOn = on;
                        if (on)
                        {
                            lastOn = DateTime.UtcNow; bool wasSplit = sSplit; sA = Convert.ToInt64(Get(m, "a")); sB = Convert.ToInt64(Get(m, "b")); sOwnB = Yes(m, "ownB"); sMode = Str(m, "mode"); sSplit = Yes(m, "split"); sTx = Yes(m, "tx"); sMine = Yes(m, "mine"); sCw = Yes(m, "cw");
                            sWpm = Int(m, "wpm"); sRit = Yes(m, "rit"); sXit = Yes(m, "xit"); sRitHz = Int(m, "ritHz"); sXitHz = Int(m, "xitHz");
                            if (sMine) pttSeen = true; else if (ptt && pttSeen) { ptt = false; Say("PTT vom Gateway beendet"); }     // Zeitlimit, SWR-Schutz, STOP TX: erst neu drücken
                            if (wasSplit && !sSplit && !sOwnB) virtB = sA;
                        }
                        else { sTx = sMine = sCw = false; ptt = false; }
                    }
                    if (Changed != null) Changed(); break;
                case "pttNo": lock (lk) ptt = false; if (Changed != null) Changed(); break;
                case "notice": Say("Gateway: " + Str(m, "text")); if (Notice != null) Notice(Str(m, "text")); break;
                case "bridge": if (BridgeMsg != null) BridgeMsg(m); break;
                case "qso": if (Qso != null) Qso(m); break;
            }
        }
        void Send(string t, params object[] kv) { var d = new Dictionary<string, object> { { "t", t } }; for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; var q = outq; if (q != null) try { q.Add(Js().Serialize(d)); } catch (InvalidOperationException) { } }

        // ----- Radio für die Ports -----
        // Ein gesetzter Wert gilt sofort, bis das Radio ihn bestätigt (höchstens 1,5 s) – sonst sähe das Logprogramm kurz den alten
        object Cur(string k, object real) { Held h; if (!held.TryGetValue(k, out h)) return real; if (h.V.Equals(real) || DateTime.UtcNow > h.Until) { held.Remove(k); return real; } return h.V; }
        bool May(string what)
        {
            if (sOn && sCtl) return true; var n = DateTime.UtcNow;
            if (!quiet || (n - quietT).TotalSeconds > 10) { quiet = true; quietT = n; string s = !sOn ? T.L("Kein Radio verbunden", "No radio connected") : T.L("Du hast keine Kontrolle über ", "You do not have control of ") + Radio; Say(s + " (" + what + ")"); if (Notice != null) Notice(s); }
            return false;
        }
        void Put(string k, object v, object real, params object[] kv)
        {
            lock (lk) { if (!May(k)) return; if (Cur(k, real).Equals(v)) return; held[k] = new Held { V = v, Until = DateTime.UtcNow.AddMilliseconds(HOLD) }; Send(k, kv); }
            if (Changed != null) Changed();
        }
        public bool Online { get { lock (lk) return State == Net.Online && lastOn != DateTime.MinValue && (sOn || (DateTime.UtcNow - lastOn).TotalSeconds < 5); } }
        public bool HasRadio { get { return sOn; } } public bool Control { get { return sCtl; } }
        public long FreqA { get { lock (lk) return (long)Cur("a", sA); } set { Put("a", value, sA, "v", value); } }
        // Ohne eigenen VFO B (Flex) gibt es B nur bei Split. Bis dahin merkt sich Link die Frequenz.
        public long FreqB
        {
            get { lock (lk) { bool real = sOwnB || sSplit; return real && sB > 0 ? (long)Cur("b", sB) : virtB > 0 ? virtB : sA; } }
            set { bool real; lock (lk) { if (!May("b")) return; virtB = value; real = sOwnB || sSplit || held.ContainsKey("split"); } if (real) Put("b", value, sB, "v", value); else if (Changed != null) Changed(); }
        }
        public string Mode { get { lock (lk) return (string)Cur("mode", sMode); } set { Put("mode", value, sMode, "v", value); } }
        public bool Split { get { lock (lk) return (bool)Cur("split", sSplit); } set { long b = FreqB; Put("split", value, sSplit, "on", value, "b", b); } }
        public bool Rit { get { lock (lk) return (bool)Cur("rit", sRit); } set { Put("rit", value, sRit, "on", value); } }
        public bool Xit { get { lock (lk) return (bool)Cur("xit", sXit); } set { Put("xit", value, sXit, "on", value); } }
        public int RitHz { get { lock (lk) return (int)Cur("ritHz", sRitHz); } set { value = Math.Max(-9999, Math.Min(9999, value)); Put("ritHz", value, sRitHz, "v", value); } }
        public int XitHz { get { lock (lk) return (int)Cur("xitHz", sXitHz); } set { value = Math.Max(-9999, Math.Min(9999, value)); Put("xitHz", value, sXitHz, "v", value); } }
        public int Wpm { get { lock (lk) return Math.Max(5, (int)Cur("wpm", sWpm)); } set { Put("wpm", value, sWpm, "v", value); } }
        public bool MuteB { get { return muteB; } set { muteB = value; lock (lk) if (sOn && sCtl && sSplit) Send("muteB", "on", value); } }
        public bool Tx { get { lock (lk) return sTx || ptt; } }
        public bool CwBusy { get { return sCw; } }
        // Mehrere Quellen (CAT, PTT-Port): gesendet wird, solange eine gedrückt ist
        public void Ptt(object src, bool on)
        {
            lock (lk)
            {
                if (on)
                {
                    if (!keys.Add(src)) return; if (ptt && tail) { tail = false; tailId++; return; } if (ptt) return; if (!May("PTT") || sCw) return;
                    bool cw = Mode == "CW"; if (AudioOn && !cw && !AudioLive()) { string s = T.L("Nicht gesendet: Der Ton aus dem Logprogramm ist nicht verfügbar", "Not transmitted: the audio of the logging program is not available"); Say(s); if (Notice != null) Notice(s); return; }
                    tail = false; tailId++; ptt = true; pttSeen = false; snd = AudioOn && !cw; enc = new Adpcm(); Send("ptt", "on", true, "audio", snd); Say(snd ? T.L("PTT ein, Ton aus dem Logprogramm", "PTT on, audio from the logging program") : T.L("PTT ein", "PTT on"));
                }
                else { if (!keys.Remove(src) || keys.Count > 0 || !ptt || tail) return; if (!snd) { Off(); } else { tail = true; int n = ++tailId; new Timer(x => { lock (lk) if (tail && n == tailId) Off(); }, null, TAIL, Timeout.Infinite); } }
            }
            if (Changed != null) Changed();
        }
        // Der Ton läuft dem PTT-Signal etwas nach: das Ende noch mitsenden
        void Off() { tail = snd = false; if (!ptt) return; ptt = false; Send("ptt", "on", false); Say(T.L("PTT aus", "PTT off")); }
        public void AudioBlock(float[] f) { lock (lk) { if (!ptt || !snd) return; var q = outq; if (q == null || q.Count > 100) return; try { q.Add(enc.Encode(f)); } catch (InvalidOperationException) { } } }
        public bool AudioSending { get { return ptt && snd; } }
        public void SendCw(string t) { lock (lk) { if (!May("CW")) return; if (ptt) Off(); Send("cw", "text", t); } }
        public void StopCw() { lock (lk) if (sOn && sCtl) Send("cwstop"); }
    }
}
