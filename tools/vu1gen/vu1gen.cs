// Translates a VU1 micro program to C++ (SSE4.1).
//
// Every program starts with empty pipelines, so all stalls and all flag/Q/P visibility can be worked out here.
// Code is generated per (address, pipeline state) pair; XGKICK is the only stall that depends on run time data and
// gets one variant per possible remaining pipeline state.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public static class Vu1Gen
{
    class Usage
    {
        public List<int[]> VfRead = new List<int[]>(); // reg, lanes (x=8 y=4 z=2 w=1)
        public int WReg, WLanes, WLat;
        public int ViRead, ViW, ViLat = 1;
        public bool Delays, Fdiv, Efu, WaitQ, WaitP, Kick, Branch, Cond, ReadsQ, ReadsMac, ReadsClip, ReadsP;
    }

    class State
    {
        public int Pc;
        public int[] Vf = new int[128];
        public int[] Vi = new int[16];
        public int Q, P, PRes;
        public List<int> Mac = new List<int>(), Clip = new List<int>();
        public int Bb; // register whose previous value the first (conditional branch) pair must see
        public bool Kick; // the XGKICK at Pc has already waited
        public string Key()
        {
            var b = new StringBuilder();
            b.Append(Pc.ToString("x")).Append(Kick ? "K" : "");
            for (int i = 0; i < 128; i++) if (Vf[i] > 0) b.Append(" f").Append(i).Append(':').Append(Vf[i]);
            for (int i = 0; i < 16; i++) if (Vi[i] > 0) b.Append(" i").Append(i).Append(':').Append(Vi[i]);
            b.Append(" q").Append(Q).Append(" p").Append(P).Append(',').Append(PRes);
            b.Append(" m").Append(string.Join(",", Mac)).Append(" c").Append(string.Join(",", Clip)).Append(" b").Append(Bb);
            return b.ToString();
        }
        public State Clone()
        {
            var s = (State)MemberwiseClone();
            s.Vf = (int[])Vf.Clone(); s.Vi = (int[])Vi.Clone();
            s.Mac = new List<int>(Mac); s.Clip = new List<int>(Clip);
            return s;
        }
    }

    class Line { public string Text; public int MacDef = -1; }
    class Block
    {
        public int Id; public State S;
        public List<Line> Lines = new List<Line>();
        public List<Block> Succ = new List<Block>();
        public bool Ends;
        // MAC slots: 0 = committed at entry, 1.. = pending at entry, 100+n = produced here
        public HashSet<int> MacUse = new HashSet<int>();
        public List<int> MacOut = new List<int>();
        public HashSet<int> LiveIn = new HashSet<int>();
        public HashSet<int> Need = new HashSet<int>();
    }

    static uint[] L, H; static int N; static Usage[] Up, Lo;
    static Dictionary<int, List<int>> JrTargets = new Dictionary<int, List<int>>();
    static Dictionary<string, Block> Map = new Dictionary<string, Block>();
    static List<Block> Blocks = new List<Block>();
    static Queue<Block> Work = new Queue<Block>();

    static int F(uint v, int s, int m) { return (int)(v >> s) & m; }
    static int Lane(int c) { return 1 << (3 - c); }
    static bool IBit(int i) { return (H[i] & 0x80000000u) != 0; }
    static bool EBit(int i) { return (H[i] & 0x40000000u) != 0; }
    static int Special(uint v) { return (int)((v & 3) | ((v >> 4) & 0x7c)); }
    static int UpperOp(uint u) { int o = (int)(u & 0x3f); return o >= 0x3c ? 0x100 | Special(u) : o; }

    static Usage DecodeUpper(uint u)
    {
        var r = new Usage(); int op = UpperOp(u), o = op & 0xff; bool sp = op >= 0x100;
        int d = F(u, 21, 15), ft = F(u, 16, 31), fs = F(u, 11, 31), fd = F(u, 6, 31);
        r.WLat = 4;
        if (sp && (o == 0x2f || o == 0x30)) return r;
        if (sp && o >= 0x10 && o <= 0x17) { r.VfRead.Add(new[] { fs, d }); r.WReg = ft; r.WLanes = d; return r; }
        if (sp && o == 0x1d) { r.VfRead.Add(new[] { fs, d }); r.WReg = ft; r.WLanes = d; return r; }
        if (sp && o == 0x1f) { r.VfRead.Add(new[] { fs, 14 }); r.VfRead.Add(new[] { ft, 1 }); return r; }
        if (o > 0x2f || (sp && (o == 0x2b || o == 0x1f))) throw new Exception("reserved upper " + u.ToString("x8"));
        r.VfRead.Add(new[] { fs, d });
        if (o <= 0x1b) r.VfRead.Add(new[] { ft, Lane(o & 3) });
        else if (o >= 0x28) r.VfRead.Add(new[] { ft, o == 0x2e ? 14 : d });
        r.ReadsQ = o == 0x1c || o == 0x20 || o == 0x21 || o == 0x24 || o == 0x25;
        if (!sp) { r.WReg = fd; r.WLanes = d; }
        if (r.WReg == 0 || r.WLanes == 0) { r.WReg = 0; r.WLanes = 0; }
        return r;
    }

    static Usage DecodeLower(uint l)
    {
        var r = new Usage(); if (l == 0 || l == 0x8000033cu) return r;
        int op = (int)(l >> 25), d = F(l, 21, 15), vt = F(l, 16, 31), vs = F(l, 11, 31), it = F(l, 16, 15), si = F(l, 11, 15), id = F(l, 6, 15);
        Action<int> rd = x => { if (x != 0) r.ViRead |= 1 << x; };
        switch (op)
        {
            case 0x00: rd(si); r.WReg = vt; r.WLanes = d; r.WLat = 4; break;
            case 0x01: rd(it); r.VfRead.Add(new[] { vs, d }); break;
            case 0x04: rd(si); r.ViW = it; r.ViLat = 4; break;
            case 0x05: rd(si); rd(it); break;
            case 0x08: case 0x09: rd(si); r.ViW = it; r.Delays = true; break;
            case 0x10: case 0x12: case 0x13: r.ViW = 1; r.ReadsClip = true; break;
            case 0x1a: rd(si); r.ViW = it; r.ReadsMac = true; break;
            case 0x1c: r.ViW = it; r.ReadsClip = true; break;
            case 0x20: r.Branch = true; break;
            case 0x21: r.Branch = true; r.ViW = it; break;
            case 0x24: r.Branch = true; rd(si); break;
            case 0x25: r.Branch = true; rd(si); r.ViW = it; break;
            case 0x28: case 0x29: r.Branch = r.Cond = true; rd(si); rd(it); break;
            case 0x2c: case 0x2d: case 0x2e: case 0x2f: r.Branch = r.Cond = true; rd(si); break;
            case 0x40:
                int f = (int)(l & 0x3f);
                if (f == 0x30 || f == 0x31 || f == 0x34 || f == 0x35) { rd(si); rd(it); r.ViW = id; r.Delays = true; break; }
                if (f == 0x32) { rd(si); r.ViW = it; r.Delays = true; break; }
                if (f < 0x3c) throw new Exception("reserved lower " + l.ToString("x8"));
                switch (Special(l))
                {
                    case 0x30: r.VfRead.Add(new[] { vs, d }); r.WReg = vt; r.WLanes = d; r.WLat = 4; break;
                    case 0x31: r.VfRead.Add(new[] { vs, 15 }); r.WReg = vt; r.WLanes = d; r.WLat = 4; break;
                    case 0x34: case 0x36: rd(si); r.ViW = si; r.Delays = true; r.WReg = vt; r.WLanes = d; r.WLat = 4; break;
                    case 0x35: case 0x37: rd(it); r.ViW = it; r.Delays = true; r.VfRead.Add(new[] { vs, d }); break;
                    case 0x38: r.Fdiv = true; r.VfRead.Add(new[] { vs, Lane(F(l, 21, 3)) }); r.VfRead.Add(new[] { vt, Lane(F(l, 23, 3)) }); break;
                    case 0x39: r.Fdiv = true; r.VfRead.Add(new[] { vt, Lane(F(l, 23, 3)) }); break;
                    case 0x3b: r.WaitQ = true; break;
                    case 0x3c: r.VfRead.Add(new[] { vs, Lane(F(l, 21, 3)) }); r.ViW = it; r.Delays = true; break;
                    case 0x3d: rd(si); r.WReg = vt; r.WLanes = d; r.WLat = 4; break;
                    case 0x3e: rd(si); r.ViW = it; r.ViLat = 4; break;
                    case 0x3f: rd(si); rd(it); break;
                    case 0x64: r.WReg = vt; r.WLanes = d; r.WLat = 4; r.ReadsP = true; break;
                    case 0x68: case 0x69: r.ViW = it; break;
                    case 0x6c: rd(si); r.Kick = true; break;
                    case 0x7a: r.Efu = true; r.VfRead.Add(new[] { vs, Lane(F(l, 21, 3)) }); break;
                    case 0x7b: r.WaitP = true; r.Efu = true; break;
                    default: throw new Exception("unsupported lower " + l.ToString("x8"));
                }
                break;
            default: throw new Exception("unsupported lower " + l.ToString("x8"));
        }
        if (r.WReg == 0 || r.WLanes == 0) { r.WReg = 0; r.WLanes = 0; }
        return r;
    }

    static int Imm11(uint l) { return ((int)(l << 21)) >> 21; }

    // ---- which pending results can still matter when a block starts at pc ----
    static List<int> Next(int i, bool inSlot, int branchAt, bool ending, out int nb, out bool ne)
    {
        nb = -1; ne = false; var r = new List<int>();
        if (ending) return r;
        ne = EBit(i);
        if (branchAt >= 0)
        {
            uint l = L[branchAt]; int op = (int)(l >> 25);
            if (op == 0x24 || op == 0x25) r.AddRange(JrTargets[branchAt]);
            else { r.Add((branchAt + 1 + Imm11(l)) & 0x7ff); if (Lo[branchAt].Cond) r.Add(i + 1); }
            return r.Where(x => x < N).ToList();
        }
        if (Lo[i].Branch) nb = i;
        if (i + 1 < N) r.Add(i + 1);
        return r;
    }

    static bool ReadWithin(int i, int depth, int branchAt, bool ending, Func<int, bool> reads)
    {
        if (depth <= 0 || i >= N) return false;
        if (reads(i)) return true;
        int nb; bool ne;
        foreach (int n in Next(i, false, branchAt, ending, out nb, out ne))
            if (ReadWithin(n, depth - 1, nb, ne, reads)) return true;
        return false;
    }

    static void Normalise(State s)
    {
        for (int i = 0; i < 128; i++)
            if (s.Vf[i] > 0)
            {
                int reg = i >> 2, lane = Lane(i & 3);
                Func<int, bool> f = p => Up[p].VfRead.Concat(Lo[p].VfRead).Any(a => a[0] == reg && (a[1] & lane) != 0);
                while (s.Vf[i] > 0 && !ReadWithin(s.Pc, s.Vf[i], -1, false, f)) s.Vf[i] = 0;
            }
            else s.Vf[i] = 0;
        for (int r = 0; r < 16; r++)
            if (s.Vi[r] > 0) { int rr = r; if (!ReadWithin(s.Pc, s.Vi[r], -1, false, p => (Lo[p].ViRead >> rr & 1) != 0)) s.Vi[r] = 0; }
            else s.Vi[r] = 0;
        if (s.Q > 0 && !ReadWithin(s.Pc, s.Q, -1, false, p => Up[p].ReadsQ || Lo[p].Fdiv || Lo[p].WaitQ)) s.Q = 0;
        if (s.Q < 0) s.Q = 0;
        if (s.P > 0 && !ReadWithin(s.Pc, s.P, -1, false, p => Lo[p].ReadsP || Lo[p].Efu)) { s.P = 0; s.PRes = 0; }
        if (s.P < 0) s.P = 0; if (s.PRes < 0) s.PRes = 0;
        if (s.Mac.Count > 0 && !ReadWithin(s.Pc, s.Mac.Last(), -1, false, p => Lo[p].ReadsMac)) s.Mac.Clear();
        if (s.Clip.Count > 0 && !ReadWithin(s.Pc, s.Clip.Last(), -1, false, p => Lo[p].ReadsClip)) s.Clip.Clear();
        if (s.Bb != 0 && !(Lo[s.Pc].Cond && !IBit(s.Pc) && (Lo[s.Pc].ViRead >> s.Bb & 1) != 0)) s.Bb = 0;
    }

    static Block Get(State s)
    {
        string k = s.Key(); Block b;
        if (Map.TryGetValue(k, out b)) return b;
        b = new Block { Id = Blocks.Count, S = s }; Map[k] = b; Blocks.Add(b); Work.Enqueue(b);
        if (Blocks.Count > 20000) throw new Exception("too many variants");
        return b;
    }

    // ---- code generation of one block ----
    class Ev { public int Ready; public string Name; public int Slot; }

    class Emit
    {
        public Block B; int tmp = 1; // 0 is taken by the values loaded at entry
        string[] vf = new string[32]; bool[] vfDirty = new bool[32];
        string[] vi = new string[16]; bool[] viDirty = new bool[16];
        Dictionary<string, int> clean = new Dictionary<string, int>(); // name -> lanes free of denormals, Inf and NaN
        Dictionary<string, string> clamp = new Dictionary<string, string>(), flush = new Dictionary<string, string>(), bcast = new Dictionary<string, string>();
        string acc; bool accDirty; string iReg; bool iDirty;
        string q, qp, p, pp; int qReady, pReady; // pending value visible from that cycle on
        List<Ev> mac = new List<Ev>(), clip = new List<Ev>(); string clipWork; bool clipDirty;
        int macDefs;

        void O(string t, int def = -1) { B.Lines.Add(new Line { Text = t, MacDef = def }); }
        string T(string pre) { return pre + (tmp++); }

        string Vf(int r)
        {
            if (r == 0) return "vf0";
            if (vf[r] == null) { vf[r] = "f" + r; O("const __m128 f" + r + " = s.vf[" + r + "];"); clean[vf[r]] = 0; }
            return vf[r];
        }
        string Vi(int r)
        {
            if (r == 0) return "0";
            if (vi[r] == null) { vi[r] = "i" + r; O("const int32_t i" + r + " = s.vi[" + r + "];"); }
            return vi[r];
        }
        int CleanOf(string n) { int c; return n == "vf0" ? 15 : clean.TryGetValue(n, out c) ? c : 0; }
        string Op(string n, int lanes)
        {
            if ((CleanOf(n) & lanes) == lanes) return n;
            string c; if (clamp.TryGetValue(n, out c)) return c;
            c = T("c"); O("const __m128 " + c + " = vuClamp(" + n + ");"); clamp[n] = c; return c;
        }
        string OpFlushed(string n, int lanes)
        {
            if ((CleanOf(n) & lanes) == lanes) return n;
            string c; if (flush.TryGetValue(n, out c)) return c;
            string k = Op(n, lanes); c = T("z"); O("const __m128 " + c + " = vuFlush(" + k + ");"); flush[n] = c; return c;
        }
        string Bc(string n, int c)
        {
            string k = n + "/" + c, r; if (bcast.TryGetValue(k, out r)) return r;
            r = T("h"); O("const __m128 " + r + " = _mm_shuffle_ps(" + n + ", " + n + ", " + (c * 0x55) + ");"); bcast[k] = r; return r;
        }
        string Scalar(int reg, int c) { return "_mm_cvtss_f32(" + (c == 0 ? Op(Vf(reg), 8) : Bc(Op(Vf(reg), Lane(c)), c)) + ")"; }
        string Acc() { if (acc == null) { acc = "acc0"; O("const __m128 acc0 = s.acc;"); } return acc; }
        string Q(int cyc)
        {
            if (qp != null && qReady <= cyc) { q = qp; qp = null; }
            if (q == null) { q = "q0"; O("const float q0 = s.q;"); }
            return q;
        }
        string P(int cyc)
        {
            if (pp != null && pReady <= cyc) { p = pp; pp = null; }
            if (p == null) { p = "p0"; O("const float p0 = s.p;"); }
            return p;
        }
        string I() { if (iReg == null) { iReg = "k0"; O("const float k0 = s.i;"); } return iReg; }
        static int Blend(int d) { return ((d & 8) >> 3) | ((d & 4) >> 1) | ((d & 2) << 1) | ((d & 1) << 3); }

        void SetVf(int r, string val, int lanes, int cl, string old)
        {
            string n = T("v");
            if (lanes == 15) { O("const __m128 " + n + " = " + val + ";"); clean[n] = cl; }
            else { O("const __m128 " + n + " = _mm_blend_ps(" + old + ", " + val + ", " + Blend(lanes) + ");"); clean[n] = (CleanOf(old) & ~lanes) | (cl & lanes); }
            vf[r] = n; vfDirty[r] = true;
        }
        void SetVi(int r, string e) { if (r == 0) return; string n = T("n"); O("const int32_t " + n + " = " + e + ";"); vi[r] = n; viDirty[r] = true; }

        static string Latest(List<Ev> l, int cyc, out Ev ev) { ev = l.Where(e => e.Ready <= cyc).Last(); return ev.Name; }

        public void Run()
        {
            State s = B.S;
            int[] vfr = (int[])s.Vf.Clone(), vir = (int[])s.Vi.Clone();
            int pres = s.PRes, t = 0, pc = s.Pc;
            if (s.Q > 0) { qp = "s.qp"; qReady = s.Q; }
            if (s.P > 0) { pp = "s.pp"; pReady = s.P; }
            mac.Add(new Ev { Ready = int.MinValue, Name = "s.mac", Slot = 0 });
            for (int k = 0; k < s.Mac.Count; k++) mac.Add(new Ev { Ready = s.Mac[k], Name = "s.macq[" + k + "]", Slot = k + 1 });
            clip.Add(new Ev { Ready = int.MinValue, Name = "s.clip" });
            for (int k = 0; k < s.Clip.Count; k++) clip.Add(new Ev { Ready = s.Clip[k], Name = "s.clipq[" + k + "]" });
            int bb = s.Bb; string bbName = bb != 0 ? "s.bb" : null;
            int branchAt = -1; string cond = null, target = null; bool ending = false; bool kickReady = s.Kick;
            for (int count = 0; ; count++)
            {
                if (pc >= N) throw new Exception("ran off the program");
                Usage u = Up[pc], l = Lo[pc]; bool ib = IBit(pc);
                int ready = t;
                foreach (var a in u.VfRead.Concat(l.VfRead)) for (int c = 0; c < 4; c++) if ((a[1] & Lane(c)) != 0) ready = Math.Max(ready, vfr[a[0] * 4 + c]);
                for (int r = 1; r < 16; r++) if ((l.ViRead >> r & 1) != 0) ready = Math.Max(ready, vir[r]);
                if ((l.Fdiv || l.WaitQ) && qp != null) ready = Math.Max(ready, qReady);
                if (l.Efu) ready = Math.Max(ready, pres);
                if (l.WaitP && pp != null) ready = Math.Max(ready, pReady);
                t = ready;
                if ((l.Kick && !kickReady) || (count >= 200 && branchAt < 0 && !ending))
                {
                    if (branchAt >= 0 || ending) throw new Exception("XGKICK in a delay slot at " + (pc * 8).ToString("x"));
                    Leave(pc, t, vfr, vir, pres, bb, bbName, null, null, -1, false, l.Kick);
                    return;
                }
                kickReady = false;
                O("// " + (pc * 8).ToString("x") + " @" + t);
                // upper: everything is read before anything is written
                uint U = H[pc], W = L[pc]; int op = UpperOp(U), o = op & 0xff; bool sp = op >= 0x100;
                int d = F(U, 21, 15), ft = F(U, 16, 31), fs = F(U, 11, 31);
                string res = null; int resClean = 15; bool fmac = false; string newClip = null;
                if (sp && (o == 0x2f || o == 0x30)) { }
                else if (sp && o >= 0x10 && o <= 0x13)
                {
                    string[] sc = { null, "0.0625f", "0.000244140625f", "0.000030517578125f" };
                    string e = "_mm_cvtepi32_ps(_mm_castps_si128(" + Vf(fs) + "))"; res = o == 0x10 ? e : "_mm_mul_ps(" + e + ", _mm_set1_ps(" + sc[o & 3] + "))";
                }
                else if (sp && o >= 0x14 && o <= 0x17)
                {
                    string[] sc = { null, "16.0f", "4096.0f", "32768.0f" }; string e = Op(Vf(fs), d);
                    res = "vuFtoi(" + (o == 0x14 ? e : "_mm_mul_ps(" + e + ", _mm_set1_ps(" + sc[o & 3] + "))") + ")"; resClean = 0;
                }
                else if (sp && o == 0x1f) newClip = "vuClip(" + Vf(fs) + ", " + Vf(ft) + ")";
                else if (sp && o == 0x1d) res = "vuAbs(" + OpFlushed(Vf(fs), d) + ")";
                else if (o == 0x2e)
                {
                    if ((d & 1) != 0) throw new Exception("OPMULA/OPMSUB with w");
                    string a = Op(Vf(fs), 14), b = Op(Vf(ft), 14); fmac = true;
                    string m = "_mm_mul_ps(_mm_shuffle_ps(" + a + ", " + a + ", 0xC9), _mm_shuffle_ps(" + b + ", " + b + ", 0xD2))";
                    res = sp ? m : "_mm_sub_ps(" + Acc() + ", " + m + ")";
                }
                else
                {
                    string kind; string b; bool mm;
                    if (o < 0x1c) { kind = new[] { "ADD", "SUB", "MADD", "MSUB", "MAX", "MINI", "MUL" }[o >> 2]; mm = kind == "MAX" || kind == "MINI"; b = Bc(mm ? OpFlushed(Vf(ft), Lane(o & 3)) : Op(Vf(ft), Lane(o & 3)), o & 3); }
                    else
                    {
                        string[] names = { "MUL q", "MAX i", "MUL i", "MINI i", "ADD q", "MADD q", "ADD i", "MADD i", "SUB q", "MSUB q", "SUB i", "MSUB i", "ADD", "MADD", "MUL", "MAX", "SUB", "MSUB", "", "MINI" };
                        string[] k = names[o - 0x1c].Split(' '); kind = k[0]; mm = kind == "MAX" || kind == "MINI";
                        if (k.Length == 1) b = mm ? OpFlushed(Vf(ft), d) : Op(Vf(ft), d);
                        else b = "_mm_set1_ps(" + (k[1] == "q" ? Q(t) : I()) + ")";
                    }
                    string a = mm ? OpFlushed(Vf(fs), d) : Op(Vf(fs), d); fmac = !mm;
                    switch (kind)
                    {
                        case "ADD": res = "_mm_add_ps(" + a + ", " + b + ")"; break;
                        case "SUB": res = "_mm_sub_ps(" + a + ", " + b + ")"; break;
                        case "MUL": res = "_mm_mul_ps(" + a + ", " + b + ")"; break;
                        case "MADD": res = "_mm_add_ps(" + Acc() + ", _mm_mul_ps(" + a + ", " + b + "))"; break;
                        case "MSUB": res = "_mm_sub_ps(" + Acc() + ", _mm_mul_ps(" + a + ", " + b + "))"; break;
                        case "MAX": res = "_mm_max_ps(" + a + ", " + b + ")"; break;
                        case "MINI": res = "_mm_min_ps(" + a + ", " + b + ")"; break;
                    }
                }
                string resName = null;
                if (res != null && d != 0) { resName = T("u"); O("const __m128 " + resName + " = " + res + ";"); clean[resName] = resClean; }
                bool toAcc = sp && res != null && !(o >= 0x10 && o <= 0x17) && o != 0x1d;
                string oldUp = u.WReg != 0 && u.WLanes != 15 ? Vf(u.WReg) : null;
                string oldAcc = toAcc && d != 15 && d != 0 ? Acc() : null;
                // lower, still seeing the old registers
                int prevBb = bb; string prevBbName = bbName; bb = 0; bbName = null;
                string lowVal = null; int lowClean = 0; string oldLow = l.WReg != 0 && l.WLanes != 15 ? Vf(l.WReg) : null;
                int viReg = 0; string viVal = null;
                if (!ib && W != 0 && W != 0x8000033cu)
                {
                    int lop = (int)(W >> 25), ld = F(W, 21, 15), vt = F(W, 16, 31), vs = F(W, 11, 31), it = F(W, 16, 15), si = F(W, 11, 15), id = F(W, 6, 15), im = Imm11(W);
                    int im15 = (int)((W & 0x7ff) | ((W >> 10) & 0x7800)); int ff = (int)(W & 0x3f);
                    Func<int, string> bv = r => r != 0 && r == prevBb ? prevBbName : Vi(r);
                    int comp = (ld & 8) != 0 ? 0 : (ld & 4) != 0 ? 1 : (ld & 2) != 0 ? 2 : 3;
                    Func<int, int, string> addr = (r, k) => r == 0 ? ((k * 16) & 0x3ff0).ToString() : k == 0 ? "vuAddr(" + Vi(r) + ")" : "vuAddr(" + Vi(r) + " + (" + k + "))";
                    Action<string, int> store = (a, src) =>
                    {
                        string v = Vf(src); O("if (s.kick) kickAdvance(s, base + " + t + ");");
                        if (ld == 15) O("vuStore(s, " + a + ", " + v + ");"); else if (ld != 0) O("vuStoreMasked<" + Blend(ld) + ">(s, " + a + ", " + v + ");");
                    };
                    Action<string, int> storeInt = (a, src) =>
                    {
                        string v = "_mm_castsi128_ps(_mm_set1_epi32(" + Vi(src) + " & 0xFFFF))"; O("if (s.kick) kickAdvance(s, base + " + t + ");");
                        if (ld == 15) O("vuStore(s, " + a + ", " + v + ");"); else if (ld != 0) O("vuStoreMasked<" + Blend(ld) + ">(s, " + a + ", " + v + ");");
                    };
                    Ev ev;
                    switch (lop)
                    {
                        case 0x00: if (l.WReg != 0) lowVal = "vuLoad(s, " + addr(si, im) + ")"; break;
                        case 0x01: store(addr(it, im), vs); break;
                        case 0x04: viReg = it; viVal = "vuLoadInt(s, " + addr(si, im) + " + " + comp * 4 + ")"; break;
                        case 0x05: storeInt(addr(si, im), it); break;
                        case 0x08: viReg = it; viVal = si == 0 ? "(int16_t)" + im15 : "(int16_t)(" + Vi(si) + " + " + im15 + ")"; break;
                        case 0x09: viReg = it; viVal = "(int16_t)(" + Vi(si) + " - " + im15 + ")"; break;
                        case 0x10: viReg = 1; viVal = "(" + Latest(clip, t, out ev) + " & 0xFFFFFFu) == " + (W & 0xffffff) + "u ? 1 : 0"; break;
                        case 0x12: viReg = 1; viVal = "(" + Latest(clip, t, out ev) + " & " + (W & 0xffffff) + "u) != 0u ? 1 : 0"; break;
                        case 0x13: viReg = 1; viVal = "((" + Latest(clip, t, out ev) + " | " + (W & 0xffffff) + "u) == 0xFFFFFFu) ? 1 : 0"; break;
                        case 0x1c: viReg = it; viVal = "(int32_t)(" + Latest(clip, t, out ev) + " & 0xFFFu)"; break;
                        case 0x1a: viReg = it; viVal = "vuMacAnd(" + Latest(mac, t, out ev) + ", " + Vi(si) + ")"; B.MacUse.Add(ev.Slot); break;
                        case 0x20: branchAt = pc; break;
                        case 0x21: branchAt = pc; viReg = it; viVal = (pc + 2).ToString(); break;
                        case 0x24: branchAt = pc; target = T("t"); O("const uint32_t " + target + " = (uint32_t)" + Vi(si) + " & 0x7FFu;"); break;
                        case 0x25: branchAt = pc; target = T("t"); O("const uint32_t " + target + " = (uint32_t)" + Vi(si) + " & 0x7FFu;"); viReg = it; viVal = (pc + 2).ToString(); break;
                        case 0x28: case 0x29: branchAt = pc; cond = T("t"); O("const bool " + cond + " = " + bv(si) + (lop == 0x28 ? " == " : " != ") + bv(it) + ";"); break;
                        case 0x2c: case 0x2d: case 0x2e: case 0x2f:
                            branchAt = pc; cond = T("t"); O("const bool " + cond + " = " + bv(si) + new[] { " < 0;", " > 0;", " <= 0;", " >= 0;" }[lop - 0x2c]); break;
                        case 0x40:
                            if (ff == 0x30) { viReg = id; viVal = "(int16_t)(" + Vi(si) + " + " + Vi(it) + ")"; }
                            else if (ff == 0x31) { viReg = id; viVal = "(int16_t)(" + Vi(si) + " - " + Vi(it) + ")"; }
                            else if (ff == 0x32) { viReg = it; viVal = "(int16_t)(" + Vi(si) + " + (" + (((int)(W >> 6 & 31) << 27) >> 27) + "))"; }
                            else if (ff == 0x34) { viReg = id; viVal = Vi(si) + " & " + Vi(it); }
                            else if (ff == 0x35) { viReg = id; viVal = Vi(si) + " | " + Vi(it); }
                            else switch (Special(W))
                                {
                                    case 0x30: if (l.WReg != 0) { lowVal = Vf(vs); lowClean = CleanOf(lowVal); } break;
                                    case 0x31: if (l.WReg != 0) { string v = Vf(vs); lowVal = "_mm_shuffle_ps(" + v + ", " + v + ", 0x39)"; lowClean = CleanOf(v) == 15 ? 15 : 0; } break;
                                    case 0x34: if (l.WReg != 0) lowVal = "vuLoad(s, " + addr(si, 0) + ")"; viReg = si; viVal = "(int16_t)(" + Vi(si) + " + 1)"; break;
                                    case 0x35: store(addr(it, 0), vs); viReg = it; viVal = "(int16_t)(" + Vi(it) + " + 1)"; break;
                                    case 0x36: if (l.WReg != 0) lowVal = "vuLoad(s, " + addr(si, -1) + ")"; viReg = si; viVal = "(int16_t)(" + Vi(si) + " - 1)"; break;
                                    case 0x37: store(addr(it, it == 0 ? 0 : -1), vs); viReg = it; viVal = "(int16_t)(" + Vi(it) + " - 1)"; break;
                                    case 0x38: { string a = Scalar(vs, F(W, 21, 3)), b = Scalar(vt, F(W, 23, 3)); Q(t); qp = T("q"); O("const float " + qp + " = vuDiv(" + a + ", " + b + ");"); qReady = t + 7; break; }
                                    case 0x39: { string b = Scalar(vt, F(W, 23, 3)); Q(t); qp = T("q"); O("const float " + qp + " = vuSqrt(" + b + ");"); qReady = t + 7; break; }
                                    case 0x3b: break;
                                    case 0x3c: viReg = it; viVal = "(int16_t)_mm_extract_epi16(_mm_castps_si128(" + Vf(vs) + "), " + F(W, 21, 3) * 2 + ")"; break;
                                    case 0x3d: if (l.WReg != 0) lowVal = "_mm_castsi128_ps(_mm_set1_epi32(" + Vi(si) + "))"; break;
                                    case 0x3e: viReg = it; viVal = "vuLoadInt(s, " + addr(si, 0) + " + " + comp * 4 + ")"; break;
                                    case 0x3f: storeInt(addr(si, 0), it); break;
                                    case 0x64: { string pv = P(t); if (l.WReg != 0) { lowVal = "_mm_set1_ps(" + pv + ")"; lowClean = 15; } break; }
                                    case 0x68: viReg = it; viVal = "(int32_t)(s.top & 0x3FFu)"; break;
                                    case 0x69: viReg = it; viVal = "(int32_t)(s.itop & 0x3FFu)"; break;
                                    case 0x6c: O("kickStart(s, (uint32_t)" + Vi(si) + " & 0xFFFFu, base + " + t + ");"); break;
                                    case 0x7a: { string a = Scalar(vs, F(W, 21, 3)); if (pp != null) { p = pp; pp = null; } else P(t); pp = T("p"); O("const float " + pp + " = vuRcp(" + a + ");"); pReady = t + 12; pres = t + 11; break; }
                                    case 0x7b: break;
                                    default: throw new Exception("lower");
                                }
                            break;
                        default: throw new Exception("lower");
                    }
                }
                // write back
                bool lowWrites = l.WReg != 0 && l.WReg != u.WReg;
                if (lowWrites)
                {
                    if (l.WLanes == 15 && clean.ContainsKey(lowVal)) { vf[l.WReg] = lowVal; vfDirty[l.WReg] = true; }
                    else SetVf(l.WReg, lowVal, l.WLanes, lowClean, oldLow);
                    for (int c = 0; c < 4; c++) if ((l.WLanes & Lane(c)) != 0) vfr[l.WReg * 4 + c] = t + l.WLat;
                }
                if (u.WReg != 0)
                {
                    if (u.WLanes == 15) { vf[u.WReg] = resName; vfDirty[u.WReg] = true; } else SetVf(u.WReg, resName, u.WLanes, resClean, oldUp);
                    for (int c = 0; c < 4; c++) if ((u.WLanes & Lane(c)) != 0) vfr[u.WReg * 4 + c] = t + 4;
                }
                if (toAcc && d != 0)
                {
                    if (d == 15) acc = resName; else { string n = T("a"); O("const __m128 " + n + " = _mm_blend_ps(" + oldAcc + ", " + resName + ", " + Blend(d) + ");"); acc = n; }
                    accDirty = true;
                }
                if (fmac && d != 0)
                {
                    int def = 100 + macDefs++; string n = "mac" + def; O("const uint32_t " + n + " = vuMac<" + Blend(d) + ">(" + resName + ");", def);
                    mac.Add(new Ev { Ready = t + 4, Name = n, Slot = def });
                }
                if (newClip != null)
                {
                    if (clipWork == null) { clipWork = "w0"; O("const uint32_t w0 = s.clipw;"); }
                    string n = T("w"); O("const uint32_t " + n + " = ((" + clipWork + " << 6) | " + newClip + ") & 0xFFFFFFu;"); clipWork = n; clipDirty = true;
                    clip.Add(new Ev { Ready = t + 4, Name = n });
                }
                if (viReg != 0 && viVal != null)
                {
                    if (l.Delays) { bb = viReg; bbName = Vi(viReg); }
                    SetVi(viReg, viVal); vir[viReg] = t + l.ViLat;
                }
                if (ib) { uint bits = W; uint ex = bits & 0x7f800000u; if (ex == 0) bits &= 0x80000000u; else if (ex == 0x7f800000u) bits = (bits & 0x80000000u) | 0x7f7fffffu; iReg = "vuBits(0x" + bits.ToString("x") + "u)"; iDirty = true; }
                t++;
                bool wasSlot = branchAt >= 0 && branchAt != pc;
                if (ending) { pc++; Leave(pc, t, vfr, vir, pres, 0, null, null, null, -1, true, false); return; }
                if (EBit(pc)) { if (l.Branch || wasSlot) throw new Exception("E bit on a branch"); ending = true; }
                pc++;
                if (wasSlot) { Leave(pc, t, vfr, vir, pres, bb, bbName, cond, target, branchAt, false, false); return; }
            }
        }

        void Leave(int pc, int t, int[] vfr, int[] vir, int pres, int bb, string bbName, string cond, string target, int branchAt, bool end, bool kick)
        {
            for (int r = 1; r < 32; r++) if (vfDirty[r]) O("s.vf[" + r + "] = " + vf[r] + ";");
            for (int r = 1; r < 16; r++) if (viDirty[r]) O("s.vi[" + r + "] = " + vi[r] + ";");
            if (accDirty) O("s.acc = " + acc + ";");
            if (iDirty) O("s.i = " + iReg + ";");
            if (clipDirty) O("s.clipw = " + clipWork + ";");
            var st = new State { Pc = pc, PRes = pres - t };
            for (int i = 0; i < 128; i++) st.Vf[i] = Math.Max(0, vfr[i] - t);
            for (int i = 0; i < 16; i++) st.Vi[i] = Math.Max(0, vir[i] - t);
            // Q and P: both the visible and the pending value are always left in memory
            if (qp != null && qReady <= t) { q = qp; qp = null; }
            if (pp != null && pReady <= t) { p = pp; pp = null; }
            if (q != null && q != "q0") O("s.q = " + q + ";");
            if (p != null && p != "p0") O("s.p = " + p + ";");
            if (qp != null) { if (qp != "s.qp") O("s.qp = " + qp + ";"); st.Q = qReady - t; }
            if (pp != null) { if (pp != "s.pp") O("s.pp = " + pp + ";"); st.P = pReady - t; }
            Spill(clip, t, "s.clip", "s.clipq", st.Clip, false);
            Spill(mac, t, "s.mac", "s.macq", st.Mac, true);
            if (bb != 0 && bbName != null && bbName != "s.bb") O("s.bb = " + bbName + ";");
            st.Bb = bb;
            if (end)
            {
                if (qp != null) O("s.q = s.qp;"); if (pp != null) O("s.p = s.pp;");
                if (st.Clip.Count > 0) O("s.clip = s.clipq[" + (st.Clip.Count - 1) + "];");
                if (st.Mac.Count > 0) O("s.mac = s.macq[" + (st.Mac.Count - 1) + "];");
                O("s.cyc = base + " + t + "; s.pc = " + pc * 8 + "; s.ended = true; return {nullptr};"); B.Ends = true; return;
            }
            if (kick)
            {
                O("const uint32_t stall = kickWait(s, base + " + t + "); s.cyc = base + " + t + " + stall;");
                int max = 0; foreach (int x in st.Vf.Concat(st.Vi).Concat(st.Mac).Concat(st.Clip)) max = Math.Max(max, x);
                max = Math.Max(max, Math.Max(st.Q, Math.Max(st.P, st.PRes)));
                var by = new List<string>();
                for (int n = 0; n <= max; n++)
                {
                    var c = st.Clone(); c.Kick = true; c.Q -= n; c.P -= n; c.PRes -= n;
                    for (int i = 0; i < 128; i++) c.Vf[i] -= n; for (int i = 0; i < 16; i++) c.Vi[i] -= n;
                    by.Add(Go(c, n, st));
                }
                if (by.Distinct().Count() == 1) { O(by[0]); return; }
                O("switch (stall)"); O("{");
                for (int n = 0; n < max; n++) O("case " + n + ": " + by[n]);
                O("default: " + by[max]); O("}"); return;
            }
            O("s.cyc = base + " + t + ";");
            if (branchAt < 0) { O(Go(st, 0, st)); return; }
            if (target != null)
            {
                O("switch (" + target + ")"); O("{");
                foreach (int tp in JrTargets[branchAt]) { var c = st.Clone(); c.Pc = tp; O("case " + tp + ": " + Go(c, 0, st)); }
                O("}");
                // unknown target: settle what is pending and let the interpreter go on
                if (st.Q > 0) O("s.q = s.qp;"); if (st.P > 0) O("s.p = s.pp;");
                if (st.Clip.Count > 0) O("s.clip = s.clipq[" + (st.Clip.Count - 1) + "];"); if (st.Mac.Count > 0) O("s.mac = s.macq[" + (st.Mac.Count - 1) + "];");
                O("s.pc = " + target + " * 8u; return {nullptr};"); return;
            }
            var tk = st.Clone(); tk.Pc = (branchAt + 1 + Imm11(L[branchAt])) & 0x7ff;
            string g = Go(tk, 0, st);
            if (cond == null) { O(g); return; }
            O("if (" + cond + ")"); O("{ " + g + " }"); O(Go(st.Clone(), 0, st));
        }

        // Settles what the successor cannot notice and what became visible during `n` stalled cycles.
        string Go(State c, int n, State full)
        {
            string pre = "";
            c.Mac = full.Mac.Select(x => x - n).ToList(); c.Clip = full.Clip.Select(x => x - n).ToList();
            var before = c.Clone(); Normalise(c);
            if (full.Q > 0 && c.Q <= 0) pre += "s.q = s.qp; ";
            if (full.P > 0 && c.P <= 0) pre += "s.p = s.pp; ";
            pre += Shift(c.Clip, full.Clip.Count, before.Clip, "s.clip", "s.clipq");
            var map = MacShift(c.Mac, full.Mac.Count, before.Mac);
            pre += map.Item1;
            Block b = Get(c); B.Succ.Add(b); macMaps.Add(Tuple.Create(b, map.Item2));
            return pre + "return {&b" + b.Id + "};";
        }
        public List<Tuple<Block, List<int>>> macMaps = new List<Tuple<Block, List<int>>>(); // successor slot -> slot of this block's exit
        static string Shift(List<int> now, int had, List<int> rem, string com, string arr)
        {
            // `now` is either empty (all settled) or still holds entries that ran out during the stall
            int gone = now.Count == 0 ? had : rem.Count(x => x <= 0); if (gone == 0) return "";
            string r = com + " = " + arr + "[" + (gone - 1) + "]; ";
            now.RemoveAll(x => x <= 0);
            for (int i = 0; i < now.Count; i++) r += arr + "[" + i + "] = " + arr + "[" + (i + gone) + "]; ";
            return r;
        }
        static Tuple<string, List<int>> MacShift(List<int> now, int had, List<int> rem)
        {
            int gone = now.Count == 0 ? had : rem.Count(x => x <= 0); string s = Shift(now, had, rem, "s.mac", "s.macq");
            var m = new List<int> { gone }; for (int i = 0; i < now.Count; i++) m.Add(gone + 1 + i);
            return Tuple.Create(s, m);
        }
        void Spill(List<Ev> l, int t, string com, string arr, List<int> rem, bool isMac)
        {
            var done = l.Where(e => e.Ready <= t).Last(); var pend = l.Where(e => e.Ready > t).ToList();
            if (done.Name != com) O(com + " = " + done.Name + ";", isMac ? 1000 : -1);
            if (isMac) B.MacOut.Add(done.Slot);
            for (int i = 0; i < pend.Count; i++)
            {
                rem.Add(pend[i].Ready - t); string dst = arr + "[" + i + "]";
                if (pend[i].Name != dst) O(dst + " = " + pend[i].Name + ";", isMac ? 1001 + i : -1);
                if (isMac) B.MacOut.Add(pend[i].Slot);
            }
        }
    }

    public static string Generate(string binFile, int pairs, string outDir, int[] jrRangeFrom, int[] extraEntries, int files)
    {
        byte[] code = File.ReadAllBytes(binFile); N = pairs; L = new uint[N]; H = new uint[N];
        for (int i = 0; i < N; i++) { L[i] = BitConverter.ToUInt32(code, i * 8); H[i] = BitConverter.ToUInt32(code, i * 8 + 4); }
        Up = new Usage[N]; Lo = new Usage[N];
        for (int i = 0; i < N; i++) { Up[i] = DecodeUpper(H[i]); Lo[i] = IBit(i) ? new Usage() : DecodeLower(L[i]); if ((H[i] & 0x18000000u) != 0) throw new Exception("D/T bit"); }
        // links written by BAL/JALR, and constants loaded shortly before an indirect jump
        var links = new List<int>(); for (int i = 0; i < N; i++) if (!IBit(i) && ((L[i] >> 25) == 0x21 || (L[i] >> 25) == 0x25)) links.Add(i + 2);
        for (int i = 0; i < N; i++)
        {
            if (IBit(i) || ((L[i] >> 25) != 0x24 && (L[i] >> 25) != 0x25)) continue;
            int reg = F(L[i], 11, 15); var tg = new List<int>(); int from = Math.Max(0, i - jrRangeFrom[0]);
            for (int k = from; k < i; k++) if (!IBit(k) && (L[k] >> 25) == 8 && F(L[k], 16, 15) == reg && F(L[k], 11, 15) == 0) tg.Add((int)((L[k] & 0x7ff) | ((L[k] >> 10) & 0x7800)));
            if (tg.Count == 0) tg.AddRange(links);
            JrTargets[i] = tg.Where(x => x < N).Distinct().ToList();
        }
        var entries = new SortedDictionary<int, Block>();
        Action<int> seed = pc => { if (pc < N && !entries.ContainsKey(pc)) { var st = new State { Pc = pc }; entries[pc] = Get(st); } };
        seed(0); foreach (int e in extraEntries) seed(e / 8);
        for (int i = 0; i < N; i++) if (EBit(i)) seed(i + 2);
        var emits = new Dictionary<Block, Emit>(); var log = new StringBuilder();
        while (Work.Count > 0) { var b = Work.Dequeue(); var e = new Emit { B = b }; e.Run(); emits[b] = e; }
        // liveness of MAC values
        bool change = true; bool endLive = false;
        while (change)
        {
            change = false;
            foreach (var b in Blocks)
            {
                var need = new HashSet<int>(b.MacUse); if (b.Ends && endLive) foreach (int x in b.MacOut) need.Add(x);
                foreach (var m in emits[b].macMaps) for (int i = 0; i < m.Item2.Count; i++) if (m.Item1.LiveIn.Contains(i)) need.Add(b.MacOut[m.Item2[i]]);
                if (need.Count != b.Need.Count) { b.Need = need; change = true; foreach (int x in need) if (x < 100) b.LiveIn.Add(x); }
            }
            if (!endLive && entries.Values.Any(b => b.LiveIn.Contains(0))) { endLive = true; change = true; }
        }
        ulong hash = 14695981039346656037UL; for (int i = 0; i < N * 8; i++) hash = (hash ^ code[i]) * 1099511628211UL;
        Directory.CreateDirectory(outDir); int per = (Blocks.Count + files - 1) / files, macs = 0;
        for (int f = 0; f < files; f++)
        {
            var o = new StringBuilder(); o.Append("// Generated by tools/vu1gen from the game's VU1 program. Do not edit.\n#include \"runtime/ps2_vu1_native_ops.h\"\nusing namespace ps2vu1;\nnamespace ps2vu1gen\n{\n");
            var mine = Blocks.Skip(f * per).Take(per).ToList();
            foreach (var b in mine.SelectMany(x => x.Succ).Concat(f == 0 ? entries.Values : Enumerable.Empty<Block>()).Distinct()) o.Append("Blk b" + b.Id + "(Ctx &);\n");
            foreach (var b in mine)
            {
                o.Append("\n// " + b.S.Key() + "\nBlk b" + b.Id + "(Ctx &s)\n{\nconst uint64_t base = s.cyc;\n(void)base;\n");
                foreach (var l in b.Lines)
                {
                    if (l.MacDef >= 1000) { if (!b.Need.Contains(b.MacOut[l.MacDef - 1000])) continue; }
                    else if (l.MacDef >= 0) { if (!b.Need.Contains(l.MacDef)) continue; macs++; }
                    o.Append(l.Text).Append('\n');
                }
                o.Append("}\n");
            }
            if (f == 0)
            {
                o.Append("\nstatic Fn entry(uint32_t pc)\n{\nswitch (pc)\n{\n"); foreach (var e in entries) o.Append("case 0x" + (e.Key * 8).ToString("x") + ": return &b" + e.Value.Id + ";\n");
                o.Append("}\nreturn nullptr;\n}\nstatic const Program program{" + N * 8 + "u, 0x" + hash.ToString("x") + "ull, &entry};\nstatic const bool registered = registerProgram(program);\n");
            }
            o.Append("}\n"); File.WriteAllText(Path.Combine(outDir, "vu1_" + f.ToString("00") + ".cpp"), o.ToString());
        }
        log.Append("blocks " + Blocks.Count + ", entries " + entries.Count + ", pairs emitted " + Blocks.Sum(b => b.Lines.Count(l => l.Text.StartsWith("//"))) + ", MAC values computed " + macs + ", end keeps MAC " + endLive);
        foreach (var j in JrTargets) log.Append("\njump " + (j.Key * 8).ToString("x") + " -> " + string.Join(" ", j.Value.Select(x => (x * 8).ToString("x"))));
        return log.ToString();
    }
}
