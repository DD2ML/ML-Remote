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
        void Ptt(bool on); void SendCw(string text);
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
                    string a; try { a = Do(q.TrimStart()); } catch (FormatException) { a = "?;"; } catch (OverflowException) { a = "?;"; }
                    if (a != "") send(a); if (Traffic != null) Traffic(q + ";", a == "" ? null : a);
                }
        }
        // Port geschlossen oder Verbindung weg: nichts darf weiter senden
        public void Reset() { lock (lk) { buf.Length = 0; ai = false; if (pttMine) { pttMine = false; rig.Ptt(false); } } }
        // Radio hat sich geändert: nur melden, wenn das Programm das mit AI1 verlangt hat
        public void Changed() { if (ai) send("IF" + If() + ";"); }

        string If() { return F(rig.FreqA) + "00010" + "+00000" + "00" + "00" + (rig.Tx ? "1" : "0") + ModeOut(rig.Mode, 1) + "00" + (rig.Split ? "1" : "0") + "0" + "00" + "0"; }
        static long Num(string s) { foreach (char c in s) if (c < '0' || c > '9') throw new FormatException(); return long.Parse(s, CultureInfo.InvariantCulture); }
        string Freq(string cmd, string arg, bool b)
        {
            if (arg == "") return cmd + F(b ? rig.FreqB : rig.FreqA) + ";";
            long f = Num(arg); if (f < 30000 || f > 54000000) return "?;"; if (b) rig.FreqB = f; else rig.FreqA = f; return "";
        }
        string Flag(string cmd, string arg, bool cur, Action<bool> set) { if (arg == "") return cmd + (cur ? "1;" : "0;"); if (arg != "0" && arg != "1") return "?;"; set(arg == "1"); return ""; }
        void Key(bool on) { pttMine = on; rig.Ptt(on); }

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
                case "IF": return "IF" + If() + ";";
                case "ZZIF": return "ZZIF" + If() + ";";
                case "MD": if (arg == "") return "MD" + ModeOut(rig.Mode, 1) + ";"; return SetMode(arg.Trim(), 1);
                case "ZZMD": if (arg == "") return "ZZMD" + ModeOut(rig.Mode, 2) + ";"; return SetMode(arg.Trim(), 2);
                case "ZZME": if (arg == "") return "ZZME" + ModeOut(rig.Mode, 2) + ";"; return "";
                case "FR": if (arg == "") return "FR0;"; return arg == "0" ? "" : "?;";
                case "FT": case "ZZSW": case "ZZSP": return Flag(c, arg, rig.Split, v => rig.Split = v);
                case "TX": if (arg == "0") Key(false); else Key(true); return "";
                case "RX": Key(false); return "";
                case "ZZTX": return Flag(c, arg, rig.Tx, Key);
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
