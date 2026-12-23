// Developer check: Tests <avatar.vrm> <animation.fbx> <output folder>
// Runs the naming tests, then draws contact sheets so the result can be looked at.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using VRoidFF.Core;

static class Program
{
    static int fails;
    static void Check(bool ok, string what) { if (!ok) { fails++; Console.WriteLine("FAIL " + what); } }

    static int Main(string[] a)
    {
        void N(string n, Act e) { bool f = Naming.FindAct(n, out var r); Check(f && r == e, $"{n} -> {(f ? r.ToString() : "nothing")}, expected {e}"); }
        N("Walk", Act.Walk); N("Walking", Act.Walk); N("Sword And Shield Slash", Act.Attack); N("Sword And Shield Idle", Act.Idle); N("Standing Melee Attack Downward", Act.Attack);
        N("Standing Block Idle", Act.Defend); N("Fighting Idle", Act.BattleIdle); N("Fight Idle", Act.BattleIdle); N("Battle Idle", Act.BattleIdle); N("Standing React Death Backward", Act.KO); N("Hit Reaction", Act.Hurt);
        N("Injured Idle", Act.Weak); N("Samba Dancing", Act.Victory); N("Victory Idle", Act.Victory); N("Standing 1H Magic Attack 01", Act.Attack); N("Casting Spell", Act.Magic); N("Running", Act.Run); N("KO", Act.KO); N("Breathing Idle", Act.Idle); N("Drinking", Act.Item); N("Dying", Act.KO);
        Check(!Naming.FindAct("mixamo", out _), "mixamo should be unknown"); Check(!Naming.FindAct("White Window", out _), "word parts must not match");
        Check(Naming.Parse("BC_FF1_P001_C00_ATTACK_01", out var s) && s.Job == 1 && s.Battle && s.Act == Act.Attack, "battle attack");
        Check(Naming.Parse("mo_ff1_p012_c00_walk_l_02(Clone)", out s) && s.Job == 12 && !s.Battle && s.Act == Act.Walk && s.Dir == Dir.Left, "map walk left");
        Check(Naming.Parse("mo_ff1_p003_c00_down_1", out s) && s.Dir == Dir.Down && !s.ActKnown, "map down is a direction");
        Check(Naming.Parse("BC_FF1_P005_C00_00", out s) && s.Act == Act.BattleIdle && !s.ActKnown, "unknown battle pose");
        Check(!Naming.Parse("mo_ff1_v001_c00", out _) && !Naming.Parse("mo_ff1_n001_c00", out _) && !Naming.Parse("mo_ff1_p013_c00", out _), "ships and townsfolk are left alone");
        void Pl(string n, bool ok, Act e) { bool f = Naming.PlainPose(n, out var r, out _); Check(f == ok && (!ok || r == e), "plain pose " + n); }
        // The names in the game's own list of battle poses.
        Pl("Default_01", true, Act.BattleIdle); Pl("Damage_00", true, Act.Hurt); Pl("DamageR_00", true, Act.Hurt); Pl("Dying_00", true, Act.Weak); Pl("LeftAttack_01", true, Act.Attack); Pl("RightAttack_00", true, Act.Attack); Pl("Ready_00", true, Act.BattleIdle);
        Pl("SkillReady_01", true, Act.Magic); Pl("SkillActivate_00", true, Act.Magic); Pl("Win_00", true, Act.Victory); Pl("WalkL_02", true, Act.Walk); Pl("Down_00", true, Act.KO);
        Naming.PlainPose("DamageR_00", out _, out var pd); Check(pd == Dir.Right, "R poses face right"); Naming.PlainPose("RightAttack_00", out _, out pd); Check(pd == Dir.Unknown, "RightAttack is a hand, not a direction");
        var (cx, cy, cw, ch) = View.PanelCut(400, 32, 32, 32, 1); Check(cx + cw / 2 == 200 && cw == ch && cy < 400 * View.Foot && cy + ch > 400 * (View.Foot + View.Fill), "battle panel holds the whole avatar");
        var wide = View.PanelCut(400, 48, 32, 32, 1); Check(wide.h == ch && wide.w == ch * 3 / 2, "a wider picture shows more, not a smaller avatar");
        Pl("Default_00", true, Act.BattleIdle); Pl("Down_00", true, Act.KO); Pl("Attack_01(Clone)", true, Act.Attack); Pl("Damage_00", true, Act.Hurt); Pl("Win_01", true, Act.Victory); Pl("shadow_mo", false, 0); Pl("Battle_Common_DamageNumber_1", false, 0); Pl("BG_FF1_01", false, 0); Pl("Weapon_Attack_00", false, 0);
        void Mo(string n, Dir d) { var i = new SpriteInfo { Job = 1 }; Naming.ReadPose(n, ref i); Check(i.Dir == d, "map picture " + n + " faces " + i.Dir); }
        Mo("Default_00(Clone)", Dir.Down); Mo("WalkL_01(Clone)", Dir.Left); Mo("WalkB_00(Clone)", Dir.Up);
        Check(Party.Order(new[] { 5, 2, 1, 6 }, new[] { 6, 1, 2, 5 }, 5).SequenceEqual(new[] { 5, 2, 1, 6 }) && Party.Order(new[] { 101, 0 }, new[] { 6, 1, 2, 5 }, 5).SequenceEqual(new[] { 5, 2, 1, 6 })
            && Party.Order(new[] { 1, 1, 1, 1 }, new[] { 5, 2, 1, 6 }, 5).SequenceEqual(new[] { 5, 2, 1, 6 }) && Party.Order(null, new int[0], 0).Count == 0 && Party.Order(new[] { 1, 2, 5, 6 }, new[] { 6, 1, 2, 5 }, 5)[0] == 5, "party order");
        Tracker();
        Console.WriteLine(fails == 0 ? "Logic tests passed" : fails + " logic tests failed");
        if (a.Length == 2)
        {
            // Tests <VRoidAvatars folder> <output folder>: the same loading path the mod uses in the game.
            Directory.CreateDirectory(a[1]); var st = Settings.Load(Path.Combine(a[0], "Settings.txt")); var w = Stopwatch.StartNew(); var all = new List<byte[]>();
            foreach (var job in new[] { 1, 7, 6 })
            {
                var v = Library.Load(a[0], job, st, Console.WriteLine); if (v == null) { Console.WriteLine("no avatar"); continue; }
                var strips = new[] { v.Get(Act.Idle, false, Dir.Down), v.Get(Act.Walk, false, Dir.Left), v.Get(Act.BattleIdle, true, Dir.Left), v.Get(Act.Attack, true, Dir.Left), v.Get(Act.Victory, true, Dir.Left), v.Get(Act.KO, true, Dir.Left) };
                while (strips.Any(x => !x.Ready)) System.Threading.Thread.Sleep(5);
                Console.WriteLine($"  {strips.Sum(x => x.Frames.Length)} frames, {strips.Sum(x => x.Frames.Sum(f => (long)f.StoredBytes)) / 1048576.0:0.0} MB, {w.ElapsedMilliseconds} ms so far");
                foreach (var x in strips) { var f = x.Frames[x.FrameAt(x.Length * 0.6f)]; all.Add(f.Cut(0, 0, st.FrameSize, st.FrameSize)); }
            }
            Sheet(Path.Combine(a[1], "library.png"), all, 6, st.FrameSize); return fails;
        }
        if (a.Length < 3) return fails;

        Directory.CreateDirectory(a[2]); var set = new Settings(); var sw = Stopwatch.StartNew();
        var fbx = FbxClip.Load(a[1]); Console.WriteLine($"FBX {fbx.Duration:0.00}s, read in {sw.ElapsedMilliseconds} ms"); sw.Restart();
        var av = new Avatar(a[0], new Dictionary<Act, IClip>(), set, Console.WriteLine); var m = av.Model;
        Console.WriteLine($"'{m.Title}' VRM{(m.IsVrm1 ? 1 : 0)} height {m.Height:0.00} hips {m.HipsHeight:0.00} floor {m.Floor:0.000}, {m.Prims.Sum(p => p.Idx.Length / 3)} triangles, loaded in {sw.ElapsedMilliseconds} ms");
        var acts = (Act[])Enum.GetValues(typeof(Act)); var cells = new List<byte[]>(); sw.Restart();
        foreach (var act in acts) { bool b = act > Act.Run; var c = new BuiltInClip(act); var v = av.MakeView(b, Dir.Left); v.EyesClosed = act == Act.KO; foreach (var u in new[] { 0.05f, 0.25f, 0.5f, 0.99f }) cells.Add(Renderer.Render(m, c, c.Duration * u, v)); }
        Console.WriteLine($"{(double)sw.ElapsedMilliseconds / cells.Count:0.0} ms per frame on one thread"); Sheet(Path.Combine(a[2], "builtin.png"), cells, 8, set.FrameSize);
        cells.Clear(); foreach (var d in new[] { Dir.Down, Dir.Left, Dir.Up, Dir.Right }) foreach (var u in new[] { 0.05f, 0.25f, 0.45f, 0.65f }) cells.Add(Renderer.Render(m, fbx, fbx.Duration * u, av.MakeView(false, d)));
        Sheet(Path.Combine(a[2], "mixamo.png"), cells, 8, set.FrameSize);
        return fails;
    }

