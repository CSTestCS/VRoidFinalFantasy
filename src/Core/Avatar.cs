using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VRoidFF.Core
{
    public sealed class Settings
    {
        public int FrameSize = 256; public bool PixelLook, Outline = true;
        public float FramesPerSecond = 15, FieldSize = 1.0f, BattleSize = 1.0f, HeadSize = 1.0f, ActionLength = 0.9f;

        public static Settings Load(string path)
        {
            var s = new Settings(); if (!File.Exists(path)) return s;
            foreach (var raw in File.ReadAllLines(path))
            {
                var l = raw.Split('#')[0]; int eq = l.IndexOf('='); if (eq < 1) continue;
                string k = l.Substring(0, eq).Trim().Replace(" ", "").ToLowerInvariant(), v = l.Substring(eq + 1).Trim();
                bool yes = v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                float.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var f);
                switch (k)
                {
                    case "pixellook": s.PixelLook = yes; break;
                    case "outline": s.Outline = yes; break;
                    case "quality": s.FrameSize = v.ToLowerInvariant() switch { "low" => 128, "high" => 384, _ => 256 }; break;
                    case "framespersecond": if (f > 0) s.FramesPerSecond = Math.Clamp(f, 4, 30); break;
                    case "mapsize": if (f > 0) s.FieldSize = Math.Clamp(f, 0.25f, 4); break;
                    case "battlesize": if (f > 0) s.BattleSize = Math.Clamp(f, 0.25f, 4); break;
                    case "headsize": if (f > 0) s.HeadSize = Math.Clamp(f, 0.5f, 2.5f); break;
                    case "actionlength": if (f > 0) s.ActionLength = Math.Clamp(f, 0.2f, 5); break;
                }
            }
            if (s.PixelLook) s.FrameSize = 64;
            return s;
        }
    }

    /// <summary>A drawn frame, trimmed to its visible part. X and Y are where that part sits in the full Size x Size frame.</summary>
    public sealed class Frame
    {
        public int Size, X, Y, W, H; public byte[] Rgba; // bottom row first
        public static Frame Trim(byte[] d, int s)
        {
            int x0 = s, y0 = s, x1 = -1, y1 = -1;
            for (int y = 0; y < s; y++) for (int x = 0; x < s; x++) if (d[(y * s + x) * 4 + 3] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = y; }
            if (x1 < 0) { x0 = y0 = x1 = y1 = 1; }
            var f = new Frame { Size = s, X = x0 - 1, Y = y0 - 1, W = x1 - x0 + 3, H = y1 - y0 + 3 }; // keep a clear edge
            f.Rgba = new byte[f.W * f.H * 4];
            for (int y = y0; y <= y1; y++) Buffer.BlockCopy(d, (y * s + x0) * 4, f.Rgba, ((y - f.Y) * f.W + 1) * 4, (x1 - x0 + 1) * 4);
            return f;
        }
        /// <summary>Copies out any rectangle of the full frame.</summary>
        public byte[] Cut(int x, int y, int w, int h)
        {
            var r = new byte[w * h * 4];
            for (int j = 0; j < h; j++) { int sy = y + j - Y; if (sy < 0 || sy >= H) continue; for (int i = 0; i < w; i++) { int sx = x + i - X; if (sx >= 0 && sx < W) Buffer.BlockCopy(Rgba, (sy * W + sx) * 4, r, (j * w + i) * 4, 4); } }
            return r;
        }
    }

    /// <summary>One animation seen from one side. Frames appear as background threads finish them.</summary>
    public sealed class Strip
    {
        public Act Act; public bool Battle, Loop, PingPong; public Dir Dir; public float Length; public Frame[] Frames; public object[] Uploaded;
        int left; public bool Ready => Volatile.Read(ref left) == 0;
        internal void Init(int n) { Frames = new Frame[n]; Uploaded = new object[n]; left = n; }
        internal void Done() => Interlocked.Decrement(ref left);
        public int FrameAt(float t) { int n = Frames.Length; int i = (int)(t / Length * n); if (PingPong) { i %= 2 * n; return i < n ? i : 2 * n - 1 - i; } return Loop ? ((i % n) + n) % n : Math.Clamp(i, 0, n - 1); }
    }

    /// <summary>An avatar with its animations. Everything here is thread-safe and independent of the game.</summary>
    public sealed class Avatar
    {
        public readonly VrmModel Model; public readonly string Path; readonly Settings set; readonly Dictionary<Act, IClip> clips;
        readonly ConcurrentDictionary<(Act, bool, Dir), Strip> strips = new(); readonly Action<string> log;
        static readonly SemaphoreSlim Gate = new(Math.Max(1, Environment.ProcessorCount / 2));

        public Avatar(string path, Dictionary<Act, IClip> clips, Settings s, Action<string> log) { Path = path; Model = VrmModel.Load(path); this.clips = clips; set = s; this.log = log; }

        public static bool Loops(Act a) => a is Act.Idle or Act.Walk or Act.Run or Act.BattleIdle or Act.Weak or Act.Victory;

        public IClip Clip(Act a)
        {
            if (clips.TryGetValue(a, out var c)) return c;
            if (a == Act.Run && clips.TryGetValue(Act.Walk, out c)) return c;
            if (a == Act.BattleIdle && clips.TryGetValue(Act.Idle, out c)) return c;
            return new BuiltInClip(a);
        }

        public Strip Get(Act act, bool battle, Dir dir) => strips.GetOrAdd((act, battle, dir), _ => Make(act, battle, dir));

        Strip Make(Act act, bool battle, Dir dir)
        {
            var clip = Clip(act); bool loop = Loops(act); float dur = Math.Max(0.05f, clip.Duration);
            float play = loop ? dur : Math.Min(dur, act == Act.KO ? Math.Max(1.2f, set.ActionLength) : set.ActionLength);
            // A long looping clip (a whole dance) would need hundreds of frames: play its first seconds forwards, then backwards.
            const int Max = 90; bool longLoop = loop && dur * set.FramesPerSecond > Max; if (longLoop) dur = play = Max / set.FramesPerSecond;
            int n = Math.Clamp((int)MathF.Round(play * set.FramesPerSecond), 2, loop ? Max : 60);
            var s = new Strip { Act = act, Battle = battle, Dir = dir, Loop = loop, PingPong = longLoop, Length = play }; s.Init(n);
            var v = MakeView(battle, dir); v.EyesClosed = act == Act.KO;
            for (int i = 0; i < n; i++)
            {
                int k = i;
                Task.Run(async () =>
                {
                    await Gate.WaitAsync().ConfigureAwait(false);
                    try { s.Frames[k] = Frame.Trim(Renderer.Render(Model, clip, loop ? dur * k / n : dur * k / (n - 1), v), v.Size); }
                    catch (Exception e) { log?.Invoke("Could not draw a frame of " + act + ": " + e.Message); s.Frames[k] = Frame.Trim(new byte[v.Size * v.Size * 4], v.Size); }
                    finally { Gate.Release(); s.Done(); }
                });
            }
            return s;
        }

        public View MakeView(bool battle, Dir dir)
        {
            const float D = MathF.PI / 180; float side = battle ? 58 : 75;
            float yaw = dir switch { Dir.Up => 180, Dir.Left => -side, Dir.Right => side, _ => 0 };
            return new View { Size = set.FrameSize, Yaw = yaw * D, Pitch = (battle ? 6 : 14) * D, Outline = set.Outline, HeadScale = set.HeadSize };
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

        public static Avatar Load(string root, int job, Settings s, Action<string> log)
        {
            var (vrm, src) = Resolve(root, job); if (vrm == null) return null;
            var clips = new Dictionary<Act, IClip>();
            ReadClips(Path.Combine(root, "Animations"), clips, log);
            if (src != job) ReadClips(Path.Combine(root, Naming.Folder(src)), clips, log);
            ReadClips(Path.Combine(root, Naming.Folder(job)), clips, log);
            var a = new Avatar(vrm, clips, s, log);
            log?.Invoke($"{Naming.Jobs[job - 1]}: using {Path.GetFileName(vrm)}, Mixamo animations: {(clips.Count == 0 ? "none, using the built-in ones" : string.Join(", ", clips.Keys))}");
            return a;
        }

        static void ReadClips(string dir, Dictionary<Act, IClip> into, Action<string> log)
        {
            if (!Directory.Exists(dir)) return; var here = new Dictionary<Act, (IClip clip, bool exact)>();
            foreach (var f in Directory.GetFiles(dir).Where(x => x.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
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
