// RA3 1.12 High FPS (60 / 120 fps) - installer and launcher for the retail 1.12 engine (Data\ra3_1.12.game).
// Copyright (C) 2026 Richard Jin. Licensed under the GNU GPL v3 or later (see LICENSE.txt).
//
// Based on "RA3 High FPS" (Steam 1.13), Copyright (C) 2026 lemiqx, GPL-3.0 (see NOTICE.txt).
// Changes by Richard Jin: port of every patch site to 1.12, in-memory launcher, on-disk installer / uninstaller
// with backup and 4 GB flag, collision-safe vehicle sway table, 60 / 120 fps menu, camera upgrade (wider zoom range,
// far plane that follows it, middle-drag pitch).
//
//   RA3-HighFPS-Installer.exe       (no arguments) menu: install 60 / 120 fps (with or without the camera upgrade)
//                                    or restore the original file. UI follows the Windows language; "-lang en|zh" overrides.
//   RA3Fps112.exe -install 60|120 [-nocam] [-game <folder>]   /   -uninstall [-game <folder>]
//   RA3Fps112.exe -fps 60  [-game "C:\Files\Red Alert 3"] [any RA3.exe arguments...]   patch in memory only
//   RA3Fps112.exe -fps 120 -verify <path to ra3_1.12.game>      check every site offline, run nothing
//   RA3Fps112.exe -fps 120 -dump <ra3_1.12.game> <out dir>       write the patched image for review
//
// Build: csc /platform:x86 /optimize /out:RA3Fps112.exe RA3Fps112.cs
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Reflection;

[assembly: AssemblyTitle("RA3 1.12 High FPS (60/120 fps)")]
[assembly: AssemblyProduct("RA3 1.12 High FPS")]
[assembly: AssemblyCompany("Richard Jin")]
[assembly: AssemblyCopyright("Copyright (C) 2026 Richard Jin. GPL-3.0")]
[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]

class Asm {
	public readonly uint Base;
	readonly List<byte> buf = new List<byte>();
	readonly Dictionary<string, int> labels = new Dictionary<string, int>();
	readonly List<object[]> rel8 = new List<object[]>(), abs32 = new List<object[]>(), rel32 = new List<object[]>();
	public Asm(uint b) { Base = b; }
	public int Size { get { return buf.Count; } }
	public void B(params int[] bytes) { foreach (int x in bytes) buf.Add((byte)x); }
	public void Raw(byte[] b, int from, int to) { for (int i = from; i < to; i++) buf.Add(b[i]); }
	public void D32(long v) { B((int)v, (int)(v >> 8), (int)(v >> 16), (int)(v >> 24)); }
	public void F32(float f) { D32(BitConverter.ToUInt32(BitConverter.GetBytes(f), 0)); }
	public void Label(string n) { if (labels.ContainsKey(n)) throw new Exception("duplicate label " + n); labels[n] = buf.Count; }
	public void Align(int n, int pad) { while (buf.Count % n != 0) buf.Add((byte)pad); }
	public void J8(int op, string t) { B(op, 0); rel8.Add(new object[] { buf.Count - 1, t }); }
	public void A(string t) { A(t, 0); }
	public void A(string t, int add) { abs32.Add(new object[] { buf.Count, t, add }); D32(0); }
	public void CallL(string t) { B(0xE8); rel32.Add(new object[] { buf.Count, t }); D32(0); }
	public void JmpL(string t) { B(0xE9); rel32.Add(new object[] { buf.Count, t }); D32(0); }
	public void JccL(int cc, string t) { B(0x0F, cc); rel32.Add(new object[] { buf.Count, t }); D32(0); }
	public void Call(uint target) { B(0xE8); D32((long)target - (Base + buf.Count + 4)); }
	public void Jmp(uint target) { B(0xE9); D32((long)target - (Base + buf.Count + 4)); }
	public void Jcc(int cc, uint target) { B(0x0F, cc); D32((long)target - (Base + buf.Count + 4)); }
	public uint Addr(string l) { int o; if (!labels.TryGetValue(l, out o)) throw new Exception("unknown label " + l); return (uint)(Base + o); }
	public byte[] Finish() {
		byte[] o = buf.ToArray();
		foreach (var f in rel8) { int pos = (int)f[0]; int rel = labels[(string)f[1]] - (pos + 1); if (rel < -128 || rel > 127) throw new Exception("short jump out of range: " + f[1]); o[pos] = (byte)rel; }
		foreach (var f in abs32) Put32(o, (int)f[0], Addr((string)f[1]) + (uint)(int)f[2]);
		foreach (var f in rel32) { int pos = (int)f[0]; Put32(o, pos, (uint)(labels[(string)f[1]] - (pos + 4))); }
		return o;
	}
	public static void Put32(byte[] o, int p, uint v) { o[p] = (byte)v; o[p + 1] = (byte)(v >> 8); o[p + 2] = (byte)(v >> 16); o[p + 3] = (byte)(v >> 24); }
}

class Patch {
	public string What, Kind; public uint Va; public byte[] Expect, Bytes;
	public Patch(string what, string kind, uint va, byte[] expect, byte[] bytes) { What = what; Kind = kind; Va = va; Expect = expect; Bytes = bytes; }
}

delegate byte[] Reader(uint va, int n);

static class Mod {
	// ---- Engine addresses, retail 1.12 (Data\ra3_1.12.game, timestamp 0x4A53BB67, image base 0x400000).
	const uint CLIENT = 0xCDB750;   // TheGameClient (+C4: client frames advancing; vt+74: frame number)
	const uint ENGINE = 0xCE2F8C;   // TheGameEngine: +58 sub-frame, +5C frames per tick, +60 interpolation, +6C tick start (ours)
	const uint LOGIC = 0xCD8CE4;    // TheGameLogic: +50 frame
	const uint FFG = 0xCE2FA8;      // global data: +50 replay fast forward
	const uint TIME = 0x9CE410;     // timeGetTime thunk
	const uint VALLOC = 0xBC7110;   // import: VirtualAlloc
	const uint ONE = 0xBE6200;      // 1.0f
	const uint C30 = 0xBE66FC;      // 30.0f
	const uint K1000 = 0xBE6794;    // 1000.0f
	const uint ROTC = 0xBE6670;     // 0.1f: held-key camera rotation per 1/30 s
	const uint SEC30 = 0xBE99B8;    // 1/30 s (0.0333f)
	const uint CAP = 0xCAF9D4;      // render fps (30)
	const uint CAPF = 0xCDBC50;     // (float) render fps, built at startup
	const uint MSPF_F = 0xCDBC54;   // ms per drawn frame (float), built at startup
	const uint FPMS = 0xCDBC5C;     // frames per ms (0.03): stays
	const uint SPLF = 0xCDBC94;     // seconds per logic frame
	const uint PFXSEC = 0xCDBD34;   // particle texture scroll: seconds per drawn frame
	const uint SYNCT = 0xCE1388;    // W3D sync time (ms)
	const uint MSPF_I = 0xCE176C;   // (int) ms per drawn frame
	const uint START = 0x602851, END = 0x60294F, HOOK = 0x6027ED;   // engine update: sub-frame code, render call
	const uint BND = 0x5FFAD0;      // "first drawn frame of a tick" predicate
	const uint VIEW_IN = 0x51C9B0, VIEW_OUT = 0x51C9E0;
	const uint GLIDE = 0xC0B520, GLIDE_MIN = 0xBE63B0, GLIDE_NEG = 0xBEC76C;
	const uint F_PART = 0x6D1D30, F_PULSE = 0x532AC0, F_TINT = 0x529500, F_STREAM = 0x8FE130, F_SWAY = 0x532CA0;
	const uint F_SCROLL = 0x5EC230, SCROLL_SLOT = 0xC0B338;
	const uint SHAKE_CALL = 0x5EBC65, SHAKE_BACK = 0x5EBC0A;
	// Camera: tactical view, its zoom-limit controller vtable (slot 0 = min height, slot 1 = max height),
	// the camera rebuild (ECX = view), the far plane constant 1800 and the imports the pitch code uses.
	const uint VIEWP = 0xCDB7B4, CAMCTL_VT = 0xC0A1F8, CAM_MIN_GET = 0x6D5B90, CAM_MAX_GET = 0xA2DD40;
	const uint F_CAMUPD = 0x5EB2F0, FAR1800 = 0xC0B50C;
	const uint IMP_GMH = 0xBC71F8, IMP_GPA = 0xBC7154, IMP_GCPID = 0xBC7250, IMP_GAKS = 0xBC75D8, IMP_GFW = 0xBC7610;
	public static float CamMinK = 0.5f, CamMaxK = 2.0f;        // zoom range: min height x0.5, max height x2
	public static float CamStartHeight = 260f;                  // starting height (capped by the game's / mod's own max)
	public static float CamFar = 1800f * 2.0f * 1.6f;           // far plane (stock 1800)
	public static float CamPitchPerPixel = 0.003f;              // radians per pixel of vertical middle-drag
	public static float CamPitchMin = -0.75f, CamPitchMax = 0.6f;