    static void Tracker()
    {
        float L(Act a, Dir d) => 0.9f; const float dt = 1 / 60f;
        var t = new PoseTracker(); Naming.Parse("mo_ff1_p001_c00_01", out var m); float x = 0, y = 0;
        void Go(float dx, float dy, int n, bool flip = false) { for (int i = 0; i < n; i++) { x += dx; y += dy; t.Update(m, false, x, y, 1, flip, dt, L); } }
        Go(0, 0, 30); Check(t.Act == Act.Idle && t.Dir == Dir.Down, "starts idle, facing the viewer");
        Go(0.05f, 0, 5); Check(t.Act == Act.Walk && t.Dir == Dir.Right, "walks right");
        Go(0, 0.05f, 5); Check(t.Dir == Dir.Up, "walks up"); Go(0, 0, 30); Check(t.Act == Act.Idle && t.Dir == Dir.Up, "stops, still facing up");
        Go(0.05f, 0, 5, true); Check(t.Dir == Dir.Left, "mirrored sprites get the mirrored side");
        x += 50; Go(0, 0, 1); Go(0, 0, 30); Check(t.Act == Act.Idle, "a teleport is not a step");
        // The camera follows the player and the position never changes: names always say 'front', only pictures and keys do.
        foreach (var fixedName in new[] { "front_", "" })
        {
            var c = new PoseTracker(); int tick = 0;
            void P(string pic, Dir held, int n)
            { for (int i = 0; i < n; i++, tick++) { Naming.Parse("mo_ff1_p001_c00_" + fixedName + pic + (tick / 8 % 2), out var q); q.Key = pic + (tick / 8 % 2); c.Update(q, tick % 8 == 0, 0, 0, 1, false, dt, L, held); } }
            P("7", Dir.Unknown, 20); Check(c.Dir == Dir.Down, "faces the viewer at first");
            P("4", Dir.Left, 40); Check(c.Act == Act.Walk && c.Dir == Dir.Left, "scrolling map: turns left"); P("5", Dir.Up, 40); Check(c.Dir == Dir.Up, "scrolling map: turns up");
            P("4", Dir.Unknown, 20); Check(c.Dir == Dir.Left && c.Facing.Source == "learned pictures", "cutscene: uses what it learned");
P("9", Dir.Unknown, 20); Check(c.Dir == Dir.Left, "unknown picture: keeps facing the same way");
        }
        var mn = new PoseTracker(); for (int i = 0; i < 60; i++) mn.Update(m, false, 0, 0, 1, false, dt, L, Dir.Up); Check(mn.Dir == Dir.Down && mn.Act == Act.Idle, "menu cursor doesn't turn anyone");
        var nm = new PoseTracker(); foreach (var pic in new[] { "down", "l", "up" }) { Naming.Parse("mo_ff1_p001_c00_walk_" + pic + "_1", out var q); nm.Update(q, true, 0, 0, 1, false, dt, L); } Check(nm.Dir == Dir.Up, "real direction names work");
        var ln = new PoseTracker(); for (int i = 0; i < 200; i++) { var d = i / 50 % 2 == 0 ? Dir.Left : Dir.Right; Naming.Parse("mo_ff1_p001_c00_" + (d == Dir.Left ? "r" : "l") + i / 8 % 2, out var q); ln.Update(q, i % 8 == 0, 0, 0, 1, false, dt, L, d); }
        Check(ln.Dir == Dir.Right, "names that contradict the controls are overruled");
        var b = new PoseTracker(); SpriteInfo I(Act a) => new() { Job = 1, Battle = true, Act = a, ActKnown = true };
        void B(Act a, int n) { for (int i = 0; i < n; i++) b.Update(I(a), i == 0, 0, 0, 1, false, dt, L); }
        B(Act.BattleIdle, 10); Check(b.Act == Act.BattleIdle && b.Dir == Dir.Left, "battle idle faces the enemy");
        B(Act.Attack, 6); Check(b.Act == Act.Attack, "attack"); B(Act.BattleIdle, 6); Check(b.Act == Act.Attack, "attack plays to its end"); B(Act.BattleIdle, 60); Check(b.Act == Act.BattleIdle, "back to idle");
        B(Act.Attack, 6); B(Act.KO, 2); Check(b.Act == Act.KO, "KO interrupts"); B(Act.BattleIdle, 2); Check(b.Act == Act.BattleIdle, "revived");
        B(Act.Defend, 120); Check(b.Act == Act.Defend && b.Time > 1.5f, "defend is held");
        var f = Path.GetTempFileName(); File.WriteAllText(f, "# note\nhero_12 = Red Mage, Attack\nabc = Thief, Map, Walk, Left\n"); var o = Naming.ReadOverrides(f); File.Delete(f);
        Check(o.Count == 2 && o[0].info.Job == 4 && o[0].info.Battle && o[0].info.Act == Act.Attack && o[1].info.Job == 2 && !o[1].info.Battle && o[1].info.Dir == Dir.Left, "sprite name overrides");
        f = Path.GetTempFileName(); File.WriteAllText(f, "Outline = No\nFidelity = 25%\nMap size = 1,5\n"); var st = Settings.Load(f);
        Check(!st.Outline && st.Fidelity == 0.25f && st.FieldSize == 1.5f, "settings"); Settings.SaveFidelity(f, 0); st = Settings.Load(f); File.Delete(f);
        Check(st.Fidelity == 0 && !st.Hd && st.FrameSize == 256 && !st.Outline && st.TextureLimit == 512, "0% is the original behaviour, other settings kept"); Check(new Settings().FrameSize == 400 && new Settings { ScreenHeight = 2160 }.FrameSize == 800, "100% frame size follows the screen");
        var mp = Frame.WithMips(new byte[5 * 3 * 4], 5, 3); Check(mp.Length == (15 + 2 + 1) * 4, "mip chain length");
        var px = new byte[8 * 8 * 4]; px[(3 * 8 + 4) * 4 + 3] = 9; var fr = Frame.Trim(px, 8, 0, 0, 8, 8); Check(fr.X == 3 && fr.Y == 2 && fr.W == 3 && fr.H == 3 && fr.Cut(0, 0, 8, 8).SequenceEqual(px), "trim and cut");
    }

