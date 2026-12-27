// WinKeyer an einem virtuellen COM-Port (Host-Betrieb, meldet sich als WK2). Gesendet wird der Text vom Radio über ML-Remote.
// Befehle nach dem WinKeyer3-Handbuch von K1EL. Tastung, Mithörton und Paddle liegen beim Radio, diese Befehle werden nur gelesen.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace MLLink
{
    class WinKey : IDisposable
    {
        const byte VERSION = 23;
        readonly IRig rig; readonly Action<byte[]> send; readonly object lk = new object(); readonly Timer timer;
        readonly List<byte> cmd = new List<byte>(); readonly StringBuilder text = new StringBuilder(); readonly Queue<KeyValuePair<DateTime, byte>> echo = new Queue<KeyValuePair<DateTime, byte>>();
        bool open, echoOn, busy; int potMin = 10; DateTime lastIn, lastSend = DateTime.MinValue, due; int skip;
        public event Action<string> Log;
        public WinKey(IRig r, Action<byte[]> s) { rig = r; send = s; timer = new Timer(x => Tick(), null, 30, 30); }
        public void Dispose() { timer.Dispose(); }
        void Say(string s) { if (Log != null) Log(s); }

        // Anzahl der Folgebytes je Befehl 00–1F (00, 16 gesondert)
        static readonly int[] ARGS = { 0, 1, 1, 1, 2, 3, 1, 0, 0, 1, 0, 1, 1, 1, 1, 15, 1, 1, 1, 0, 1, 0, 0, 1, 1, 1, 1, 2, 1, 1, 0, 0 };
        static int Need(List<byte> c)
        {
            if (c[0] == 0x00) { if (c.Count < 2) return 2; int a = c[1]; return 2 + (a == 0 || a == 4 || a == 14 || a == 15 || a == 22 ? 1 : 0); }
            if (c[0] == 0x16) { if (c.Count < 2) return 2; return c[1] >= 1 && c[1] <= 3 ? 3 : 2; }
            return 1 + ARGS[c[0]];
        }
        public void Feed(byte[] d)
        {
            lock (lk)
                foreach (byte b in d)
                {
                    if (skip > 0) { skip--; continue; }
                    if (cmd.Count == 0 && b >= 0x20) { if (open) Char(b); continue; }
                    cmd.Add(b); if (cmd.Count < Need(cmd)) continue;
                    var c = cmd.ToArray(); cmd.Clear(); Do(c);
                }
        }
        void Char(byte b) { char c = char.ToUpperInvariant((char)b); if (c == '|' || b > 0x7E) return; text.Append(c); lastIn = DateTime.UtcNow; }
        void Do(byte[] c)
        {
            if (c[0] == 0)
                switch (c[1])
                {
                    case 1: case 3: open = false; Clear(); Say(c[1] == 1 ? "WinKeyer: Reset" : "WinKeyer: Host Close"); return;
                    case 2: open = true; Clear(); send(new[] { VERSION }); Say("WinKeyer: Host Open"); return;
                    case 4: send(new[] { c[2] }); return;
                    case 12: send(new byte[256]); return;
                    case 13: skip = 256; return;
                    default: return;
                }
            if (!open) return;
            switch (c[0])
            {
                case 0x02: if (c[1] >= 5) Speed(c[1]); return;                       // 0 = Drehregler: Tempo bleibt beim Radio
                case 0x1C: Flush(); if (c[1] >= 5) Speed(c[1]); return;
                case 0x05: potMin = c[1]; return;
                case 0x07: send(new[] { (byte)(0x80 | Math.Max(0, Math.Min(31, rig.Wpm - potMin))) }); return;
                case 0x08: if (text.Length > 0) text.Length--; return;
                case 0x0A: Clear(); return;
                case 0x0E: echoOn = (c[1] & 4) != 0; return;
                case 0x0F: echoOn = (c[1] & 4) != 0; potMin = c[7]; if (c[2] >= 5) Speed(c[2]); return;
                case 0x15: send(new[] { Status() }); return;
                case 0x1B: string p = "" + char.ToUpperInvariant((char)c[1]) + char.ToUpperInvariant((char)c[2]); text.Append(p == "AR" ? "+" : p == "BT" ? "=" : p); lastIn = DateTime.UtcNow; return;
            }
        }
        void Speed(int w) { w = Math.Min(60, w); if (rig.Wpm != w) { rig.Wpm = w; Say("WinKeyer: " + w + " WPM"); } }
        byte Status() { return (byte)(0xC0 | (busy ? 4 : 0)); }
        // Text löschen und laufende Sendung abbrechen
        void Clear() { bool was = busy; text.Length = 0; echo.Clear(); due = DateTime.MinValue; lastSend = DateTime.MinValue; if (was) { rig.StopCw(); Say("WinKeyer: abgebrochen"); } }
        public void Reset() { lock (lk) { cmd.Clear(); skip = 0; Clear(); open = false; } }

        // Zeichen kommen einzeln: kurz sammeln. Ein Leerzeichen allein wartet auf das nächste Zeichen.
        void Flush()
        {
            string t = text.ToString(); if (t.Trim() == "") return; text.Length = 0; lastSend = DateTime.UtcNow; rig.SendCw(t); Say("CW: " + t);
            if (!echoOn) return; var n = DateTime.UtcNow.AddMilliseconds(150); if (due < n) due = n;
            foreach (char c in t) { due = due.AddMilliseconds(Units(c) * 1200.0 / Math.Max(5, rig.Wpm)); echo.Enqueue(new KeyValuePair<DateTime, byte>(due, (byte)c)); }
        }
        const string CH = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789?/.,=+-@"; static readonly int[] UN = { 5, 9, 11, 7, 1, 9, 9, 7, 3, 13, 9, 9, 7, 5, 11, 11, 13, 7, 5, 3, 7, 9, 9, 11, 13, 11, 19, 17, 15, 13, 11, 9, 11, 13, 15, 17, 15, 13, 17, 19, 13, 13, 15, 17 };
        static int Units(char c) { int i = CH.IndexOf(c); return c == ' ' ? 4 : i < 0 ? 0 : UN[i] + 3; }
        void Tick()
        {
            if (!Monitor.TryEnter(lk)) return;
            try
            {
                var n = DateTime.UtcNow; if (text.Length > 0 && (n - lastIn).TotalMilliseconds > 40) Flush();
                while (echo.Count > 0 && echo.Peek().Key <= n) send(new[] { echo.Dequeue().Value });
                bool b = text.ToString().Trim() != "" || rig.CwBusy || echo.Count > 0 || (n - lastSend).TotalMilliseconds < 700;
                if (b != busy) { busy = b; if (open) send(new[] { Status() }); }
            }
            finally { Monitor.Exit(lk); }
        }
    }
}
