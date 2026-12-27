// CAT-Befehlssatz wie SmartSDR CAT (Kenwood-Grundbefehle und FlexRadio-Befehle ZZ..), Quelle: SmartSDR CAT User Guide v4.1.5.
// Der Logger sieht immer denselben Flex-6600, gleich welches Radio dahinter steht.
using System;
using System.Globalization;
using System.Text;

namespace MLLink
{
    interface IRig
    {
        long FreqA { get; set; } long FreqB { get; set; }
        string Mode { get; set; }                    // LSB USB CW AM FM DIGU DIGL RTTY
        bool Split { get; set; } bool Tx { get; }
        int Wpm { get; set; } bool CwBusy { get; }
        bool Rit { get; set; } bool Xit { get; set; } int RitHz { get; set; } int XitHz { get; set; }
        bool MuteB { get; set; } bool Online { get; }
        void Ptt(object src, bool on); void SendCw(string text); void StopCw();
    }

    class FlexCat
    {
        readonly IRig rig; readonly Action<string> send; readonly StringBuilder buf = new StringBuilder(); readonly object lk = new object();
        bool ai, pttMine;
        public event Action<string, string> Traffic;          // Befehl, Antwort (null = keine Antwort nötig)
        public FlexCat(IRig r, Action<string> s) { rig = r; send = s; }

        static readonly string[,] MODES = { { "LSB", "1", "00" }, { "USB", "2", "01" }, { "CW", "3", "04" }, { "FM", "4", "05" }, { "AM", "5", "06" }, { "DIGL", "6", "09" }, { "DIGU", "9", "07" }, { "RTTY", "6", "30" },
            { "CW", "7", "03" }, { "AM", "", "10" }, { "FM", "", "11" }, { "FM", "", "12" } };       // darunter nur zum Setzen
        static string ModeOut(string m, int col) { for (int i = 0; i < 8; i++) if (MODES[i, 0] == m) return MODES[i, col]; return MODES[1, col]; }
        static string ModeIn(string c, int col) { for (int i = 0; i < MODES.GetLength(0); i++) if (MODES[i, col] == c && c != "") return MODES[i, 0]; return null; }
        static string F(long hz) { return Math.Max(0, hz).ToString("D11", CultureInfo.InvariantCulture); }

        public void Feed(byte[] d)
        {
            lock (lk)
                foreach (byte b in d)
                {
                    char c = (char)b; if (c == '\r' || c == '\n') continue;
                    if (c != ';') { if (buf.Length < 200) buf.Append(c); continue; }
                    string q = buf.ToString(); buf.Length = 0; if (q.Trim() == "") continue;
                    bool on = rig.Online; string a; try { a = on ? Do(q.TrimStart()) : ""; } catch (FormatException) { a = "?;"; } catch (OverflowException) { a = "?;"; }
                    if (a != "") send(a); if (Traffic != null) Traffic(q + ";", !on ? T.L("(kein Radio)", "(no radio)") : a == "" ? null : a);
                }
        }
        // Port geschlossen oder Verbindung weg: nichts darf weiter senden
        public void Reset() { lock (lk) { buf.Length = 0; ai = false; if (pttMine) { pttMine = false; rig.Ptt(this, false); } } }
        // Radio hat sich geändert: nur melden, wenn das Programm das mit AI1 verlangt hat
        public void Changed() { if (ai) send("IF" + If(1) + ";"); }

        // 11 Frequenz, 4 Schritt, 6 Ablage, RIT, XIT, 3 unbenutzt, Senden, Betriebsart (IF einstellig, ZZIF zweistellig), FR, 0, FT, 0, 00, 0
        string If(int col) { return F(rig.FreqA) + "0001" + Hz(rig.Xit ? rig.XitHz : rig.RitHz) + (rig.Rit ? "1" : "0") + (rig.Xit ? "1" : "0") + "000" + (rig.Tx ? "1" : "0") + ModeOut(rig.Mode, col) + "00" + (rig.Split ? "1" : "0") + "0000"; }
        static string Hz(int v) { return (v < 0 ? "-" : "+") + Math.Min(99999, Math.Abs(v)).ToString("D5", CultureInfo.InvariantCulture); }
        // Ablage mit Vorzeichen, z. B. +00100
        static int Off(string s) { s = s.Trim(); int g = s.StartsWith("-") ? -1 : 1; long v = Num(s.TrimStart('+', '-')); if (v > 99999) throw new FormatException(); return g * (int)v; }
        string OffCmd(string cmd, string arg, int cur, Action<int> set) { if (arg == "") return cmd + Hz(cur) + ";"; set(Off(arg)); return ""; }
        // Schritt ohne Angabe: 10 Hz in CW und DIGU/DIGL, sonst 50 Hz
        string Step(string arg, int dir, int cur, Action<int> set) { int n = arg.Trim() == "" ? (rig.Mode == "CW" || rig.Mode.StartsWith("DIG") ? 10 : 50) : (int)Math.Min(99999, Num(arg.Trim())); set(Math.Max(-99999, Math.Min(99999, cur + dir * n))); return ""; }
        static long Num(string s) { if (s == "") throw new FormatException(); foreach (char c in s) if (c < '0' || c > '9') throw new FormatException(); return long.Parse(s, CultureInfo.InvariantCulture); }
        string Freq(string cmd, string arg, bool b)
        {
            if (arg == "") return cmd + F(b ? rig.FreqB : rig.FreqA) + ";";
            long f = Num(arg); if (f < 30000 || f > 54000000) return "?;"; if (b) rig.FreqB = f; else rig.FreqA = f; return "";
        }
        string Flag(string cmd, string arg, bool cur, Action<bool> set) { if (arg == "") return cmd + (cur ? "1;" : "0;"); if (arg != "0" && arg != "1") return "?;"; set(arg == "1"); return ""; }
        void Key(bool on) { pttMine = on; rig.Ptt(this, on); }