    static void Sheet(string path, List<byte[]> cells, int cols, int S)
    {
        int rows = (cells.Count + cols - 1) / cols, W = cols * S, H = rows * S; var raw = new byte[H * (W * 3 + 1)];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y / S * cols + x / S, o = y * (W * 3 + 1) + 1 + x * 3; int g = ((x / S + y / S) & 1) == 0 ? 120 : 140; if (i >= cells.Count) continue;
            int q = ((S - 1 - y % S) * S + x % S) * 4; int al = cells[i][q + 3]; for (int k = 0; k < 3; k++) raw[o + k] = (byte)((cells[i][q + k] * al + g * (255 - al)) / 255);
        }
        using var f = File.Create(path); f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string t, byte[] d) { var b = System.Text.Encoding.ASCII.GetBytes(t).Concat(d).ToArray(); uint c = 0xFFFFFFFF; foreach (var x in b) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; } f.Write(BE(d.Length)); f.Write(b); f.Write(BE((int)~c)); }
        byte[] BE(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        Chunk("IHDR", BE(W).Concat(BE(H)).Concat(new byte[] { 8, 2, 0, 0, 0 }).ToArray()); var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(raw); Chunk("IDAT", ms.ToArray()); Chunk("IEND", Array.Empty<byte>());
    }
}