	static byte[] Hex(string s) { var p = s.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); var r = new byte[p.Length]; for (int i = 0; i < p.Length; i++) r[i] = Convert.ToByte(p[i], 16); return r; }
	static byte[] Le32(uint v) { return BitConverter.GetBytes(v); }
	static byte[] Redirect(int op, uint target, uint site, int len, params int[] prefix) {
		var b = new byte[len]; for (int i = 0; i < len; i++) b[i] = 0x90;
		for (int i = 0; i < prefix.Length; i++) b[i] = (byte)prefix[i];
		int at = prefix.Length; b[at] = (byte)op;
		Array.Copy(Le32((uint)((long)target - (site + at + 5))), 0, b, at + 1, 4);
		return b;
	}
	static string CallHex(int op, uint site, uint target) { var b = new byte[5]; b[0] = (byte)op; Array.Copy(Le32((uint)((long)target - (site + 5))), 0, b, 1, 4); var sb = new StringBuilder(); foreach (var x in b) sb.Append(x.ToString("X2")).Append(' '); return sb.ToString(); }
	static float F(Reader rd, uint va) { return BitConverter.ToSingle(rd(va, 4), 0); }

	static List<Patch> P;
	// Feature groups that can be left out for testing (-skip sway,turret,interp).
	public static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	static bool On(string g) { return !Skip.Contains(g); }
	static void Code(string what, uint va, string expect, byte[] bytes) { P.Add(new Patch(what, "CODE", va, Hex(expect), bytes)); }
	static void Operand(string what, uint va, uint oldV, uint newV) { P.Add(new Patch(what, "OPERAND", va, Le32(oldV), Le32(newV))); }

	public static List<Patch> Build(int fps, uint BASE, Reader rd, out byte[] section) {
		if (fps < 30 || fps > 240) throw new Exception("fps out of range: " + fps);
		P = new List<Patch>();

		// Held-key zoom: z = m*z -/+ c every 1/30 s -> the same per second at fps steps.
		byte[] zin = rd(VIEW_IN, 43), zout = rd(VIEW_OUT, 43);
		double k = 30.0 / fps;
		double[] zm = new double[2], zc = new double[2];
		byte[][] zf = { zin, zout };
		for (int i = 0; i < 2; i++) {
			if (zf[i][0] != 0x56 || zf[i][14] != 0xD8 || zf[i][15] != 0x0D || zf[i][27] != 0xD8 || zf[i][42] != 0xC3) throw new Exception("zoom function " + i + " is not the expected code");
			double m = F(rd, BitConverter.ToUInt32(zf[i], 16)), cc = F(rd, BitConverter.ToUInt32(zf[i], 29));
			if (Math.Abs(m - (i == 0 ? 0.96 : 1.05)) > 1e-4 || cc != 1.0) throw new Exception("zoom constants differ");
			zm[i] = Math.Pow(m, k); zc[i] = cc * (1 - zm[i]) / (1 - m);
		}
		double glide = F(rd, GLIDE), glideMin = F(rd, GLIDE_MIN);
		if (Math.Abs(glide - 0.08) > 1e-4 || Math.Abs(glideMin - 0.01) > 1e-5 || Math.Abs(F(rd, GLIDE_NEG) + 0.01) > 1e-5) throw new Exception("zoom glide constants differ");
		if (F(rd, C30) != 30f || F(rd, K1000) != 1000f || F(rd, ONE) != 1f || Math.Abs(F(rd, ROTC) - 0.1) > 1e-6 || Math.Abs(F(rd, SEC30) - 1 / 30.0) > 1e-6) throw new Exception("constants differ");

		var c = new Asm(BASE);
		c.Label("D_BND"); c.D32(0);
		c.Label("STEP30"); c.D32(0);
		c.Label("NOW30"); c.D32(0);
		c.Label("NOW30C"); c.D32(0);
		c.Label("CLK"); c.D32(0);
		c.Label("CK_LAST"); c.D32(0);
		c.Label("FRAC30"); c.F32(0f);
		c.Label("DTSEC"); c.F32(1f / fps);
		c.Label("DTMS"); c.F32(1000f / fps);
		c.Label("KSCROLL"); c.F32(30f / fps);
		c.Label("ROTK"); c.F32(0.1f * 30f / fps);
		c.Label("RATIOF"); c.F32(fps / 15f);
		c.Label("SY_LAST"); c.D32(0);
		c.Label("LACC"); c.F32(0f);
		c.Label("LTMP"); c.D32(0);
		c.Label("SCRT"); c.D32(0); c.D32(0);
		c.Label("SW_TAB"); c.D32(0);
		c.Label("T_FRAME"); c.D32(0xFFFFFFFF);
		c.Label("T_INONE"); c.D32(0);
		c.Label("T_SHIFT"); c.D32(0);
		c.Label("T_TIME"); c.D32(0);
		c.Label("FPSC"); c.D32(fps);
		c.Label("MSDIV"); c.D32((uint)(1000 / (int)Math.Round(1000.0 / fps)));
		c.Label("C66"); c.F32(66f);
		c.Label("C003"); c.F32(0.03f);
		c.Label("C001"); c.F32(0.01f);
		c.Label("C0001"); c.F32(0.001f);
		c.Label("C1E9"); c.F32(1e9f);
		c.Label("CTICKS"); c.F32(1000f / 66f);
		c.Label("ALMOST"); c.F32(0.9999f);
		c.Label("FINE"); c.F32(0.24f);
		c.Label("ZIN_M"); c.F32((float)zm[0]);
		c.Label("ZIN_C"); c.F32((float)zc[0]);
		c.Label("ZOUT_M"); c.F32((float)zm[1]);
		c.Label("ZOUT_C"); c.F32((float)zc[1]);
		c.Label("ZSM"); c.F32((float)(1 - Math.Pow(1 - glide, k)));
		c.Label("ZMINP"); c.F32((float)(glideMin * k));
		c.Label("ZMINN"); c.F32((float)(-glideMin * k));
		// Camera: wider zoom range, far plane, middle-drag pitch.
		c.Label("ZMINK"); c.F32(CamMinK);
		c.Label("ZMAXK"); c.F32(CamMaxK);
		c.Label("DEFH"); c.F32(CamStartHeight);
		c.Label("FARC"); c.F32(CamFar);
		c.Label("PK"); c.F32(CamPitchPerPixel);
		c.Label("PMIN"); c.F32(CamPitchMin);
		c.Label("PMAX"); c.F32(CamPitchMax);
		c.Label("M_DOWN"); c.D32(0);
		c.Label("M_Y"); c.D32(0);
		c.Label("M_PID"); c.D32(0);
		c.Label("M_PT"); c.D32(0); c.D32(0);
		c.Label("P_GCP"); c.D32(0);
		c.Label("P_GWTP"); c.D32(0);
		c.Label("S_USER32"); foreach (char ch in "user32.dll\0") c.B(ch);
		c.Label("S_GCP"); foreach (char ch in "GetCursorPos\0") c.B(ch);
		c.Label("S_GWTP"); foreach (char ch in "GetWindowThreadProcessId\0") c.B(ch);
		c.Align(16, 0);
		c.Label("CODE");

		// ---- Before every render call (ESI = engine): interpolation and the per-frame clocks.
		c.Label("ALPHA_HOOK");
		if (On("cam")) c.CallL("CAMP");
		c.Call(TIME);
		c.B(0x50);
		c.B(0x2B, 0x46, 0x6C);
		c.B(0xF3, 0x0F, 0x2A, 0xC0);
		c.B(0xF3, 0x0F, 0x58, 0x05); c.D32(MSPF_F);
		c.B(0xF3, 0x0F, 0x5E, 0x05); c.A("C66");
		c.B(0x0F, 0x57, 0xC9);
		c.B(0xF3, 0x0F, 0x5F, 0xC1);
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.D32(ONE);
		c.B(0xF3, 0x0F, 0x11, 0x46, 0x60);
		c.B(0x58);
		c.B(0x8B, 0xC8);
		c.B(0x2B, 0x0D); c.A("CK_LAST");
		c.B(0xA3); c.A("CK_LAST");
		c.B(0x85, 0xC9);
		c.J8(0x7D, "H_POS");
		c.B(0x33, 0xC9);
		c.Label("H_POS");
		c.B(0x8B, 0xD1);
		c.B(0x83, 0xFA, 0x21);
		c.J8(0x7E, "H_UIMAX");
		c.B(0xBA, 0x21, 0, 0, 0);
		c.Label("H_UIMAX");
		c.B(0x85, 0xD2);
		c.J8(0x75, "H_UIMIN");
		c.B(0x42);
		c.Label("H_UIMIN");
		c.B(0xF3, 0x0F, 0x2A, 0xC2);
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("DTMS");
		c.B(0x83, 0xF9, 0x64);
		c.J8(0x7E, "H_MAX");
		c.B(0xB9, 100, 0, 0, 0);
		c.Label("H_MAX");
		c.B(0xF3, 0x0F, 0x2A, 0xC1);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("C003");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("KSCROLL");
		c.B(0xF3, 0x0F, 0x59, 0x05); c.D32(ROTC);
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("ROTK");
		c.B(0xC6, 0x05); c.A("STEP30"); c.B(0);
		c.B(0x8B, 0x15); c.D32(CLIENT);
		c.B(0x80, 0xBA, 0xC4, 0, 0, 0, 0);
		c.J8(0x75, "H_RUN");
		c.B(0x33, 0xC9);
		c.Label("H_RUN");
		c.B(0xF3, 0x0F, 0x2A, 0xC1);
		c.B(0x0F, 0x28, 0xC8);
		c.B(0xF3, 0x0F, 0x59, 0x0D); c.A("C0001");
		c.B(0xF3, 0x0F, 0x11, 0x0D); c.A("DTSEC");
		c.B(0xF3, 0x0F, 0x10, 0x0D); c.A("C1E9");
		c.B(0x85, 0xC9);
		c.J8(0x74, "H_RATIO");
		c.B(0xF3, 0x0F, 0x10, 0x0D); c.A("C66");
		c.B(0xF3, 0x0F, 0x5E, 0xC8);
		c.Label("H_RATIO");
		c.B(0xF3, 0x0F, 0x11, 0x0D); c.A("RATIOF");
		c.B(0x03, 0x0D); c.A("CLK");
		c.B(0x89, 0x0D); c.A("CLK");
		c.B(0x8B, 0xC1);
		c.B(0xBA, 3, 0, 0, 0);
		c.B(0xF7, 0xE2);
		c.B(0xB9, 100, 0, 0, 0);
		c.B(0xF7, 0xF1);
		c.B(0x3B, 0x05); c.A("NOW30");
		c.B(0x0F, 0x95, 0x05); c.A("STEP30");
		c.B(0xA3); c.A("NOW30");
		c.B(0xF3, 0x0F, 0x2A, 0xC2);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("C001");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("FRAC30");
		c.B(0x85, 0xD2);
		c.J8(0x74, "H_CEIL");
		c.B(0x40);
		c.Label("H_CEIL");
		c.B(0xA3); c.A("NOW30C");
		c.B(0x8B, 0x06);
		c.B(0x8B, 0x90, 0x94, 0, 0, 0);
		c.B(0xC3);

		// ---- Camera zoom limits: the controller's min / max getters (vtable slots 0 and 1) scaled.
		c.Align(16, 0xCC);
		c.Label("ZMINW");
		c.B(0xD9, 0x41, 0x04);                      // fld [ecx+4]
		c.B(0xD8, 0x0D); c.A("ZMINK");              // fmul [ZMINK]
		c.B(0xC3);
		c.Align(16, 0xCC);
		c.Label("ZMAXW");
		c.B(0xD9, 0x41, 0x08);                      // fld [ecx+8]
		c.B(0xD8, 0x0D); c.A("ZMAXK");              // fmul [ZMAXK]
		c.B(0xC3);
		// Starting height (ECX = controller): clamp(DEFH, scaled min, the game's own max) in ST0.
		c.Align(16, 0xCC);
		c.Label("DEFZ");
		c.B(0xF3, 0x0F, 0x10, 0x05); c.A("DEFH");   // movss xmm0,[DEFH]
		c.B(0xF3, 0x0F, 0x5D, 0x41, 0x08);          // minss xmm0,[ecx+8]   (unscaled max)
		c.B(0xF3, 0x0F, 0x10, 0x49, 0x04);          // movss xmm1,[ecx+4]
		c.B(0xF3, 0x0F, 0x59, 0x0D); c.A("ZMINK");  // mulss xmm1,[ZMINK]   (scaled min)
		c.B(0xF3, 0x0F, 0x5F, 0xC1);                // maxss xmm0,xmm1
		c.B(0x50);                                  // push eax
		c.B(0xF3, 0x0F, 0x11, 0x04, 0x24);          // movss [esp],xmm0
		c.B(0xD9, 0x04, 0x24);                      // fld dword [esp]
		c.B(0x58);                                  // pop eax
		c.B(0xC3);

		// ---- Middle-button drag up / down tilts the camera (view +2C pitch offset), every drawn frame.
		c.Align(16, 0xCC);
		c.Label("CAMP");
		c.B(0x60);                                  // pushad
		c.B(0x8B, 0x35); c.D32(VIEWP);              // mov esi,[TheTacticalView]
		c.B(0x85, 0xF6);                            // test esi,esi
		c.JccL(0x84, "CP_DONE");
		// Same guards as the engine's setZoom: no tilting while the camera is locked or scripted.
		c.B(0xA1); c.D32(CLIENT);                   // mov eax,[TheGameClient]
		c.B(0x80, 0xB8, 0xBC, 0, 0, 0, 0);          // cmp byte [eax+BC],0
		c.J8(0x74, "CP_NOLOCK");
		c.B(0x80, 0x7E, 0x48, 0x00);                // cmp byte [esi+48],0
		c.JccL(0x85, "CP_UP");
		c.Label("CP_NOLOCK");
		foreach (int off in new[] { 0x2737, 0x418, 0x440, 0x464, 0x4B9, 0x4B8 }) {
			c.B(0x80, 0xBE); c.D32(off); c.B(0x00);  // cmp byte [esi+off],0
			c.JccL(0x85, "CP_UP");
		}
		c.B(0x83, 0xBE); c.D32(0x2594); c.B(0x00);  // cmp dword [esi+2594],0
		c.JccL(0x85, "CP_UP");
		c.B(0x83, 0x3D); c.A("P_GWTP"); c.B(0x00);  // cmp [P_GWTP],0
		c.J8(0x75, "CP_HAVE");
		c.B(0x68); c.A("S_USER32");                 // push "user32.dll"
		c.B(0xFF, 0x15); c.D32(IMP_GMH);            // call [GetModuleHandleA]
		c.B(0x85, 0xC0);
		c.JccL(0x84, "CP_DONE");
		c.B(0x8B, 0xD8);                            // mov ebx,eax
		c.B(0x68); c.A("S_GCP"); c.B(0x53);         // push "GetCursorPos"; push ebx
		c.B(0xFF, 0x15); c.D32(IMP_GPA);            // call [GetProcAddress]
		c.B(0xA3); c.A("P_GCP");
		c.B(0x68); c.A("S_GWTP"); c.B(0x53);
		c.B(0xFF, 0x15); c.D32(IMP_GPA);
		c.B(0xA3); c.A("P_GWTP");
		c.Label("CP_HAVE");
		c.B(0x83, 0x3D); c.A("P_GCP"); c.B(0x00);   // cmp [P_GCP],0
		c.JccL(0x84, "CP_DONE");
		c.B(0x83, 0x3D); c.A("P_GWTP"); c.B(0x00);
		c.JccL(0x84, "CP_DONE");
		c.B(0xFF, 0x15); c.D32(IMP_GFW);            // call [GetForegroundWindow]
		c.B(0x85, 0xC0);
		c.JccL(0x84, "CP_UP");
		c.B(0x68); c.A("M_PID"); c.B(0x50);         // push &pid; push hwnd
		c.B(0xFF, 0x15); c.A("P_GWTP");             // call [P_GWTP]
		c.B(0xFF, 0x15); c.D32(IMP_GCPID);          // call [GetCurrentProcessId]
		c.B(0x3B, 0x05); c.A("M_PID");              // cmp eax,[M_PID]
		c.JccL(0x85, "CP_UP");
		c.B(0x6A, 0x04);                            // push VK_MBUTTON
		c.B(0xFF, 0x15); c.D32(IMP_GAKS);           // call [GetAsyncKeyState]
		c.B(0x66, 0x85, 0xC0);                      // test ax,ax
		c.JccL(0x89, "CP_UP");                      // jns: not held
		c.B(0x68); c.A("M_PT");                     // push &pt
		c.B(0xFF, 0x15); c.A("P_GCP");              // call [P_GCP]
		c.B(0x85, 0xC0);
		c.J8(0x74, "CP_DONE");
		c.B(0xA1); c.A("M_PT", 4);                  // mov eax,[pt.y]
		c.B(0x80, 0x3D); c.A("M_DOWN"); c.B(0x00);  // cmp byte [M_DOWN],0
		c.J8(0x75, "CP_DRAG");
		c.B(0xC6, 0x05); c.A("M_DOWN"); c.B(0x01);
		c.B(0xA3); c.A("M_Y");
		c.J8(0xEB, "CP_DONE");
		c.Label("CP_DRAG");
		c.B(0x8B, 0xC8);                            // mov ecx,eax
		c.B(0x2B, 0x0D); c.A("M_Y");                // sub ecx,[M_Y]
		c.J8(0x74, "CP_DONE");
		c.B(0xA3); c.A("M_Y");
		c.B(0xF3, 0x0F, 0x2A, 0xC1);                // cvtsi2ss xmm0,ecx
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("PK");     // mulss xmm0,[PK]
		c.B(0xF3, 0x0F, 0x58, 0x46, 0x2C);          // addss xmm0,[esi+2C]
		c.B(0xF3, 0x0F, 0x5F, 0x05); c.A("PMIN");   // maxss xmm0,[PMIN]
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.A("PMAX");   // minss xmm0,[PMAX]
		c.B(0xF3, 0x0F, 0x11, 0x46, 0x2C);          // movss [esi+2C],xmm0
		c.B(0x8B, 0xCE);                            // mov ecx,esi
		c.Call(F_CAMUPD);                           // rebuild the camera
		c.J8(0xEB, "CP_DONE");
		c.Label("CP_UP");
		c.B(0xC6, 0x05); c.A("M_DOWN"); c.B(0x00);
		c.Label("CP_DONE");
		c.B(0x61);                                  // popad
		c.B(0xC3);

		// ---- Runs logic sub-frames up to EAX (ESI = engine). Sub-frame 3 raises the "new tick" flag.
		c.Align(16, 0xCC);
		c.Label("RUN6");
		c.B(0xB8, 6, 0, 0, 0);
		c.Label("RUN_TO");
		c.B(0x57);
		c.B(0x8B, 0xF8);
		c.Label("RT_LOOP");
		c.B(0x8B, 0x46, 0x58);
		c.B(0x3B, 0xC7);
		c.J8(0x7D, "RT_DONE");
		c.B(0x40);
		c.B(0x89, 0x46, 0x58);
		c.B(0x83, 0xF8, 0x03);
		c.B(0x0F, 0x94, 0x05); c.A("D_BND");
		c.B(0x50);
		c.B(0x8B, 0xCE);
		c.B(0x8B, 0x16);
		c.B(0xFF, 0x92, 0x90, 0, 0, 0);
		c.J8(0xEB, "RT_LOOP");
		c.Label("RT_DONE");
		c.B(0x5F);
		c.B(0xC3);

		// ---- Logic scheduler (jumped to from the engine update, ESI = engine; leaves through END).
		c.Align(16, 0xCC);
		c.Label("SCHED");
		c.B(0x57);
		c.Call(TIME);
		c.B(0x8B, 0xF8);
		c.B(0xA1); c.D32(FFG);
		c.B(0x85, 0xC0);
		c.J8(0x74, "S_NOFF");
		c.B(0x80, 0x78, 0x50, 0x00);
		c.J8(0x74, "S_NOFF");
		c.B(0xC6, 0x05); c.A("D_BND"); c.B(0);
		c.B(0x83, 0x7E, 0x58, 0x03);
		c.J8(0x75, "S_FFNEW");
		c.CallL("RUN6");
		c.B(0x8D, 0x47, 0xBE);
		c.B(0x89, 0x46, 0x6C);
		c.JmpL("S_ALPHA");
		c.Label("S_FFNEW");
		c.B(0x8D, 0x47, 0xDF);
		c.B(0x89, 0x46, 0x6C);
		c.JmpL("S_TICK");
		c.Label("S_NOFF");
		c.B(0x8B, 0x46, 0x6C);
		c.B(0x85, 0xC0);
		c.J8(0x75, "S_L1");
		c.B(0x89, 0x7E, 0x6C);
		c.B(0x8B, 0xC7);
		c.Label("S_L1");
		c.B(0x8B, 0xDF);
		c.B(0x2B, 0xD8);
		c.B(0x83, 0xFB, 0x42);
		c.J8(0x73, "S_NEWF");
		c.B(0xC6, 0x05); c.A("D_BND"); c.B(0);
		c.B(0x83, 0xFB, 0x21);
		c.JccL(0x82, "S_ALPHA");
		c.B(0x83, 0x7E, 0x58, 0x03);
		c.JccL(0x85, "S_ALPHA");
		c.CallL("RUN6");
		c.JmpL("S_ALPHA");
		c.Label("S_NEWF");
		c.B(0x83, 0x7E, 0x58, 0x02);
		c.J8(0x7C, "S_NOFIN");
		c.CallL("RUN6");
		c.Label("S_NOFIN");
		c.B(0x81, 0xFB, 0x08, 0x01, 0, 0);
		c.J8(0x72, "S_L2");
		c.B(0x89, 0x7E, 0x6C);
		c.J8(0xEB, "S_TICK");
		c.Label("S_L2");
		c.B(0x83, 0x46, 0x6C, 0x42);
		c.Label("S_TICK");
		c.B(0x8B, 0x5E, 0x58);
		c.B(0xFF, 0x46, 0x68);
		c.B(0xC7, 0x46, 0x58, 1, 0, 0, 0);
		c.B(0x6A, 0x01);
		c.B(0x8B, 0xCE);
		c.B(0x8B, 0x16);
		c.B(0xFF, 0x92, 0x90, 0, 0, 0);
		c.B(0x8B, 0x0D); c.D32(CLIENT);
		c.B(0x80, 0xB9, 0xC4, 0, 0, 0, 0);
		c.J8(0x75, "S_L4");
		c.B(0x89, 0x5E, 0x58);
		c.B(0x8D, 0x47, 0xBE);
		c.B(0x89, 0x46, 0x6C);
		c.J8(0xEB, "S_ALPHA");
		c.Label("S_L4");
		c.B(0xB8, 3, 0, 0, 0);
		c.CallL("RUN_TO");
		c.B(0xC6, 0x46, 0x64, 0x01);
		c.B(0xA1); c.A("CTICKS");
		c.B(0x89, 0x46, 0x70);
		c.Label("S_ALPHA");
		c.B(0x8B, 0xC7);
		c.B(0x2B, 0x46, 0x6C);
		c.B(0xF3, 0x0F, 0x2A, 0xC0);
		c.B(0xF3, 0x0F, 0x5E, 0x05); c.A("C66");
		c.B(0x0F, 0x57, 0xC9);
		c.B(0xF3, 0x0F, 0x5F, 0xC1);
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.D32(ONE);
		c.B(0xF3, 0x0F, 0x11, 0x46, 0x60);
		c.Jmp(END);

		// ---- 30 Hz clock readers and gates.
		c.Align(16, 0xCC); c.Label("FLOOR30"); c.B(0xA1); c.A("NOW30"); c.B(0xC3);
		c.Align(16, 0xCC); c.Label("CEIL30"); c.B(0xA1); c.A("NOW30C"); c.B(0xC3);
		var gates = new[] { new object[] { "G_PART", F_PART }, new object[] { "G_PULSE", F_PULSE }, new object[] { "G_TINT", F_TINT }, new object[] { "G_STREAM", F_STREAM } };
		foreach (var g in gates) {
			c.Align(16, 0xCC); c.Label((string)g[0]);
			c.B(0x80, 0x3D); c.A("STEP30"); c.B(0);
			c.Jcc(0x85, (uint)g[1]);
			c.B(0xC3);
		}

		// ---- Camera shake: steps once per 1/30 s, keeps the last offset in between.
		c.Align(16, 0xCC);
		c.Label("SHAKE");
		c.B(0x80, 0x3D); c.A("STEP30"); c.B(0);
		c.J8(0x75, "SH_STEP");
		c.B(0x8B, 0x17);
		c.B(0x8B, 0x82, 0x4C, 0x01, 0, 0);
		c.B(0x8B, 0xCF);
		c.Jmp(SHAKE_CALL);
		c.Label("SH_STEP");
		c.B(0xF3, 0x0F, 0x10, 0x8E, 0xA8, 0x02, 0, 0);
		c.Jmp(SHAKE_BACK);

		// ---- Vehicle sway: spring steps at 30 Hz; drawn frames get a blend of the last two results.
		c.Align(16, 0xCC);
		c.Label("SWAY");
		c.B(0x53, 0x56, 0x57);
		c.B(0x8B, 0xF1);
		c.B(0xA1); c.A("SW_TAB");
		c.B(0x85, 0xC0);
		c.J8(0x75, "SW_HAVE");
		c.B(0x6A, 0x04);
		c.B(0x68, 0x00, 0x30, 0, 0);
		c.B(0x68, 0x00, 0x00, 0x06, 0);                // PUSH 0x60000                ; 8192 entries x 48 bytes
		c.B(0x6A, 0x00);
		c.B(0xFF, 0x15); c.D32(VALLOC);
		c.B(0x85, 0xC0);
		c.J8(0x75, "SW_STORE");
		c.B(0x8B, 0xCE);
		c.B(0x5F, 0x5E, 0x5B);
		c.Jmp(F_SWAY);
		c.Label("SW_STORE");
		c.B(0xA3); c.A("SW_TAB");
		c.Label("SW_HAVE");
		// Entry: +0 drawable, +4 30 Hz frame of the last step, +8 previous[4], +24 current[4], +40 30 Hz frame last seen.
		// Fix (the earlier table had 2048 slots, address >> 4, no collision handling): two vehicles sharing a slot made
		// one of them lose its sway on every drawn frame without a step (tilted / level at 30 Hz = high-frequency twitch).
		c.B(0x83, 0xEC, 0x10);                          // SUB ESP,16                  ; result of this step
		c.B(0x33, 0xC0);
		c.B(0x89, 0x04, 0x24);
		c.B(0x89, 0x44, 0x24, 0x04);
		c.B(0x89, 0x44, 0x24, 0x08);
		c.B(0x89, 0x44, 0x24, 0x0C);
		c.B(0x54);                                      // PUSH ESP
		c.B(0x8B, 0xCE);                                // MOV ECX,ESI
		c.Call(F_SWAY);                                 // CALL sway step              ; steps once per 1/30 s
		c.B(0x0F, 0xB6, 0xF8);                          // MOVZX EDI,AL                ; stepped?
		c.B(0x8B, 0xCE);                                // MOV ECX,ESI
		c.B(0x8B, 0xC6);                                // MOV EAX,ESI
		c.B(0xC1, 0xE9, 0x04);                          // SHR ECX,4
		c.B(0xC1, 0xE8, 0x11);                          // SHR EAX,17
		c.B(0x33, 0xC8);                                // XOR ECX,EAX
		c.B(0x81, 0xE1, 0xFF, 0x1F, 0, 0);              // AND ECX,0x1FFF              ; home slot
		c.B(0xBA, 0x10, 0, 0, 0);                       // MOV EDX,16                  ; probes
		c.B(0x33, 0xDB);                                // XOR EBX,EBX                 ; free slot seen (none)
		c.Label("SW_PROBE");
		c.B(0x6B, 0xC1, 0x30);                          // IMUL EAX,ECX,48
		c.B(0x03, 0x05); c.A("SW_TAB");                 // ADD EAX,[table]
		c.B(0x39, 0x30);                                // CMP [EAX],ESI
		c.J8(0x74, "SW_FOUND");                         // JE SW_FOUND
		c.B(0x85, 0xDB);                                // TEST EBX,EBX
		c.J8(0x75, "SW_NEXT");                          // JNZ SW_NEXT
		c.B(0x83, 0x38, 0x00);                          // CMP dword [EAX],0
		c.J8(0x74, "SW_CAND");                          // JE SW_CAND                  ; empty
		c.B(0x8B, 0x1D); c.A("NOW30");                  // MOV EBX,[NOW30]
		c.B(0x2B, 0x58, 0x28);                          // SUB EBX,[EAX+40]
		c.B(0x83, 0xFB, 0x08);                          // CMP EBX,8
		c.J8(0x7C, "SW_LIVE");                          // JL SW_LIVE                  ; seen in the last 8/30 s
		c.Label("SW_CAND");
		c.B(0x8B, 0xD8);                                // MOV EBX,EAX
		c.J8(0xEB, "SW_NEXT");
		c.Label("SW_LIVE");
		c.B(0x33, 0xDB);                                // XOR EBX,EBX
		c.Label("SW_NEXT");
		c.B(0x41);                                      // INC ECX
		c.B(0x81, 0xE1, 0xFF, 0x1F, 0, 0);              // AND ECX,0x1FFF
		c.B(0x4A);                                      // DEC EDX
		c.J8(0x75, "SW_PROBE");                         // JNZ SW_PROBE
		c.B(0x85, 0xFF);                                // TEST EDI,EDI                ; not in the table:
		c.JccL(0x84, "SW_FAIL");                        // JZ SW_FAIL                  ; no step, nothing to show
		c.B(0x85, 0xDB);                                // TEST EBX,EBX
		c.J8(0x75, "SW_NEW");                           // JNZ SW_NEW
		c.B(0x8B, 0xCE);                                // MOV ECX,ESI                 ; table full here: take the home slot
		c.B(0x8B, 0xC6);                                // MOV EAX,ESI
		c.B(0xC1, 0xE9, 0x04);                          // SHR ECX,4
		c.B(0xC1, 0xE8, 0x11);                          // SHR EAX,17
		c.B(0x33, 0xC8);                                // XOR ECX,EAX
		c.B(0x81, 0xE1, 0xFF, 0x1F, 0, 0);              // AND ECX,0x1FFF
		c.B(0x6B, 0xD9, 0x30);                          // IMUL EBX,ECX,48
		c.B(0x03, 0x1D); c.A("SW_TAB");                 // ADD EBX,[table]
		c.Label("SW_NEW");
		c.B(0x89, 0x33);                                // MOV [EBX],ESI
		c.B(0xC7, 0x43, 0x04, 0xFE, 0xFF, 0xFF, 0xFF);  // MOV dword [EBX+4],-2        ; no history
		c.J8(0xEB, "SW_ENT");
		c.Label("SW_FOUND");
		c.B(0x8B, 0xD8);                                // MOV EBX,EAX
		c.Label("SW_ENT");
		c.B(0x8B, 0x15); c.A("NOW30");                  // MOV EDX,[NOW30]
		c.B(0x89, 0x53, 0x28);                          // MOV [EBX+40],EDX            ; seen
		c.B(0x85, 0xFF);                                // TEST EDI,EDI
		c.J8(0x74, "SW_NOSTEP");                        // JZ SW_NOSTEP
		c.B(0x8B, 0xC2);
		c.B(0x48);
		c.B(0x39, 0x43, 0x04);
		c.J8(0x75, "SW_FIRST");
		c.B(0x0F, 0x10, 0x43, 0x18);
		c.B(0x0F, 0x11, 0x43, 0x08);
		c.J8(0xEB, "SW_CUR");
		c.Label("SW_FIRST");
		c.B(0x0F, 0x10, 0x04, 0x24);
		c.B(0x0F, 0x11, 0x43, 0x08);
		c.Label("SW_CUR");
		c.B(0x0F, 0x10, 0x04, 0x24);
		c.B(0x0F, 0x11, 0x43, 0x18);
		c.B(0x89, 0x33);
		c.B(0x89, 0x53, 0x04);
		c.J8(0xEB, "SW_BLEND");
		c.Label("SW_NOSTEP");
		c.B(0x39, 0x33);
		c.J8(0x75, "SW_FAIL");
		c.B(0x39, 0x53, 0x04);
		c.J8(0x75, "SW_FAIL");
		c.Label("SW_BLEND");
		c.B(0xF3, 0x0F, 0x10, 0x3D); c.A("FRAC30");
		c.B(0x8B, 0x7C, 0x24, 0x20);
		for (int i = 0; i < 4; i++) {
			c.B(0xF3, 0x0F, 0x10, 0x43, 24 + 4 * i);
			c.B(0xF3, 0x0F, 0x5C, 0x43, 8 + 4 * i);
			c.B(0xF3, 0x0F, 0x59, 0xC7);
			c.B(0xF3, 0x0F, 0x58, 0x43, 8 + 4 * i);
			c.B(0xF3, 0x0F, 0x11, 0x47, 4 * i);
		}
		c.B(0xB0, 0x01);
		c.J8(0xEB, "SW_OUT");
		c.Label("SW_FAIL");
		c.B(0x32, 0xC0);
		c.Label("SW_OUT");
		c.B(0x83, 0xC4, 0x10);
		c.B(0x5F, 0x5E, 0x5B);
		c.B(0xC2, 0x04, 0x00);

		// ---- Turret aim interpolation.
		c.Align(16, 0xCC);
		c.Label("TURR");
		c.B(0x9C, 0x50, 0x51, 0x52);
		c.B(0x8B, 0x0D); c.D32(CLIENT);
		c.B(0x8B, 0x01);
		c.B(0xFF, 0x50, 0x74);
		c.B(0x3B, 0x05); c.A("T_FRAME");
		c.J8(0x74, "T_DONE");
		c.B(0xA3); c.A("T_FRAME");
		c.B(0xA1); c.D32(ENGINE);
		c.B(0x83, 0x78, 0x58, 0x06);
		c.J8(0x75, "T_NOTONE");
		c.B(0x80, 0x3D); c.A("T_INONE"); c.B(0);
		c.J8(0x75, "T_NOSHIFT");
		c.B(0xC6, 0x05); c.A("T_INONE"); c.B(1);
		c.B(0xC6, 0x05); c.A("T_SHIFT"); c.B(1);
		c.Call(TIME);
		c.B(0xA3); c.A("T_TIME");
		c.J8(0xEB, "T_DONE");
		c.Label("T_NOTONE");
		c.B(0xC6, 0x05); c.A("T_INONE"); c.B(0);
		c.Label("T_NOSHIFT");
		c.B(0xC6, 0x05); c.A("T_SHIFT"); c.B(0);
		c.Label("T_DONE");
		c.B(0x80, 0x3D); c.A("T_SHIFT"); c.B(0);
		c.J8(0x74, "T_FRAC");
		c.B(0xF3, 0x0F, 0x10, 0x05); c.D32(ONE);
		c.J8(0xEB, "T_OUT");
		c.Label("T_FRAC");
		c.Call(TIME);
		c.B(0x2B, 0x05); c.A("T_TIME");
		c.B(0xF3, 0x0F, 0x2A, 0xC0);
		c.B(0xF3, 0x0F, 0x5E, 0x05); c.A("C66");
		c.B(0xF3, 0x0F, 0x5D, 0x05); c.A("ALMOST");
		c.Label("T_OUT");
		c.B(0x5A, 0x59, 0x58, 0x9D);
		c.B(0xC3);

		// ---- Camera pan: scrollBy(delta) gets delta x frame length in 1/30 s.
		c.Align(16, 0xCC);
		c.Label("SCROLLW");
		c.B(0x8B, 0x44, 0x24, 0x04);
		c.B(0xF3, 0x0F, 0x10, 0x00);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("KSCROLL");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("SCRT");
		c.B(0xF3, 0x0F, 0x10, 0x40, 0x04);
		c.B(0xF3, 0x0F, 0x59, 0x05); c.A("KSCROLL");
		c.B(0xF3, 0x0F, 0x11, 0x05); c.A("SCRT", 4);
		c.B(0xC7, 0x44, 0x24, 0x04); c.A("SCRT");
		c.Jmp(F_SCROLL);

		// ---- Held-key zoom: copies of the view's zoomIn / zoomOut with per-frame constants.
		string[][] zooms = { new[] { "ZIN", "ZIN_M", "ZIN_C" }, new[] { "ZOUT", "ZOUT_M", "ZOUT_C" } };
		for (int i = 0; i < 2; i++) {
			c.Align(16, 0xCC);
			c.Label(zooms[i][0]);
			c.Raw(zf[i], 0, 16);
			c.A(zooms[i][1]);
			c.Raw(zf[i], 20, 29);
			c.A(zooms[i][2]);
			c.Raw(zf[i], 33, 43);
		}

		// ---- Frame limiter: carry the fraction of a ms.
		c.Align(16, 0xCC);
		c.Label("LIMR");
		c.B(0xD8, 0x05); c.A("LACC");
		c.B(0xD9, 0xC0);
		c.B(0xDB, 0x1D); c.A("LTMP");
		c.B(0xDA, 0x25); c.A("LTMP");
		c.B(0xD9, 0x1D); c.A("LACC");
		c.B(0x8B, 0x35); c.A("LTMP");
		c.B(0xC3);

		// ---- Construction "now" from the logic clock.
		c.Align(16, 0xCC);
		c.Label("NOWU");
		c.B(0x51);
		c.B(0x8B, 0x0D); c.D32(LOGIC);
		c.B(0xDB, 0x41, 0x50);
		c.B(0xA1); c.D32(ENGINE);
		c.B(0x85, 0xC0);
		c.J8(0x74, "N_NOA");
		c.B(0xD8, 0x40, 0x60);
		c.Label("N_NOA");
		c.B(0xD8, 0x0D); c.D32(SPLF);
		c.B(0xD8, 0x0D); c.D32(K1000);
		c.B(0xD8, 0x0D); c.A("FINE");
		c.B(0x50);
		c.B(0xDB, 0x1C, 0x24);
		c.B(0x58);
		c.B(0x59);
		c.B(0xC3);

		// ---- W3D sync time (model animation, particle clock) in real time.
		c.Align(16, 0xCC);
		c.Label("SYNC_A");
		c.Call(TIME);
		c.B(0xA3); c.A("SY_LAST");
		c.B(0xA1); c.D32(SYNCT);
		c.B(0x83, 0xC0, 0x21);
		c.B(0xC3);
		c.Align(16, 0xCC);
		c.Label("SYNC_B");
		c.Call(TIME);
		c.B(0x8B, 0xC8);
		c.B(0x2B, 0x05); c.A("SY_LAST");
		c.B(0x89, 0x0D); c.A("SY_LAST");
		c.B(0x85, 0xF6);
		c.J8(0x74, "SB_HOLD");
		c.B(0x8B, 0x15); c.D32(FFG);
		c.B(0x85, 0xD2);
		c.J8(0x74, "SB_RT");
		c.B(0x80, 0x7A, 0x50, 0x00);
		c.J8(0x74, "SB_RT");
		c.B(0x6B, 0xC6, 0x21);
		c.J8(0xEB, "SB_ADD");
		c.Label("SB_RT");
		c.B(0x83, 0xF8, 0x01);
		c.J8(0x7D, "SB_MIN");
		c.B(0xB8, 1, 0, 0, 0);
		c.Label("SB_MIN");
		c.B(0x3D, 0xFA, 0, 0, 0);
		c.J8(0x7E, "SB_ADD");
		c.B(0xB8, 0xFA, 0, 0, 0);
		c.Label("SB_ADD");
		c.B(0x03, 0x05); c.D32(SYNCT);
		c.B(0xC3);
		c.Label("SB_HOLD");
		c.B(0xA1); c.D32(SYNCT);
		c.B(0xC3);
		c.Align(16, 0xCC);
		c.Label("END_CODE");
		section = c.Finish();

		// =====================================================================================================
		// Patches to the original 1.12 code.
		var jmpSched = new byte[END - START];
		for (int i = 0; i < jmpSched.Length; i++) jmpSched[i] = 0x90;
		jmpSched[0] = 0xE9; Array.Copy(Le32((uint)((long)c.Addr("SCHED") - (START + 5))), 0, jmpSched, 1, 4);
		P.Add(new Patch("logic scheduler", "FUNC", START, Hex("0F 57 C9"), jmpSched));
		Code("render hook: interpolation and clocks", HOOK, "8B 06 8B 90 94 00 00 00", Redirect(0xE8, c.Addr("ALPHA_HOOK"), HOOK, 8));
		var bnd = Hex("80 3D 00 00 00 00 01 0F 94 C0 C3");
		Array.Copy(Le32(c.Addr("D_BND")), 0, bnd, 2, 4);
		P.Add(new Patch("new logic tick = first drawn frame after sub-frames 1-3", "FUNC", BND, Hex("A1 D4 F9 CA 00 33 D2 F7 35 D0 F9 CA 00"), bnd));
		Code("sub-frames are run by the scheduler only", 0x616268, "0F 8D C2 00 00 00", Hex("E9 C3 00 00 00 90"));

		// Reads of the 30 that mean "frames drawn per second" (the 1.13 list, mapped to 1.12).
		uint[] rate = { 0x6297C9, 0x53E90A, 0xBB30D8, 0xBB3138, 0xBB3C59, 0x511C5C, 0x51A4F6, 0x529D9F, 0x529DA5,
			0x5EB6F6, 0x5EB6FC, 0x6492BD, 0x6492C5, 0xA778BC, 0xA778C2, 0xA8470D, 0xA84713, 0xA853B8, 0xA92420,
			0xA92426, 0xA94535, 0xAADE76, 0xAADE7C, 0xAADFF0, 0xAADFF6, 0xAB241F, 0xAB2424, 0xABC2E8, 0xABC478,
			0xB1662D, 0xB16633, 0xB186E6, 0xBB2771, 0xBB4DC1, 0xBB4DC7 };
		foreach (var r in rate) Operand(string.Format("frame-rate read 0x{0:x}", r), r, CAP, c.Addr(r == 0xBB3C59 ? "MSDIV" : "FPSC"));
		// Terrain height smoothing is logic code that reads the float fps: it keeps 30.
		foreach (uint h in new uint[] { 0x715FDD, 0x73AC80, 0x778B4F }) Operand(string.Format("height smoothing keeps 30.0 (0x{0:x})", h), h, CAPF, C30);
		int win = Math.Min(127, Math.Max(6, fps / 5));
		if (On("interp")) foreach (uint w in new uint[] { 0x5296D2, 0x52F52F }) P.Add(new Patch(string.Format("interpolation window {0} frames (0x{1:x})", win, w), "DATA", w, Hex("06 0F 83"), new[] { (byte)win }));
		Code("frame limiter keeps the fraction of a ms", 0x629829, "DF 7C 24 14 8B 74 24 14", Redirect(0xE8, c.Addr("LIMR"), 0x629829, 8));
		{
			var sb = Hex("8B 0D 00 00 00 00 A1 00 00 00 00 0F AF CE 03 C1");
			Array.Copy(Le32(MSPF_I), 0, sb, 2, 4); Array.Copy(Le32(SYNCT), 0, sb, 7, 4);
			P.Add(new Patch("W3D sync time in real time", "CODE", 0x5FEBE1, sb, Redirect(0xE8, c.Addr("SYNC_B"), 0x5FEBE1, 16)));
			var sa = Hex("A1 00 00 00 00 03 05 00 00 00 00");
			Array.Copy(Le32(SYNCT), 0, sa, 1, 4); Array.Copy(Le32(MSPF_I), 0, sa, 7, 4);
			P.Add(new Patch("W3D sync time, fast-forward skipped frame", "CODE", 0x5FEB9D, sa, Redirect(0xE8, c.Addr("SYNC_A"), 0x5FEB9D, 11)));
		}
		Code("particle simulation at 30 Hz", 0x5F43AD, CallHex(0xE8, 0x5F43AD, F_PART), Redirect(0xE8, c.Addr("G_PART"), 0x5F43AD, 5));
		foreach (uint s in new uint[] { 0x51A14B, 0x51A1AB, 0x52E561 }) Code(string.Format("fade clock 0x{0:x}", s), s, "8B 0D 50 B7 CD 00 8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("CEIL30"), s, 13));
		foreach (uint s in new uint[] { 0x52E205, 0x52E25F }) Code(string.Format("fade clock 0x{0:x}", s), s, "8B 0D 50 B7 CD 00 8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("CEIL30"), s, 13));
		Code("UI animation clock 0x6b7124", 0x6B7124, "8B 42 74 FF D0", Redirect(0xE8, c.Addr("CEIL30"), 0x6B7124, 5));
		Code("UI animation clock 0x6b715e", 0x6B715E, "8B 42 74 FF D0", Redirect(0xE8, c.Addr("CEIL30"), 0x6B715E, 5));
		Code("UI animation clock 0x6bacc7", 0x6BACC7, "8B 42 74 83 C4 10 FF D0", Redirect(0xE8, c.Addr("CEIL30"), 0x6BACC7, 8, 0x83, 0xC4, 0x10));
		Code("UI animation clock 0x6bad8b", 0x6BAD8B, "8B 50 74 FF D2", Redirect(0xE8, c.Addr("CEIL30"), 0x6BAD8B, 5));
		Code("blink clock", 0xB0F297, "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), 0xB0F297, 7));
		Code("pulse sine clock", 0x532B26, "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), 0x532B26, 7));
		Code("pulse steps at 30 Hz", 0x53A87F, CallHex(0xE8, 0x53A87F, F_PULSE), Redirect(0xE8, c.Addr("G_PULSE"), 0x53A87F, 5));
		Code("tint envelope steps at 30 Hz", 0x53A878, CallHex(0xE8, 0x53A878, F_TINT), Redirect(0xE8, c.Addr("G_TINT"), 0x53A878, 5));
		Code("tint envelope steps at 30 Hz (second envelope)", 0x52E541, CallHex(0xE9, 0x52E541, F_TINT), Redirect(0xE9, c.Addr("G_TINT"), 0x52E541, 5));
		foreach (uint op in new uint[] { 0x6DCB4F, 0x6D7567 }) Operand(string.Format("tint envelope length in 1/30 s (0x{0:x})", op), op, CAPF, C30);
		Code("particle system start frame (create)", 0x6CF3A8, "8B 11 8B 42 74 D9 6C 24 20 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), 0x6CF3A8, 11, 0xD9, 0x6C, 0x24, 0x20));
		Code("particle system start frame (delayed start)", 0x6D190B, "8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), 0x6D190B, 7));
		Code("particle system age (event)", 0x6BCF60, "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), 0x6BCF60, 7));
		Code("particle system age (texture scroll)", 0x6BDE96, "8B 11 8B B6 08 01 00 00 8B D8 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), 0x6BDE96, 15, 0x8B, 0xB6, 0x08, 0x01, 0x00, 0x00, 0x8B, 0xD8));
		Operand("particle texture scroll: seconds per 1/30 s frame", 0x6BDEBB, PFXSEC, SEC30);
		Code("tracers step at 30 Hz", 0x5F4975, "8B 01 8B 50 74 89 6C 24 14 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), 0x5F4975, 11, 0x89, 0x6C, 0x24, 0x14));
		Code("tracer clock (reset)", 0x5F4B0B, "8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("FLOOR30"), 0x5F4B0B, 7));
		Code("weather lightning steps at 30 Hz", 0x5D8C4C, "8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), 0x5D8C4C, 7));
		{
			var mv = Hex("F3 0F 59 05 00 00 00 00"); Array.Copy(Le32(c.Addr("DTSEC")), 0, mv, 4, 4);
			Code("stream points move by real time", 0x903938, "F3 0F 5E 05 50 BC CD 00", mv);
		}
		Code("stream adds a point per 1/30 s", 0x903954, CallHex(0xE8, 0x903954, F_STREAM), Redirect(0xE8, c.Addr("G_STREAM"), 0x903954, 5));
		Code("camera shake steps at 30 Hz", 0x5EBC02, "F3 0F 10 8E A8 02 00 00", Redirect(0xE9, c.Addr("SHAKE"), 0x5EBC02, 8));
		Operand("Flash UI advances by the real frame time", 0x541665, MSPF_F, c.Addr("DTMS"));
		Operand("speech timers count the real frame time (1)", 0x539939, MSPF_F, c.Addr("DTMS"));
		Operand("speech timers count the real frame time (2)", 0x539953, MSPF_F, c.Addr("DTMS"));
		Operand("movie clock: frames x real frame time", 0x4FCC4D, MSPF_F, c.Addr("DTMS"));
		Operand("movie default step: real frame time", 0x50FB7D, MSPF_F, c.Addr("DTMS"));
		Operand("zoom glide: smallest step (-)", 0x5EC049, GLIDE_NEG, c.Addr("ZMINN"));
		Operand("zoom glide: smallest step (limit)", 0x5EC05D, GLIDE_MIN, c.Addr("ZMINP"));
		Operand("zoom glide: share per drawn frame", 0x5EC067, GLIDE, c.Addr("ZSM"));
		Operand("zoom glide: smallest step (+, zoom)", 0x5EC095, GLIDE_MIN, c.Addr("ZMINP"));
		Operand("zoom glide: smallest step (+, pitch)", 0x5EC0FA, GLIDE_MIN, c.Addr("ZMINP"));
		if (On("sway")) {
			Code("sway spring steps at 30 Hz", 0x532CD1, "8B 0D 50 B7 CD 00 8B 01 8B 50 74 55 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), 0x532CD1, 14, 0x55));
			Code("sway blended every drawn frame", 0x535E87, CallHex(0xE8, 0x535E87, F_SWAY), Redirect(0xE8, c.Addr("SWAY"), 0x535E87, 5));
		}
		if (On("turret")) Code("turret aim interpolation", 0x8FB6D2, "F3 0F 10 40 60", Redirect(0xE8, c.Addr("TURR"), 0x8FB6D2, 5));
		foreach (uint op in new uint[] { 0x6F6D25, 0x6F6D63, 0x6F6DA3 }) Operand(string.Format("construction clock in 1/240 s (0x{0:x})", op), op, FPMS, c.Addr("FINE"));
		Code("construction now from the logic clock", 0x6F6DC6, "8B 50 74 D9 6C 24 12 FF D2", Redirect(0xE8, c.Addr("NOWU"), 0x6F6DC6, 9, 0xD9, 0x6C, 0x24, 0x12));
		Code("construction now from the logic clock (held)", 0x6F6DEB, "8B 0D 50 B7 CD 00 8B 11 8B 42 74 FF D0", Redirect(0xE8, c.Addr("NOWU"), 0x6F6DEB, 13));
		P.Add(new Patch("camera pan per real time (scrollBy slot)", "DATA", SCROLL_SLOT, Le32(F_SCROLL), Le32(c.Addr("SCROLLW"))));
		Code("held-key zoom in", 0xAB56DD, "8B 01 8B 90 FC 00 00 00 FF D2", Redirect(0xE8, c.Addr("ZIN"), 0xAB56DD, 10));
		Code("held-key zoom out", 0xAB56FD, "8B 01 8B 90 00 01 00 00 FF D2", Redirect(0xE8, c.Addr("ZOUT"), 0xAB56FD, 10));
		Operand("held-key camera rotation per real time", 0xAB56B4, ROTC, c.Addr("ROTK"));
		{
			var fake = Hex("BA 00 00 00 00 90"); Array.Copy(Le32(c.Addr("RATIOF") - 0x5C), 0, fake, 1, 4);
			Code("wheel rotation: frames per tick", 0x910598, "8B 15 8C 2F CE 00", fake);
			Code("wheel rotation: frames per tick is a float", 0x91059E, "F3 0F 2A 52 5C", Hex("F3 0F 10 52 5C"));
		}
		foreach (uint s in new uint[] { 0x73CF7E, 0x73CF9E, 0x73CFC0 }) Code(string.Format("laser clock (start, 0x{0:x})", s), s, "8B 01 8B 50 74 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), s, 7));
		Code("laser clock (update)", 0x70E25C, "8B 01 8B 50 74 57 8B 7E 04 FF D2", Redirect(0xE8, c.Addr("FLOOR30"), 0x70E25C, 11, 0x57, 0x8B, 0x7E, 0x04));
		Operand("model transition step per real time", 0x8F3CE0, SEC30, c.Addr("DTSEC"));
		if (On("cam")) {
			if (F(rd, FAR1800) != 1800f) throw new Exception("far plane constant differs");
			P.Add(new Patch("camera min height x" + CamMinK, "DATA", CAMCTL_VT, Le32(CAM_MIN_GET), Le32(c.Addr("ZMINW"))));
			P.Add(new Patch("camera max height x" + CamMaxK, "DATA", CAMCTL_VT + 4, Le32(CAM_MAX_GET), Le32(c.Addr("ZMAXW"))));
			Operand("far plane (camera)", 0x5EB347, FAR1800, c.Addr("FARC"));
			Operand("far plane (second camera setup)", 0x912A96, FAR1800, c.Addr("FARC"));
			// Camera (re)initialisation set the height to the max; start at DEFH instead.
			foreach (uint s in new uint[] { 0x5EC9D5, 0x5ED0C4 })
				Code(string.Format("starting camera height {0} (0x{1:x})", CamStartHeight, s), s, "8B 07 8B 50 04 8B CF F3 0F 11 46 40 FF D2",
					Redirect(0xE8, c.Addr("DEFZ"), s, 14, 0xF3, 0x0F, 0x11, 0x46, 0x40, 0x8B, 0xCF));
		}
		// Not ported (no confident 1.12 match): toppling-object interpolation, floating text clock.
		return P;
	}
}

static class Native {
	public const uint DEBUG_PROCESS = 1, CREATE_SUSPENDED = 4, DBG_CONTINUE = 0x00010002, DBG_EXCEPTION_NOT_HANDLED = 0x80010001;
	public const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, PAGE_EXECUTE_READWRITE = 0x40;
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	public struct STARTUPINFO { public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
	[StructLayout(LayoutKind.Sequential)]
	public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
	[StructLayout(LayoutKind.Explicit, Size = 96)]
	public struct DEBUG_EVENT {
		[FieldOffset(0)] public uint dwDebugEventCode;
		[FieldOffset(4)] public int dwProcessId;
		[FieldOffset(8)] public int dwThreadId;
		[FieldOffset(12)] public IntPtr u0;   // CREATE_PROCESS: hFile; EXCEPTION: ExceptionCode (as int); LOAD_DLL: hFile
		[FieldOffset(16)] public IntPtr u1;   // CREATE_PROCESS: hProcess
		[FieldOffset(20)] public IntPtr u2;   // CREATE_PROCESS: hThread
		[FieldOffset(24)] public IntPtr u3;   // CREATE_PROCESS: lpBaseOfImage
		[FieldOffset(92)] public uint dwFirstChance;   // EXCEPTION_DEBUG_INFO.dwFirstChance (offset 12 + 80)
	}
	[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
	public static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
	[DllImport("kernel32", SetLastError = true)] public static extern bool WaitForDebugEvent(out DEBUG_EVENT e, uint ms);
	[DllImport("kernel32", SetLastError = true)] public static extern bool ContinueDebugEvent(int pid, int tid, uint status);
	[DllImport("kernel32", SetLastError = true)] public static extern bool DebugActiveProcessStop(int pid);
	[DllImport("kernel32", SetLastError = true)] public static extern bool DebugSetProcessKillOnExit(bool kill);
	[DllImport("kernel32", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
	[DllImport("kernel32", SetLastError = true)] public static extern IntPtr VirtualAllocEx(IntPtr p, IntPtr a, UIntPtr size, uint type, uint prot);
	[DllImport("kernel32", SetLastError = true)] public static extern bool VirtualProtectEx(IntPtr p, IntPtr a, UIntPtr size, uint prot, out uint old);
	[DllImport("kernel32", SetLastError = true)] public static extern bool ReadProcessMemory(IntPtr p, IntPtr a, byte[] buf, int n, out int read);
	[DllImport("kernel32", SetLastError = true)] public static extern bool WriteProcessMemory(IntPtr p, IntPtr a, byte[] buf, int n, out int written);
	[DllImport("kernel32", SetLastError = true)] public static extern bool FlushInstructionCache(IntPtr p, IntPtr a, UIntPtr n);
	[DllImport("kernel32", SetLastError = true)] public static extern uint ResumeThread(IntPtr t);
	[DllImport("kernel32", SetLastError = true)] public static extern bool TerminateProcess(IntPtr p, uint code);
	[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder name, ref int size);
}

static class Program {
	static string Quote(string a) { return (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) ? a : "\"" + a.Replace("\"", "\\\"") + "\""; }

	// ---- offline: map the file's sections like the loader would, for review and checks
	class Image {
		public byte[] B; public uint ImageBase; public List<uint[]> Secs = new List<uint[]>(); // va, vsize, raw, rawsize
		public Image(string path) : this(File.ReadAllBytes(path)) { }
		public Image(byte[] bytes) {
			B = bytes;
			int pe = BitConverter.ToInt32(B, 0x3C); int ns = BitConverter.ToUInt16(B, pe + 6), opt = BitConverter.ToUInt16(B, pe + 20);
			ImageBase = BitConverter.ToUInt32(B, pe + 24 + 28);
			for (int i = 0; i < ns; i++) { int o = pe + 24 + opt + 40 * i; Secs.Add(new uint[] { BitConverter.ToUInt32(B, o + 12), BitConverter.ToUInt32(B, o + 8), BitConverter.ToUInt32(B, o + 20), BitConverter.ToUInt32(B, o + 16) }); }
			if (BitConverter.ToUInt32(B, pe + 8) != 0x4A53BB67) throw new Exception("this is not the retail 1.12 ra3_1.12.game (timestamp differs)");
		}
		public int Off(uint va) { uint rva = va - ImageBase; foreach (var s in Secs) if (rva >= s[0] && rva < s[0] + s[3]) return (int)(s[2] + rva - s[0]); throw new Exception("no file bytes at 0x" + va.ToString("x")); }
		public byte[] Read(uint va, int n) { var r = new byte[n]; Array.Copy(B, Off(va), r, 0, n); return r; }
	}

	static void CheckAll(List<Patch> patches, Reader rd) {
		var bad = new List<string>();
		foreach (var p in patches) { var cur = rd(p.Va, p.Expect.Length); for (int i = 0; i < p.Expect.Length; i++) if (cur[i] != p.Expect[i]) { bad.Add(string.Format("{0} at 0x{1:x}", p.What, p.Va)); break; } }
		// no two patches may overlap
		var sorted = new List<Patch>(patches); sorted.Sort((a, b) => a.Va.CompareTo(b.Va));
		for (int i = 1; i < sorted.Count; i++) if (sorted[i - 1].Va + sorted[i - 1].Bytes.Length > sorted[i].Va) bad.Add("overlap: " + sorted[i - 1].What + " / " + sorted[i].What);
		if (bad.Count > 0) throw new Exception("original bytes differ, nothing was changed:\n  " + string.Join("\n  ", bad.ToArray()));
	}

	// =========================================================================================================
	// On-disk install: the mod code goes into a new PE section (".fps60[c]" / ".fps120[c]"), the patches are written into
	// the file, the 4 GB (LARGE_ADDRESS_AWARE) flag is set and the PE checksum is recomputed. The original file is kept
	// as Data\ra3_1.12.game.fps-original; uninstall puts it back.
	const string BAK = ".fps-original";
	static uint Al(uint v, uint a) { return (v + a - 1) / a * a; }

	static string SectionTag(byte[] b) {
		int pe = BitConverter.ToInt32(b, 0x3C); int ns = BitConverter.ToUInt16(b, pe + 6), opt = BitConverter.ToUInt16(b, pe + 20);
		for (int i = 0; i < ns; i++) {
			string n = Encoding.ASCII.GetString(b, pe + 24 + opt + 40 * i, 8).TrimEnd('\0');
			if (n.StartsWith(".fps")) return n;
		}
		return null;
	}
	// Section name: ".fps60c" / ".fps120c" = with the camera upgrade, ".fps60" / ".fps120" = stock camera (as v1.0).
	static string TagName(int fps, bool cam) { return ".fps" + fps + (cam ? "c" : ""); }
	static string TagText(string tag) {
		bool cam = tag.EndsWith("c");
		string fps = tag.Substring(4).TrimEnd('c');
		return fps + " fps" + (cam ? T(" + 镜头增强", " + camera upgrade") : T("（原版镜头）", " (stock camera)"));
	}

	static uint PeChecksum(byte[] b, int csOff) {
		ulong sum = 0;
		for (int i = 0; i + 1 < b.Length; i += 2) {
			if (i == csOff || i == csOff + 2) continue;
			sum += BitConverter.ToUInt16(b, i);
			sum = (sum & 0xFFFF) + (sum >> 16);
		}
		if ((b.Length & 1) != 0) { sum += b[b.Length - 1]; sum = (sum & 0xFFFF) + (sum >> 16); }
		sum = (sum & 0xFFFF) + (sum >> 16);
		return (uint)sum + (uint)b.Length;
	}

	static byte[] BuildFile(int fps, bool cam, byte[] orig, out List<Patch> patches, out byte[] sec, out uint secRaw) {
		if (cam) Mod.Skip.Remove("cam"); else Mod.Skip.Add("cam");
		var img = new Image(orig);
		int pe = BitConverter.ToInt32(orig, 0x3C), oh = pe + 24;
		int ns = BitConverter.ToUInt16(orig, pe + 6), opt = BitConverter.ToUInt16(orig, pe + 20);
		uint sAl = BitConverter.ToUInt32(orig, oh + 32), fAl = BitConverter.ToUInt32(orig, oh + 36);
		uint sizeImg = BitConverter.ToUInt32(orig, oh + 56), sizeHdr = BitConverter.ToUInt32(orig, oh + 60);
		int hdr = oh + opt + 40 * ns;
		if (hdr + 40 > sizeHdr) throw new Exception("no room for a new section header");
		for (int i = 0; i < 40; i++) if (orig[hdr + i] != 0) throw new Exception("the section header area is not empty");
		if (BitConverter.ToUInt32(orig, oh + 96 + 8 * 5 + 4) != 0) throw new Exception("the file has relocations (not the expected build)");
		uint va = Al(sizeImg, sAl);
		secRaw = Al((uint)orig.Length, fAl);
		patches = Mod.Build(fps, img.ImageBase + va, img.Read, out sec);
		CheckAll(patches, img.Read);
		uint rawSize = Al((uint)sec.Length, fAl);
		var o = new byte[secRaw + rawSize];
		Array.Copy(orig, o, orig.Length);
		foreach (var p in patches) Array.Copy(p.Bytes, 0, o, img.Off(p.Va), p.Bytes.Length);
		Array.Copy(sec, 0, o, secRaw, sec.Length);
		var name = Encoding.ASCII.GetBytes(TagName(fps, cam));
		Array.Copy(name, 0, o, hdr, name.Length);
		Asm.Put32(o, hdr + 8, (uint)sec.Length);
		Asm.Put32(o, hdr + 12, va);
		Asm.Put32(o, hdr + 16, rawSize);
		Asm.Put32(o, hdr + 20, secRaw);
		Asm.Put32(o, hdr + 36, 0xE0000060);              // code, initialized data, execute, read, write
		o[pe + 6] = (byte)(ns + 1); o[pe + 7] = (byte)((ns + 1) >> 8);
		Asm.Put32(o, oh + 56, Al(va + (uint)sec.Length, sAl));
		ushort ch = (ushort)(BitConverter.ToUInt16(o, pe + 22) | 0x20); // LARGE_ADDRESS_AWARE (4 GB)
		o[pe + 22] = (byte)ch; o[pe + 23] = (byte)(ch >> 8);
		Asm.Put32(o, oh + 64, PeChecksum(o, oh + 64));
		return o;
	}

	static void VerifyFile(byte[] b, List<Patch> patches, byte[] sec, uint secRaw) {
		var img = new Image(b);
		foreach (var p in patches) { int at = img.Off(p.Va); for (int i = 0; i < p.Bytes.Length; i++) if (b[at + i] != p.Bytes[i]) throw new Exception("written file differs at " + p.What); }
		for (int i = 0; i < sec.Length; i++) if (b[secRaw + i] != sec[i]) throw new Exception("written mod code differs at +" + i);
		int pe = BitConverter.ToInt32(b, 0x3C);
		if ((BitConverter.ToUInt16(b, pe + 22) & 0x20) == 0) throw new Exception("4 GB flag missing");
	}

	static string FindGame(string given) {
		var tries = new List<string>();
		if (given != null) tries.Add(given);
		string me = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
		tries.Add(me); tries.Add(Path.GetDirectoryName(me));
		foreach (var key in new[] { @"SOFTWARE\WOW6432Node\Electronic Arts\Electronic Arts\Red Alert 3", @"SOFTWARE\Electronic Arts\Electronic Arts\Red Alert 3" }) {
			try { using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key)) { var v = k == null ? null : k.GetValue("Install Dir") as string; if (!string.IsNullOrEmpty(v)) tries.Add(v); } } catch { }
		}
		foreach (var d in tries) {
			if (string.IsNullOrEmpty(d)) continue;
			string t = d.TrimEnd('\\');
			if (File.Exists(Path.Combine(t, @"Data\ra3_1.12.game"))) return t;
		}
		throw new Exception(T("找不到 Data\\ra3_1.12.game。请把安装器放进红警3游戏目录（RA3.exe 所在的文件夹）再运行。",
			"Data\\ra3_1.12.game not found. Put the installer in the Red Alert 3 folder (where RA3.exe is) and run it again."));
	}

	static void EnsureNotRunning(string path) {
		try { using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
		catch (IOException) { throw new Exception(T("游戏正在运行或文件被占用，请先退出红警3。", "The game is running or the file is in use: quit Red Alert 3 first.")); }
		catch (UnauthorizedAccessException) { throw new Exception(T("没有写入权限：请右键“以管理员身份运行”。", "No write access: right-click and choose \"Run as administrator\".")); }
	}

	static int Install(int fps, bool cam, string gameDir) {
		string path = Path.Combine(gameDir, @"Data\ra3_1.12.game"), bak = path + BAK;
		Console.WriteLine(T("游戏文件: ", "Game file: ") + path);
		EnsureNotRunning(path);
		byte[] cur = File.ReadAllBytes(path), orig;
		string tag = SectionTag(cur);
		if (tag != null) {
			if (!File.Exists(bak)) throw new Exception(string.Format(T("游戏文件已经装过高帧率补丁（{0}），但找不到备份 {1}，无法重新安装。",
				"The game file already has the high-fps patch ({0}) but the backup {1} is missing: cannot reinstall."), tag, Path.GetFileName(bak)));
			orig = File.ReadAllBytes(bak);
			if (SectionTag(orig) != null) throw new Exception(T("备份文件也已被修改过，无法继续。", "The backup file is modified too: cannot continue."));
			Console.WriteLine(string.Format(T("已安装 {0}，改装为 {1}（从备份重新生成）。", "{0} is installed: switching to {1} (rebuilt from the backup)."), TagText(tag), TagText(TagName(fps, cam))));
		}
		else orig = cur;
		List<Patch> patches; byte[] sec; uint secRaw;
		byte[] o;
		try { o = BuildFile(fps, cam, orig, out patches, out sec, out secRaw); }
		catch (Exception e) {
			throw new Exception(T("这个游戏文件不是零售版 1.12，或者已被其它补丁改过，没有做任何修改。\n",
				"This game file is not the retail 1.12 build, or another patch changed it. Nothing was changed.\n") + e.Message);
		}
		if (tag == null) { File.WriteAllBytes(bak, cur); Console.WriteLine(T("原文件已备份为 ", "Original file backed up as ") + Path.GetFileName(bak)); }
		File.WriteAllBytes(path, o);
		VerifyFile(File.ReadAllBytes(path), patches, sec, secRaw);
		Log(string.Format("installed fps {0} cam {1} into {2} ({3} patches)", fps, cam, path, patches.Count));
		Console.WriteLine();
		Console.WriteLine(T("安装完成：{0}，{1} 处补丁已写入并校验，4GB 补丁已保留。", "Installed: {0}, {1} patches written and verified, 4 GB patch kept."), TagText(TagName(fps, cam)), patches.Count);
		Console.WriteLine(T("以后照常启动游戏（控制中心 / 模组 / 快捷方式）即可。要换档或卸载，再运行一次本安装器。",
			"Start the game as usual (launcher, mods, shortcuts). Run this installer again to switch or uninstall."));
		return 0;
	}

	static int Uninstall(string gameDir) {
		string path = Path.Combine(gameDir, @"Data\ra3_1.12.game"), bak = path + BAK;
		Console.WriteLine(T("游戏文件: ", "Game file: ") + path);
		EnsureNotRunning(path);
		string tag = SectionTag(File.ReadAllBytes(path));
		if (tag == null) { Console.WriteLine(T("没有安装高帧率补丁，无需卸载。", "The high-fps patch is not installed: nothing to do.")); return 0; }
		if (!File.Exists(bak)) throw new Exception(T("找不到备份 ", "Backup not found: ") + Path.GetFileName(bak));
		byte[] orig = File.ReadAllBytes(bak);
		if (SectionTag(orig) != null) throw new Exception(T("备份文件也已被修改过，无法恢复。", "The backup file is modified too: cannot restore."));
		File.WriteAllBytes(path, orig);
		File.Delete(bak);
		Log("uninstalled " + tag + " from " + path);
		Console.WriteLine(string.Format(T("已恢复原版游戏文件（{0} 已卸载）。", "Original game file restored ({0} uninstalled)."), TagText(tag)));
		return 0;
	}

	// Double-click (no arguments): menu to install 60 / 120 fps or restore the original.
	static int Menu() {
		Console.Title = T("RA3 1.12 高帧率补丁 (60/120 fps) - Richard Jin", "RA3 1.12 High FPS (60/120 fps) - Richard Jin");
		int rc = 0;
		try {
			string gameDir = FindGame(null);
			string path = Path.Combine(gameDir, @"Data\ra3_1.12.game");
			while (true) {
				string tag = SectionTag(File.ReadAllBytes(path));
				Console.WriteLine();
				Console.WriteLine(T("==== 红警3 1.12 高帧率补丁  作者: Richard Jin  (GPL-3.0) ====", "==== Red Alert 3 1.12 High FPS  by Richard Jin  (GPL-3.0) ===="));
				Console.WriteLine(T("游戏目录: ", "Game folder: ") + gameDir);
				Console.WriteLine(T("当前状态: ", "Status: ") + (tag == null ? T("未安装（原版 30 fps）", "not installed (stock 30 fps)") : T("已安装 ", "installed: ") + TagText(tag)));
				Console.WriteLine();
				Console.WriteLine(T("  1. 安装 60 fps + 镜头增强（推荐）", "  1. Install 60 fps + camera upgrade (recommended)"));
				Console.WriteLine(T("  2. 安装 120 fps + 镜头增强", "  2. Install 120 fps + camera upgrade"));
				Console.WriteLine(T("  3. 卸载（恢复原版）", "  3. Uninstall (restore the original file)"));
				Console.WriteLine(T("  4. 安装 60 fps（原版镜头）", "  4. Install 60 fps (stock camera)"));
				Console.WriteLine(T("  5. 安装 120 fps（原版镜头）", "  5. Install 120 fps (stock camera)"));
				Console.WriteLine(T("  0. 退出", "  0. Exit"));
				Console.WriteLine(T("  镜头增强：缩放范围更大、拉远不再丢画面、按住中键上下拖动调俯仰角。",
					"  Camera upgrade: wider zoom range, nothing disappears when zoomed out, hold the middle button and drag up / down to tilt."));
				Console.Write(T("请输入数字后按回车: ", "Type a number and press Enter: "));
				string k = (Console.ReadLine() ?? "0").Trim();
				Console.WriteLine();
				try {
					if (k == "1") rc = Install(60, true, gameDir);
					else if (k == "2") rc = Install(120, true, gameDir);
					else if (k == "3") rc = Uninstall(gameDir);
					else if (k == "4") rc = Install(60, false, gameDir);
					else if (k == "5") rc = Install(120, false, gameDir);
					else if (k == "0" || k == "") return rc;
					else { Console.WriteLine(T("请输入 0 到 5 之间的数字。", "Please type a number from 0 to 5.")); continue; }
				}
				catch (Exception e) { rc = 1; Console.WriteLine(T("失败: ", "Failed: ") + e.Message); Log("ERROR: " + e.Message); }
				Console.WriteLine();
				Console.Write(T("按回车键退出...", "Press Enter to exit...")); Console.ReadLine();
				return rc;
			}
		}
		catch (Exception e) {
			Console.WriteLine(T("失败: ", "Failed: ") + e.Message); Log("ERROR: " + e.Message);
			Console.WriteLine(); Console.Write(T("按回车键退出...", "Press Enter to exit...")); Console.ReadLine();
			return 1;
		}
	}

	// UI language follows Windows (Chinese -> Chinese, anything else -> English); "-lang en|zh" overrides.
	static bool En = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh";
	static string T(string zh, string en) { return En ? en : zh; }

	static int Main(string[] args) {
		if (args.Length >= 2 && args[0] == "-lang") { En = args[1] == "en"; var rest = new string[args.Length - 2]; Array.Copy(args, 2, rest, 0, rest.Length); args = rest; }
		if (args.Length == 0) return Menu();
		int fps = 60; string gameDir = null, verify = null, dumpIn = null, dumpOut = null; bool direct = false;
		int install = 0; bool uninstall = false;
		var pass = new List<string>();
		for (int i = 0; i < args.Length; i++) {
			string a = args[i];
			if (a == "-fps" && i + 1 < args.Length) fps = int.Parse(args[++i]);
			else if (a == "-game" && i + 1 < args.Length) gameDir = args[++i];
			else if (a == "-verify" && i + 1 < args.Length) verify = args[++i];
			else if (a == "-dump" && i + 2 < args.Length) { dumpIn = args[++i]; dumpOut = args[++i]; }
			else if (a == "-install" && i + 1 < args.Length) install = int.Parse(args[++i]);
			else if (a == "-uninstall") uninstall = true;
			else if (a == "-nocam") Mod.Skip.Add("cam");
			else if (a == "-direct") direct = true;
			else if (a == "-skip" && i + 1 < args.Length) foreach (var g in args[++i].Split(',')) { if (g.Trim().Length > 0) Mod.Skip.Add(g.Trim()); }
			else if (a == "-selftest" && i + 1 < args.Length) { selfTest = true; direct = true; gameDir = args[++i]; }
			else pass.Add(a);
		}
		try {
			if (verify != null || dumpIn != null) return Offline(fps, verify ?? dumpIn, dumpOut);
			if (install != 0) {
				if (install != 60 && install != 120) throw new Exception(T("只支持 60 或 120 fps", "Only 60 or 120 fps are supported"));
				return Install(install, !Mod.Skip.Contains("cam"), FindGame(gameDir));
			}
			if (uninstall) return Uninstall(FindGame(gameDir));
			if (gameDir == null) gameDir = AppDomain.CurrentDomain.BaseDirectory;
			gameDir = gameDir.TrimEnd('\\');
			if (!File.Exists(Path.Combine(gameDir, @"Data\ra3_1.12.game"))) {
				foreach (var d in new[] { @"C:\Files\Red Alert 3" }) if (File.Exists(Path.Combine(d, @"Data\ra3_1.12.game"))) gameDir = d;
			}
			if (!File.Exists(Path.Combine(gameDir, @"Data\ra3_1.12.game"))) throw new Exception("Data\\ra3_1.12.game not found in " + gameDir + " (use -game <folder>)");
			return Launch(fps, gameDir, pass, direct);
		}
		catch (Exception e) {
			Console.Error.WriteLine("ERROR: " + e.Message);
			Log("ERROR: " + e.Message);
			return 1;
		}
	}

	static string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RA3Fps112.log");
	static void Log(string s) { try { File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine); } catch { } }

	static int Offline(int fps, string path, string outDir) {
		var img = new Image(path);
		const uint FAKE = 0x10000000;
		byte[] sec;
		var patches = Mod.Build(fps, FAKE, img.Read, out sec);
		CheckAll(patches, img.Read);
		Console.WriteLine("fps {0}: {1} patches, code+data {2} bytes, all original bytes match", fps, patches.Count, sec.Length);
		foreach (var p in patches) Console.WriteLine("  {0,-8} 0x{1:x6} {2,3} bytes  {3}", p.Kind, p.Va, p.Bytes.Length, p.What);
		if (outDir != null) {
			Directory.CreateDirectory(outDir);
			var file = (byte[])img.B.Clone();
			foreach (var p in patches) Array.Copy(p.Bytes, 0, file, img.Off(p.Va), p.Bytes.Length);
			File.WriteAllBytes(Path.Combine(outDir, "patched.game"), file);
			File.WriteAllBytes(Path.Combine(outDir, "section_0x10000000.bin"), sec);
			Console.WriteLine("wrote " + outDir);
		}
		return 0;
	}

	static int Launch(int fps, string gameDir, List<string> pass, bool direct) {
		string exe = direct ? Path.Combine(gameDir, @"Data\ra3_1.12.game") : Path.Combine(gameDir, "RA3.exe");
		var cmd = new StringBuilder(Quote(exe));
		foreach (var a in pass) cmd.Append(' ').Append(Quote(a));
		var si = new Native.STARTUPINFO(); si.cb = Marshal.SizeOf(si);
		Native.PROCESS_INFORMATION pi;
		Log(string.Format("start {0} fps {1}: {2}", direct ? "direct" : "via RA3.exe", fps, cmd));
		if (!Native.CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, Native.DEBUG_PROCESS, IntPtr.Zero, gameDir, ref si, out pi))
			throw new Win32Exception(Marshal.GetLastWin32Error(), "cannot start " + exe);
		Native.DebugSetProcessKillOnExit(false);
		var pids = new List<int>();
		bool patched = false; string failure = null;
		// RA3.exe (RA3Bar launcher) may show its window for as long as the player likes: wait until the game starts
		// or every debugged process has exited.
		while (true) {
			Native.DEBUG_EVENT e;
			if (!Native.WaitForDebugEvent(out e, 1000)) continue;
			uint status = Native.DBG_CONTINUE;
			switch (e.dwDebugEventCode) {
				case 3: { // CREATE_PROCESS_DEBUG_EVENT
					pids.Add(e.dwProcessId);
					IntPtr hp = e.u1;
					var name = new StringBuilder(1024); int n = name.Capacity;
					string img = Native.QueryFullProcessImageName(hp, 0, name, ref n) ? name.ToString() : "";
					Log("process " + e.dwProcessId + ": " + img);
					if (img.EndsWith("ra3_1.12.game", StringComparison.OrdinalIgnoreCase)) {
						try {
							Apply(hp, fps); patched = true; Log("patched pid " + e.dwProcessId);
							if (selfTest) { SelfCheck(hp, fps); Native.TerminateProcess(hp, 0); Console.WriteLine("self-test passed: patched in memory, read back, process terminated"); }
						}
						catch (Exception ex) { failure = ex.Message; Native.TerminateProcess(hp, 1); }
					}
					if (e.u0 != IntPtr.Zero) Native.CloseHandle(e.u0);
					break;
				}
				case 6: if (e.u0 != IntPtr.Zero) Native.CloseHandle(e.u0); break; // LOAD_DLL
				case 1: { // EXCEPTION
					uint code = (uint)e.u0.ToInt32();
					status = (code == 0x80000003 || code == 0x4000001F) ? Native.DBG_CONTINUE : Native.DBG_EXCEPTION_NOT_HANDLED;
					break;
				}
				case 5: pids.Remove(e.dwProcessId); break; // EXIT_PROCESS
			}
			Native.ContinueDebugEvent(e.dwProcessId, e.dwThreadId, status);
			if (patched || failure != null) break;
			if (pids.Count == 0 && e.dwDebugEventCode == 5) { failure = "RA3.exe exited before the game started"; break; }
		}
		foreach (var pid in pids) Native.DebugActiveProcessStop(pid);
		if (failure != null) throw new Exception(failure);
		return 0;
	}

	static bool selfTest;
	static uint lastBase;
	// Read every patched site back from the process and compare with what was meant to be written.
	static void SelfCheck(IntPtr hp, int fps) {
		Reader rd = (va, n) => { var b = new byte[n]; int got; Native.ReadProcessMemory(hp, (IntPtr)va, b, n, out got); return b; };
		byte[] sec;
		var patches = Mod.Build(fps, lastBase, (va, n) => {
			// zoom/glide constants live in unpatched memory; reading them back is fine
			return rd(va, n);
		}, out sec);
		foreach (var p in patches) { var cur = rd(p.Va, p.Bytes.Length); for (int i = 0; i < cur.Length; i++) if (cur[i] != p.Bytes[i]) throw new Exception("read-back differs at " + p.What); }
		var code = rd(lastBase, sec.Length);
		for (int i = 0; i < sec.Length; i++) if (code[i] != sec[i]) throw new Exception("read-back of mod code differs at +" + i);
		Console.WriteLine("{0} patches and {1} bytes of mod code verified in the live process", patches.Count, sec.Length);
	}

	static void Apply(IntPtr hp, int fps) {
		Reader rd = (va, n) => { var b = new byte[n]; int got; if (!Native.ReadProcessMemory(hp, (IntPtr)va, b, n, out got) || got != n) throw new Exception("cannot read game memory at 0x" + va.ToString("x")); return b; };
		var ts = rd(0x400000 + BitConverter.ToUInt32(rd(0x40003C, 4), 0) + 8, 4);
		if (BitConverter.ToUInt32(ts, 0) != 0x4A53BB67) throw new Exception("the running ra3_1.12.game is not the retail 1.12 build");
		// first build at a dummy base just to learn the size, then at the real one
		byte[] sec;
		Mod.Build(fps, 0x10000000, rd, out sec);
		IntPtr mem = Native.VirtualAllocEx(hp, IntPtr.Zero, (UIntPtr)(uint)(sec.Length + 64), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
		if (mem == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualAllocEx");
		var patches = Mod.Build(fps, (uint)mem.ToInt64(), rd, out sec);
		CheckAll(patches, rd);
		lastBase = (uint)mem.ToInt64();
		int w;
		if (!Native.WriteProcessMemory(hp, mem, sec, sec.Length, out w) || w != sec.Length) throw new Exception("cannot write the mod code");
		foreach (var p in patches) {
			uint old;
			if (!Native.VirtualProtectEx(hp, (IntPtr)p.Va, (UIntPtr)(uint)p.Bytes.Length, Native.PAGE_EXECUTE_READWRITE, out old)) throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualProtectEx 0x" + p.Va.ToString("x"));
			if (!Native.WriteProcessMemory(hp, (IntPtr)p.Va, p.Bytes, p.Bytes.Length, out w) || w != p.Bytes.Length) throw new Exception("cannot patch " + p.What);
			uint dummy; Native.VirtualProtectEx(hp, (IntPtr)p.Va, (UIntPtr)(uint)p.Bytes.Length, old, out dummy);
		}
		Native.FlushInstructionCache(hp, IntPtr.Zero, UIntPtr.Zero);
		Log(string.Format("fps {0}: {1} patches, mod code at 0x{2:x}{3}", fps, patches.Count, mem.ToInt64(),
			Mod.Skip.Count > 0 ? ", skipped: " + string.Join(",", new List<string>(Mod.Skip).ToArray()) : ""));
	}
}