        string Do(string q)
        {
            int n = q.StartsWith("ZZ", StringComparison.OrdinalIgnoreCase) ? 4 : 2; if (q.Length < n) return "?;";
            string c = q.Substring(0, n).ToUpperInvariant(), arg = q.Substring(n);
            switch (c)
            {
                case "ID": return arg == "" ? "ID909;" : "?;";                       // FLEX-6600
                case "PS": return arg == "" ? "PS1;" : "";
                case "FA": case "ZZFA": return Freq(c, arg.Trim(), false);
                case "FB": case "ZZFB": return Freq(c, arg.Trim(), true);
                case "IF": return "IF" + If(1) + ";";
                case "ZZIF": return "ZZIF" + If(2) + ";";
                case "MD": if (arg == "") return "MD" + ModeOut(rig.Mode, 1) + ";"; return SetMode(arg.Trim(), 1);
                case "ZZMD": if (arg == "") return "ZZMD" + ModeOut(rig.Mode, 2) + ";"; return SetMode(arg.Trim(), 2);
                case "ZZME": if (arg == "") return "ZZME" + ModeOut(rig.Mode, 2) + ";"; return "";
                case "FR": if (arg == "") return "FR0;"; return arg == "0" ? "" : "?;";
                case "FT": case "ZZSW": case "ZZSP": return Flag(c, arg, rig.Split, v => rig.Split = v);
                case "TX": if (arg == "0") Key(false); else Key(true); return "";
                case "RX": Key(false); return "";
                case "ZZTX": return Flag(c, arg, rig.Tx, Key);
                case "RT": case "ZZRT": return Flag(c, arg, rig.Rit, v => rig.Rit = v);
                case "XT": case "ZZXS": return Flag(c, arg, rig.Xit, v => rig.Xit = v);
                case "ZZRG": return OffCmd(c, arg, rig.RitHz, v => rig.RitHz = v);
                case "ZZXG": return OffCmd(c, arg, rig.XitHz, v => rig.XitHz = v);
                case "RC": case "ZZRC": rig.RitHz = 0; return "";
                case "ZZXC": rig.XitHz = 0; return "";
                case "RU": case "ZZRU": return Step(arg, 1, rig.RitHz, v => rig.RitHz = v);
                case "RD": case "ZZRD": return Step(arg, -1, rig.RitHz, v => rig.RitHz = v);
                case "ZZMB": return Flag(c, arg, rig.MuteB, v => rig.MuteB = v);
                case "AI": case "ZZAI": if (arg == "") return c + (ai ? "1;" : "0;"); ai = arg != "0"; return "";
                case "KS": if (arg == "") return "KS" + rig.Wpm.ToString("D3") + ";"; rig.Wpm = (int)Math.Max(5, Math.Min(60, Num(arg.Trim()))); return "";
                case "KY": if (arg == "") return rig.CwBusy ? "KY1;" : "KY0;"; if (arg.Length < 2) return "?;"; rig.SendCw(arg.Substring(1)); return "";
                case "SM": return "SM00000;";
                case "ZZSM": return "ZZSM0000;";
                case "SA": return arg == "" ? "SA0;" : "";
                default: return "?;";
            }
        }
        string SetMode(string a, int col) { string m = ModeIn(a, col); if (m == null) return "?;"; if (col == 1 && a == "6" && rig.Mode == "RTTY") return ""; rig.Mode = m; return ""; }
    }
}
