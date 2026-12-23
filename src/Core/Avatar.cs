using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace VRoidFF.Core
{
    public sealed class Settings
    {
        public bool PixelLook, Outline = true, SharpenGame = true;
        /// <summary>0 = drawn at the game's own low resolution, 1 = full HD detail.</summary>
        public float Fidelity = 1;
        public float FramesPerSecond = 15, FieldSize = 1.0f, BattleSize = 1.0f, HeadSize = 1.0f, ActionLength = 0.9f;

        /// <summary>Set by the plugin: the player's screen and the height of the game's character pictures.</summary>
        public int ScreenHeight = 1080, SpritePixels = 32;
        /// <summary>
        /// Frame size at 100%: as many pixels as the avatar covers on this screen, plus a quarter to spare. More could never be seen.
        /// The game shows about 180 to 216 of its own pixels from top to bottom.
        /// </summary>
        public int FullSize => (int)Math.Clamp(SpritePixels * Math.Max(FieldSize, BattleSize) * (ScreenHeight / 180f) * 1.25f / View.Fill, 320, 1280);
        public int FrameSize => PixelLook ? 64 : (int)MathF.Round((256 + (FullSize - 256) * Fidelity) / 8) * 8;
        public int TextureLimit => FrameSize > 512 ? 1024 : 512;
        public float OutlineWidth => 1 / (340 + 300 * (PixelLook ? 0 : Fidelity));
        public bool Hd => Fidelity > 0 && !PixelLook;

        /// <summary>Changes only the Fidelity line, keeping the rest of the player's file.</summary>
        public static void SaveFidelity(string path, int percent)
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>(); var text = "Fidelity = " + percent + "%";
            int i = lines.FindIndex(l => l.TrimStart().StartsWith("Fidelity", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
            if (i >= 0) lines[i] = text; else lines.Add(text); File.WriteAllLines(path, lines);
        }

        public static Settings Load(string path)
        {
            var s = new Settings(); if (!File.Exists(path)) return s;
            foreach (var raw in File.ReadAllLines(path))
            {
                var l = raw.Split('#')[0]; int eq = l.IndexOf('='); if (eq < 1) continue;
                string k = l.Substring(0, eq).Trim().Replace(" ", "").ToLowerInvariant(), v = l.Substring(eq + 1).Trim();
                bool yes = v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                bool num = float.TryParse(v.TrimEnd('%', ' ').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var f);
                switch (k)
                {
                    case "pixellook": s.PixelLook = yes; break;
                    case "outline": s.Outline = yes; break;
                    case "fidelity": if (num) s.Fidelity = Math.Clamp(f / 100, 0, 1); break;
                    case "sharpengamepicture": s.SharpenGame = yes; break;
                    case "framespersecond": if (f > 0) s.FramesPerSecond = Math.Clamp(f, 4, 30); break;
                    case "mapsize": if (f > 0) s.FieldSize = Math.Clamp(f, 0.25f, 4); break;
                    case "battlesize": if (f > 0) s.BattleSize = Math.Clamp(f, 0.25f, 4); break;
                    case "headsize": if (f > 0) s.HeadSize = Math.Clamp(f, 0.5f, 2.5f); break;
                    case "actionlength": if (f > 0) s.ActionLength = Math.Clamp(f, 0.2f, 5); break;
                }
            }
            return s;
        }
    }

    /// <summary>A drawn frame, trimmed to its visible part. X and Y are where that part sits in the full Size x Size frame.</summary>
    public sealed class Frame
    {
        public int Size, X, Y, W, H; byte[] packed;
        /// <summary>Bottom row first. Kept compressed: hundreds of HD frames would otherwise fill the memory.</summary>
        public byte[] Rgba
        {
            get { var r = new byte[W * H * 4]; using var z = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress); int o = 0, n; while (o < r.Length && (n = z.Read(r, o, r.Length - o)) > 0) o += n; return r; }
        }
        public int StoredBytes => packed.Length;
        /// <param name="d">Pixels of a w x h part of the full frame, whose corner is at (ox, oy).</param>
        public static Frame Trim(byte[] d, int size, int ox, int oy, int w, int h)
        {
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (d[(y * w + x) * 4 + 3] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = y; }
            if (x1 < 0) x0 = y0 = x1 = y1 = 0;
            var f = new Frame { Size = size, X = ox + x0 - 1, Y = oy + y0 - 1, W = x1 - x0 + 3, H = y1 - y0 + 3 }; // keep a clear edge
            var px = new byte[f.W * f.H * 4];
            for (int y = y0; y <= y1; y++) Buffer.BlockCopy(d, (y * w + x0) * 4, px, ((y - y0 + 1) * f.W + 1) * 4, (x1 - x0 + 1) * 4);
            var ms = new MemoryStream(); using (var z = new DeflateStream(ms, CompressionLevel.Fastest, true)) z.Write(px, 0, px.Length); f.packed = ms.ToArray();
            return f;
        }
        /// <summary>Copies out any rectangle of the full frame.</summary>
        public byte[] Cut(int x, int y, int w, int h)
        {
            var r = new byte[w * h * 4]; var src = Rgba;
            for (int j = 0; j < h; j++) { int sy = y + j - Y; if (sy < 0 || sy >= H) continue; for (int i = 0; i < w; i++) { int sx = x + i - X; if (sx >= 0 && sx < W) Buffer.BlockCopy(src, (sy * W + sx) * 4, r, (j * w + i) * 4, 4); } }
            return r;
        }

        /// <summary>The picture followed by its half, quarter... size versions, as graphics cards expect them.</summary>
        public static byte[] WithMips(byte[] px, int w, int h)
        {
            var all = new List<byte[]> { px };
            while (w > 1 || h > 1)
            {
                var s = all[^1]; int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2); var d = new byte[nw * nh * 4];
                for (int y = 0; y < nh; y++) for (int x = 0; x < nw; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0;
                    for (int k = 0; k < 4; k++) { int q = (Math.Min(h - 1, y * 2 + (k >> 1)) * w + Math.Min(w - 1, x * 2 + (k & 1))) * 4, al = s[q + 3]; r += s[q] * al; g += s[q + 1] * al; b += s[q + 2] * al; a += al; }
                    if (a == 0) continue; int o = (y * nw + x) * 4; d[o] = (byte)(r / a); d[o + 1] = (byte)(g / a); d[o + 2] = (byte)(b / a); d[o + 3] = (byte)(a / 4);
                }
                all.Add(d); w = nw; h = nh;
            }
            return all.SelectMany(x => x).ToArray();
        }
    }

    /// <summary>Draws frames on a few low-priority threads. What the game needs right now goes first.</summary>
    static class Painter
    {
        static readonly List<Strip> queue = new(); static long stamp; static bool running;

        public static void Add(Strip s)
        {
            lock (queue)
            {
                queue.Add(s); Monitor.PulseAll(queue); if (running) return; running = true;
                for (int i = 0; i < Math.Clamp(Environment.ProcessorCount / 2, 1, 6); i++) new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "VRoid painter" }.Start();
            }
        }
        public static void First(Strip s) { lock (queue) s.Urgency = ++stamp; }
        public static void Clear() { lock (queue) queue.Clear(); }

        static void Work()
        {
            while (true)
            {
                Strip s; int k;
                lock (queue)
                {
                    while (queue.Count == 0) { Renderer.FreeScratch(); Monitor.Wait(queue); }
                    s = queue[0]; foreach (var q in queue) if (q.Urgency > s.Urgency) s = q;
                    k = s.Next++; if (s.Next >= s.Frames.Length) queue.Remove(s);
                }
                s.Paint(k);
            }
        }
    }

    /// <summary>One animation seen from one side. Frames appear as background threads finish them.</summary>
    public sealed class Strip
    {
        public Act Act; public bool Battle, Loop, PingPong; public Dir Dir; public float Length; public Frame[] Frames; public object[] Uploaded;
        int left; internal int Next; internal long Urgency; internal Action<int> Paint; public bool Ready => Volatile.Read(ref left) == 0;
        internal void Init(int n) { Frames = new Frame[n]; Uploaded = new object[n]; left = n; }
        internal void Done() => Interlocked.Decrement(ref left);
        public int FrameAt(float t) { int n = Frames.Length; int i = (int)(t / Length * n); if (PingPong) { i %= 2 * n; return i < n ? i : 2 * n - 1 - i; } return Loop ? ((i % n) + n) % n : Math.Clamp(i, 0, n - 1); }
    }

    /// <summary>An avatar with its animations. Everything here is thread-safe and independent of the game.</summary>
    public sealed class Avatar
    {
        public readonly string Path; readonly Settings set; readonly Dictionary<Act, IClip> clips;
        readonly Dictionary<(Act, bool, Dir), Strip> strips = new(); readonly Action<string> log;

        public Avatar(string path, Dictionary<Act, IClip> clips, Settings s, Action<string> log) { Path = path; this.clips = clips; set = s; this.log = log; model = VrmModel.Load(path, s.TextureLimit); }

        // The 3D model and its textures take tens of megabytes, but are only needed while frames are being drawn.
        VrmModel model; int pending; readonly object modelLock = new();
        public VrmModel Model { get { lock (modelLock) return model ??= VrmModel.Load(Path, set.TextureLimit); } }
        public bool ModelInMemory { get { lock (modelLock) return model != null; } }
        void Expect(int frames) { lock (modelLock) pending += frames; }
        void FrameDone()
        {
            lock (modelLock) { if (--pending > 0) return; model = null; }
            GC.Collect(2, GCCollectionMode.Forced, false); // hand the memory back now, without pausing the game
        }

        public static bool Loops(Act a) => a is Act.Idle or Act.Walk or Act.Run or Act.BattleIdle or Act.Weak or Act.Victory;

        public IClip Clip(Act a)
        {
            if (clips.TryGetValue(a, out var c)) return c;
            if (a == Act.Run && clips.TryGetValue(Act.Walk, out c)) return c;
            if (a == Act.BattleIdle && clips.TryGetValue(Act.Idle, out c)) return c;
            return new BuiltInClip(a);
        }

        public Strip Get(Act act, bool battle, Dir dir)
        {
            lock (strips) { if (!strips.TryGetValue((act, battle, dir), out var s)) { strips[(act, battle, dir)] = s = Make(act, battle, dir); Painter.Add(s); } return s; }
        }
        /// <summary>Like Get, for something on screen now: it is drawn before everything else.</summary>
        public Strip Need(Act act, bool battle, Dir dir) { var s = Get(act, battle, dir); if (!s.Ready) Painter.First(s); return s; }
        public static void StopDrawing() => Painter.Clear();

        Strip Make(Act act, bool battle, Dir dir)
        {
            var clip = Clip(act); bool loop = Loops(act); float dur = Math.Max(0.05f, clip.Duration);
            float play = loop ? dur : Math.Min(dur, act == Act.KO ? Math.Max(1.2f, set.ActionLength) : set.ActionLength);
            // A long looping clip (a whole dance) would need hundreds of frames: play its first seconds forwards, then backwards.
            const int Max = 90; bool longLoop = loop && dur * set.FramesPerSecond > Max; if (longLoop) dur = play = Max / set.FramesPerSecond;
            int n = Math.Clamp((int)MathF.Round(play * set.FramesPerSecond), 2, loop ? Max : 60);
            var s = new Strip { Act = act, Battle = battle, Dir = dir, Loop = loop, PingPong = longLoop, Length = play }; s.Init(n);
            var v = MakeView(battle, dir); v.EyesClosed = act == Act.KO;
            Expect(n);
            s.Paint = k =>
            {
                try { s.Frames[k] = Renderer.Draw(Model, clip, loop ? dur * k / n : dur * k / (n - 1), v); }
                catch (Exception e) { log?.Invoke("Could not draw a frame of " + act + ": " + e.Message); s.Frames[k] = Frame.Trim(new byte[4], v.Size, 1, 1, 1, 1); }
                s.Done(); FrameDone();
            };
            return s;
        }

        public View MakeView(bool battle, Dir dir)
        {
            const float D = MathF.PI / 180; float side = battle ? 58 : 75;
            float yaw = dir switch { Dir.Up => 180, Dir.Left => -side, Dir.Right => side, _ => 0 };
            return new View { Size = set.FrameSize, Yaw = yaw * D, Pitch = (battle ? 6 : 14) * D, Outline = set.Outline, HeadScale = set.HeadSize, OutlineWidth = set.OutlineWidth };
        }
    }

    /// <summary>Finds avatars and animations in the VRoidAvatars folder.</summary>
    public static class Library
    {
        public static void CreateFolders(string root)
        {
            for (int j = 0; j <= 12; j++) Directory.CreateDirectory(Path.Combine(root, Naming.Folder(j)));
            Directory.CreateDirectory(Path.Combine(root, "Animations"));
        }

        static string FindVrm(string root, int job)
        {
            var d = Path.Combine(root, Naming.Folder(job)); if (!Directory.Exists(d)) return null;
            // The player's own file beats the bundled sample; otherwise the newest one is used.
            return Directory.GetFiles(d).Where(f => f.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f).StartsWith("Sample", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        /// <summary>Promoted classes (Knight, Ninja...) use the base class's avatar until they get their own.</summary>
        public static (string vrm, int job) Resolve(string root, int job)
        {
            var f = FindVrm(root, job); if (f != null) return (f, job);
            if (job > 6 && (f = FindVrm(root, job - 6)) != null) return (f, job - 6);
            return (FindVrm(root, 0), 0);
        }

        /// <summary>True if every class looks the same, so it doesn't matter which class a character is.</summary>
        public static bool OneForAll(string root)
        {
            var f = Resolve(root, 1).vrm; if (f == null) return false;
            for (int j = 1; j <= 12; j++) { if (Resolve(root, j).vrm != f) return false; var d = Path.Combine(root, Naming.Folder(j)); if (Directory.Exists(d) && Directory.GetFiles(d).Any(IsFbx)) return false; }
            return true;
        }

        static readonly Dictionary<string, Lazy<Avatar>> shared = new();
        public static void Forget() { lock (shared) shared.Clear(); }

        /// <summary>Classes that use the same avatar file and animations share one avatar, instead of drawing it once each.</summary>
        public static Avatar Load(string root, int job, Settings s, Action<string> log)
        {
            var (vrm, src) = Resolve(root, job); if (vrm == null) return null;
            var dirs = new[] { "Animations", Naming.Folder(src), Naming.Folder(job) }.Distinct().Select(d => Path.Combine(root, d)).Where(Directory.Exists).ToArray();
            var key = vrm + "|" + string.Join("|", dirs.SelectMany(Directory.GetFiles).Where(IsFbx)); Lazy<Avatar> it;
            lock (shared) if (!shared.TryGetValue(key, out it)) shared[key] = it = new Lazy<Avatar>(() =>
            {
                var clips = new Dictionary<Act, IClip>(); foreach (var d in dirs) ReadClips(d, clips, log); var a = new Avatar(vrm, clips, s, log);
                log?.Invoke($"Loaded {Path.GetFileName(vrm)}, frames of {s.FrameSize} pixels, Mixamo animations: {(clips.Count == 0 ? "none, using the built-in ones" : string.Join(", ", clips.Keys))}"); return a;
            });
            var av = it.Value; log?.Invoke($"{Naming.Jobs[job - 1]}: using {Path.GetFileName(vrm)}"); return av;
        }
        static bool IsFbx(string f) => f.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);

        static void ReadClips(string dir, Dictionary<Act, IClip> into, Action<string> log)
        {
            if (!Directory.Exists(dir)) return; var here = new Dictionary<Act, (IClip clip, bool exact)>();
            foreach (var f in Directory.GetFiles(dir).Where(IsFbx).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var n = Path.GetFileNameWithoutExtension(f);
                if (!Naming.FindAct(n, out var act)) { log?.Invoke($"Skipped '{n}.fbx': rename it to the action it is for, such as Walk.fbx or Attack.fbx."); continue; }
                bool exact = n.Replace(" ", "").Equals(act.ToString(), StringComparison.OrdinalIgnoreCase);
                if (here.TryGetValue(act, out var old) && (old.exact || !exact)) continue;
                try { here[act] = (FbxClip.Load(f), exact); } catch (Exception e) { log?.Invoke($"Skipped '{n}.fbx': {e.Message}"); }
            }
            foreach (var kv in here) into[kv.Key] = kv.Value.clip;
        }
    }
}
