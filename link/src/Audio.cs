// Ton eines einzelnen Programms abgreifen (Windows „Process Loopback“), gleich auf welcher Soundkarte es spielt.
// Ergebnis: 12 kHz mono in Blöcken zu 240 Werten, wie sie auch das Mikrofon im Browser liefert.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MLLink
{
    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int share, uint flags, long buffer, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames); [PreserveSig] int GetStreamLatency(out long t); [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int share, IntPtr format, IntPtr closest); [PreserveSig] int GetMixFormat(out IntPtr format); [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start(); [PreserveSig] int Stop(); [PreserveSig] int Reset(); [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, out IntPtr service);
    }
    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient { [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong pos, out ulong qpc); [PreserveSig] int ReleaseBuffer(uint frames); [PreserveSig] int GetNextPacketSize(out uint frames); }
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOp { [PreserveSig] int GetActivateResult(out int hr, out IntPtr unk); }
    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateDone { [PreserveSig] int ActivateCompleted(IntPtr op); }
    // Ohne diese Kennung lehnt Windows den Rückruf ab
    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    class ActivateDone : IActivateDone, IAgileObject { public readonly ManualResetEvent Ev = new ManualResetEvent(false); public int ActivateCompleted(IntPtr op) { Ev.Set(); return 0; } }

    class ProgramAudio
    {
        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
        static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid, IntPtr prop, [MarshalAs(UnmanagedType.Interface)] IActivateDone done, out IntPtr op);
        const uint LOOPBACK = 0x20000, EVENT = 0x40000, AUTOCONVERT = 0x80000000, QUALITY = 0x08000000; const int RATE = 48000, DEC = 4;

        public event Action<float[]> Block; public event Action<string> Log; public event Action Changed;
        string prog = ""; volatile int run; volatile bool live; public string Status = ""; public float Gain = 1; float peak; readonly object lk = new object();
        public bool Live { get { return live; } }
        public float TakePeak() { lock (lk) { float p = peak; peak = 0; return p; } }
        void Set(bool on, string s) { if (live == on && Status == s) return; live = on; bool n = Status != s; Status = s; if (n && Log != null) Log(T.L("Ton: ", "Audio: ") + s); if (Changed != null) Changed(); }
        public void Start(string name) { Stop(); prog = name ?? ""; if (prog == "") { Set(false, T.L("kein Programm gewählt", "no program selected")); return; } int id = ++run; new Thread(() => Loop(id)) { IsBackground = true }.Start(); }
        public void Stop() { run++; Set(false, ""); }
        void Loop(int id)
        {
            while (id == run)
            {
                try
                {
                    int pid = Find(prog); if (pid == 0) { Set(false, prog + T.L(" läuft nicht", " is not running")); Wait(id, 2000); continue; }
                    Capture(id, pid);
                }
                catch (Exception e) { if (id == run) Set(false, Explain(e)); }
                Wait(id, 3000);
            }
        }
        void Wait(int id, int ms) { for (int i = 0; i < ms && id == run; i += 100) Thread.Sleep(100); }
        static string Explain(Exception e)
        {
            var c = e as COMException; if (c == null && !(e is DllNotFoundException) && !(e is EntryPointNotFoundException)) return e.Message;
            uint h = c == null ? 0 : (uint)c.ErrorCode; string x = c == null ? e.Message : c.Message + " 0x" + h.ToString("X8");
            return h == 0x80070002 || h == 0x80004001 || h == 0x80070057 || h == 0x8000000E || c == null ? T.L("Dieses Windows kann den Ton einzelner Programme nicht abgreifen (nötig: Windows 11). ", "This Windows cannot capture a single program (Windows 11 required). ") + x : x;
        }
        // Mehrere gleichnamige Prozesse: der mit Fenster, sonst der erste
        static int Find(string name)
        {
            int any = 0, win = 0; foreach (var p in Process.GetProcessesByName(name)) using (p) try { if (any == 0) any = p.Id; if (win == 0 && p.MainWindowHandle != IntPtr.Zero) win = p.Id; } catch (InvalidOperationException) { }
            return win != 0 ? win : any;
        }
        // Über die Prozessliste: geht auch, wenn das Logprogramm mit Administratorrechten läuft
        static bool Runs(int pid) { try { using (Process.GetProcessById(pid)) return true; } catch (ArgumentException) { return false; } }
        static void Ok(int hr, string what) { if (hr < 0) throw new COMException(what, hr); }

        void Capture(int id, int pid)
        {
            IntPtr fmt = IntPtr.Zero, op = IntPtr.Zero, unk = IntPtr.Zero, svc = IntPtr.Zero; IAudioClient cl = null; IAudioCaptureClient cap = null; var ready = new AutoResetEvent(false);
            try
            {
                unk = Activate(pid); cl = (IAudioClient)Marshal.GetObjectForIUnknown(unk);
                fmt = Marshal.AllocHGlobal(18); foreach (var x in new[] { new[] { 0, 1 }, new[] { 2, 2 }, new[] { 12, 4 }, new[] { 14, 16 }, new[] { 16, 0 } }) Marshal.WriteInt16(fmt, x[0], (short)x[1]); Marshal.WriteInt32(fmt, 4, RATE); Marshal.WriteInt32(fmt, 8, RATE * 4);   // PCM 16 Bit stereo
                Ok(cl.Initialize(0, LOOPBACK | EVENT | AUTOCONVERT | QUALITY, 2000000, 0, fmt, IntPtr.Zero), "Initialize"); Ok(cl.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
                var iid = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"); Ok(cl.GetService(ref iid, out svc), "GetService"); cap = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(svc);
                Ok(cl.Start(), "Start"); Set(true, prog + T.L(" wird abgehört", " is being captured")); var buf = new short[0]; var chk = DateTime.UtcNow; hn = 0; on = 0; phase = 0; Array.Clear(hist, 0, hist.Length);
                while (id == run)
                {
                    ready.WaitOne(200); uint n; Ok(cap.GetNextPacketSize(out n), "GetNextPacketSize");
                    while (n > 0)
                    {
                        IntPtr d; uint f, fl; ulong a, b; Ok(cap.GetBuffer(out d, out f, out fl, out a, out b), "GetBuffer"); int c = (int)f * 2; if (buf.Length < c) buf = new short[c];
                        if ((fl & 2) != 0 || d == IntPtr.Zero) Array.Clear(buf, 0, c); else Marshal.Copy(d, buf, 0, c); Ok(cap.ReleaseBuffer(f), "ReleaseBuffer"); Feed(buf, (int)f); Ok(cap.GetNextPacketSize(out n), "GetNextPacketSize");
                    }
                    if ((DateTime.UtcNow - chk).TotalSeconds > 1) { chk = DateTime.UtcNow; if (!Runs(pid)) { Set(false, prog + T.L(" läuft nicht", " is not running")); break; } }
                }
            }
            finally
            {
                if (cl != null) cl.Stop(); if (cap != null) Marshal.ReleaseComObject(cap); if (cl != null) Marshal.ReleaseComObject(cl);
                if (svc != IntPtr.Zero) Marshal.Release(svc); if (unk != IntPtr.Zero) Marshal.Release(unk); if (fmt != IntPtr.Zero) Marshal.FreeHGlobal(fmt); ready.Close(); GC.KeepAlive(op);
            }
        }
        IntPtr Activate(int pid)
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS { Art = 1 Prozess, Prozess-Nr., 0 = samt Unterprozessen } in einem PROPVARIANT (VT_BLOB)
            IntPtr par = Marshal.AllocHGlobal(12), pv = Marshal.AllocHGlobal(24), op = IntPtr.Zero; var done = new ActivateDone();
            try
            {
                Marshal.WriteInt32(par, 0, 1); Marshal.WriteInt32(par, 4, pid); Marshal.WriteInt32(par, 8, 0); for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0); Marshal.WriteInt16(pv, 0, 65); Marshal.WriteInt32(pv, 8, 12); Marshal.WriteIntPtr(pv, IntPtr.Size == 8 ? 16 : 12, par);
                var iid = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"); Ok(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, pv, done, out op), "ActivateAudioInterfaceAsync");
                if (!done.Ev.WaitOne(8000)) throw new TimeoutException("ActivateAudioInterfaceAsync: " + T.L("keine Antwort", "no answer"));
                var o = (IActivateOp)Marshal.GetObjectForIUnknown(op); int hr; IntPtr u; Ok(o.GetActivateResult(out hr, out u), "GetActivateResult"); Ok(hr, "Process Loopback"); if (u == IntPtr.Zero) throw new Exception("Process Loopback: leer"); Marshal.ReleaseComObject(o); return u;
            }
            finally { if (op != IntPtr.Zero) Marshal.Release(op); if (done.Ev.WaitOne(0)) { Marshal.FreeHGlobal(par); Marshal.FreeHGlobal(pv); } GC.KeepAlive(done); }
        }

        // 48 kHz stereo → 12 kHz mono: Tiefpass 4,8 kHz (96 Stützstellen), jeder vierte Wert
        const int TAPS = 96; static readonly float[] FIR = Design(); readonly float[] hist = new float[TAPS]; int hn, on, phase; float[] outb = new float[240];
        static float[] Design() { var h = new float[TAPS]; double s = 0, fc = 4800.0 / RATE; for (int i = 0; i < TAPS; i++) { double x = i - (TAPS - 1) / 2.0, w = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (TAPS - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (TAPS - 1)); h[i] = (float)(Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x) * w); s += h[i]; } for (int i = 0; i < TAPS; i++) h[i] = (float)(h[i] / s); return h; }
        void Feed(short[] b, int frames)
        {
            float g = Gain / 65536f;
            for (int i = 0; i < frames; i++)
            {
                hist[hn] = (b[2 * i] + b[2 * i + 1]) * g; hn = (hn + 1) % TAPS; if (++phase < DEC) continue; phase = 0;
                float s = 0; int k = hn; for (int j = 0; j < TAPS; j++) { s += FIR[j] * hist[k]; if (++k == TAPS) k = 0; }
                float a = Math.Abs(s); lock (lk) if (a > peak) peak = a; outb[on++] = Math.Max(-1, Math.Min(1, s)); if (on == 240) { on = 0; var o = outb; outb = new float[240]; if (Block != null) Block(o); }
            }
        }
    }

    // IMA-ADPCM wie public/adpcm.js auf dem Gateway: Kennbyte 3, Startzustand (4 Byte), dann 4 Bit je Wert
    class Adpcm
    {
        static readonly int[] IDX = { -1, -1, -1, -1, 2, 4, 6, 8 };
        static readonly int[] STEP = { 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767 };
        int pred, idx;
        public byte[] Encode(float[] f)
        {
            var o = new byte[5 + f.Length / 2]; o[0] = 3; o[1] = (byte)pred; o[2] = (byte)(pred >> 8); o[3] = (byte)idx;
            for (int i = 0; i < f.Length; i++)
            {
                int s = Math.Max(-32768, Math.Min(32767, (int)Math.Floor(f[i] * 32767.0 + 0.5))), st = STEP[idx], diff = s - pred, code = 0; if (diff < 0) { code = 8; diff = -diff; }
                int delta = st >> 3; if (diff >= st) { code |= 4; diff -= st; delta += st; } if (diff >= st >> 1) { code |= 2; diff -= st >> 1; delta += st >> 1; } if (diff >= st >> 2) { code |= 1; delta += st >> 2; }
                pred = Math.Max(-32768, Math.Min(32767, pred + ((code & 8) != 0 ? -delta : delta))); idx = Math.Max(0, Math.Min(88, idx + IDX[code & 7])); o[5 + i / 2] |= (byte)((i & 1) != 0 ? code << 4 : code);
            }
            return o;
        }
    }
}
