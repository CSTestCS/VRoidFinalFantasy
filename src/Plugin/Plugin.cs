using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using VRoidFF.Core;
using Image = UnityEngine.UI.Image;
using Object = UnityEngine.Object;
using Avatar = VRoidFF.Core.Avatar;

namespace VRoidFF
{
    [BepInPlugin("vroid.finalfantasy", "VRoid Final Fantasy", "1.0.0")]
    public sealed class Plugin : BasePlugin
    {
        public static string Folder; static StreamWriter file; static readonly object Gate = new();

        public override void Load()
        {
            Folder = Path.Combine(Paths.GameRootPath, "VRoidAvatars");
            Library.CreateFolders(Folder); Directory.CreateDirectory(Path.Combine(Folder, "Log"));
            try { file = new StreamWriter(Path.Combine(Folder, "Log", "mod log.txt"), false) { AutoFlush = true }; } catch { /* still logs to BepInEx */ }
            Source = Log; Say("VRoid Final Fantasy 1.0.0, Unity " + Application.unityVersion);
            AddComponent<Runner>();
        }

        static BepInEx.Logging.ManualLogSource Source;
        public static void Say(string s) { lock (Gate) { Source?.LogInfo(s); try { file?.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + s); } catch { } } }
        static readonly HashSet<string> once = new();
        /// <summary>Reports a problem a single time instead of on every frame.</summary>
        public static void Problem(string where, Exception e) { lock (once) if (!once.Add(where + e.GetType().Name)) return; Say("Problem in " + where + ": " + e); }
    }

    public sealed class Runner : MonoBehaviour
    {
        public Runner(IntPtr p) : base(p) { }

        Swapper swapper; float nextScan; bool keyDown;

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);

        void Start()
        {
            try { swapper = new Swapper(); } catch (Exception e) { Plugin.Problem("start", e); }
            try { Hook(); } catch (Exception e) { Plugin.Problem("onBeforeRender hook", e); }
        }

        // Runs after every script's LateUpdate, so the game can't put its own sprite back before drawing.
        // Kept separate so that a Unity version without this event only loses the event.
        [HideFromIl2Cpp] void Hook() => Application.add_onBeforeRender(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(BeforeRender)));

        void LateUpdate()
        {
            if (swapper == null) return;
            try
            {
                if (ReloadPressed()) { Plugin.Say("F8: reloading avatars"); swapper.Reload(); }
                if (Time.unscaledTime >= nextScan) { nextScan = Time.unscaledTime + 0.1f; swapper.Scan(); }
                swapper.Advance(Time.deltaTime);
            }
            catch (Exception e) { Plugin.Problem("update", e); }
        }

        [HideFromIl2Cpp] void BeforeRender() { try { swapper?.Show(); } catch (Exception e) { Plugin.Problem("render", e); } }

        [HideFromIl2Cpp] bool ReloadPressed()
        {
            try
            {
                bool d = (GetAsyncKeyState(0x77) & 0x8000) != 0, hit = d && !keyDown; keyDown = d; if (!hit) return false;
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid); return pid == (uint)Environment.ProcessId;
            }
            catch { return false; }
        }
    }

    /// <summary>A character the game is drawing right now, through a SpriteRenderer or a menu Image.</summary>
    sealed class Actor
    {
        public SpriteRenderer Sr; public Image Img; public IntPtr Ptr; public Transform Tf;
        public Sprite Original; public IntPtr OriginalPtr, MinePtr; public Sprite Mine;
        public SpriteInfo Info; public PoseTracker Pose = new(); public bool Changed;
        // Where the original character stands relative to its object, and how tall it is
        public float RefH, RefY, RefX, Aspect = 1; public Animator Anim; public bool AnimChecked;
        public bool Alive => Sr != null || Img != null;
        public Sprite Current { get => Sr != null ? Sr.sprite : Img.sprite; }
    }

    sealed class Swapper
    {
        sealed class Uploaded { public readonly List<(float a, float b, float c, Sprite s)> Sprites = new(); public readonly List<Texture2D> Textures = new(); }

        Settings set; List<(string text, SpriteInfo info)> overrides;
        readonly Dictionary<int, Task<Avatar>> avatars = new(); readonly HashSet<(int, bool)> warmed = new();
        readonly Dictionary<IntPtr, Actor> actors = new(); readonly HashSet<IntPtr> mine = new();
        readonly Dictionary<IntPtr, IntPtr> ignored = new(); readonly List<Uploaded> uploads = new();
        readonly HashSet<string> seen = new(); float nextClear; bool animatorWorks = true;

        public Swapper() { Read(); }

        void Read()
        {
            set = Settings.Load(Path.Combine(Plugin.Folder, "Settings.txt"));
            overrides = Naming.ReadOverrides(Path.Combine(Plugin.Folder, "Sprite names.txt"));
            for (int j = 0; j <= 12; j++) { var (f, src) = Library.Resolve(Plugin.Folder, j); if (f != null && src == j) Plugin.Say($"Found {Path.GetFileName(f)} in {Naming.Folder(j)}"); }
        }

        public void Reload()
        {
            foreach (var a in actors.Values) if (a.Alive) Restore(a);
            actors.Clear(); ignored.Clear(); avatars.Clear(); warmed.Clear(); mine.Clear();
            foreach (var u in uploads) { foreach (var s in u.Sprites) if (s.s != null) Object.Destroy(s.s); foreach (var t in u.Textures) if (t != null) Object.Destroy(t); }
            uploads.Clear(); Read();
        }

        static void Restore(Actor a) { if (a.Mine == null) return; if (a.Sr != null) { if (a.Original != null) a.Sr.sprite = a.Original; } else a.Img.overrideSprite = null; }

        // ---- Finding characters ---------------------------------------------------------------

        public void Scan()
        {
            if (Time.unscaledTime > nextClear) { nextClear = Time.unscaledTime + 5; ignored.Clear(); try { ReportOtherRenderers(); } catch (Exception e) { Plugin.Problem("renderer report", e); } }
            foreach (var o in Object.FindObjectsOfType(Il2CppType.Of<SpriteRenderer>()))
            {
                var r = o.TryCast<SpriteRenderer>(); if (r == null || actors.ContainsKey(r.Pointer)) continue;
                var s = r.sprite; if (s != null) Consider(r.Pointer, s, r, null);
            }
            foreach (var o in Object.FindObjectsOfType(Il2CppType.Of<Image>()))
            {
                var i = o.TryCast<Image>(); if (i == null || actors.ContainsKey(i.Pointer)) continue;
                var s = i.sprite; if (s != null) Consider(i.Pointer, s, null, i);
            }
        }

        void Consider(IntPtr p, Sprite s, SpriteRenderer sr, Image img)
        {
            if (ignored.TryGetValue(p, out var known) && known == s.Pointer) return;
            var tf = sr != null ? sr.transform : img.transform;
            if (!Identify(s, tf, out var info)) { ignored[p] = s.Pointer; return; }
            var a = new Actor { Sr = sr, Img = img, Ptr = p, Tf = tf }; actors[p] = a; Take(a, s, info);
        }

        bool Identify(Sprite s, Transform tf, out SpriteInfo info)
        {
            var name = s.name ?? ""; string tex = ""; try { var t = s.texture; if (t != null) tex = t.name ?? ""; } catch { }
            bool ok = false; info = default;
            foreach (var (text, i) in overrides)
                if (i.Job > 0 && (name.Contains(text, StringComparison.OrdinalIgnoreCase) || tex.Contains(text, StringComparison.OrdinalIgnoreCase))) { info = i; ok = true; break; }
            if (!ok) ok = Naming.Parse(name, out info);
            if (!ok && Naming.Parse(tex, out info)) { ok = true; Naming.ReadPose(name + " " + tex.Substring(Math.Min(tex.Length, 12)), ref info); }
            if (seen.Count < 4000 && seen.Add(name + "|" + tex)) Record(name, tex, tf, ok, info);
            return ok;
        }

        static void Record(string name, string tex, Transform tf, bool ok, SpriteInfo i)
        {
            try
            {
                var path = ""; for (int n = 0; tf != null && n < 5; n++, tf = tf.parent) path = "/" + tf.name + path;
                var use = !ok ? "not a character" : $"{Naming.Jobs[i.Job - 1]}, {(i.Battle ? "battle" : "map")}, {(i.ActKnown ? i.Act.ToString() : "pose unknown")}, {i.Dir}";
                File.AppendAllText(Path.Combine(Plugin.Folder, "Log", "sprites seen.txt"), $"{name}  |  image: {tex}  |  object: {path}  |  {use}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>If the game ever draws a character some other way, the log should say so.</summary>
        void ReportOtherRenderers()
        {
            foreach (var o in Object.FindObjectsOfType(Il2CppType.Of<MeshRenderer>()))
            {
                var r = o.TryCast<MeshRenderer>(); var m = r != null ? r.sharedMaterial : null; if (m == null || !m.HasProperty("_MainTex")) continue;
                var t = m.mainTexture; if (t == null) continue; var n = t.name ?? "";
                if (Naming.Parse(n, out _) && seen.Add("mesh|" + n)) Plugin.Say($"Note: '{n}' is drawn by a mesh ({r.gameObject.name}), which this version can't replace.");
            }
        }

        void Take(Actor a, Sprite s, SpriteInfo info)
        {
            a.Original = s; a.OriginalPtr = s.Pointer; a.Info = info; a.Changed = true;
            var b = s.bounds; Vector3 c = b.center, e = b.extents; float h = e.y * 2;
            // Measure with the tallest normal pose, so kneeling or lying sprites don't shrink the avatar.
            if (a.RefH <= 0 || (h > a.RefH * 1.01f && info.Act != Act.Attack)) { a.RefH = h; a.RefY = c.y - e.y; a.RefX = c.x; a.Aspect = h > 0 ? e.x / e.y : 1; }
            if (warmed.Add((info.Job, info.Battle))) Load(info.Job);
        }

        Task<Avatar> Load(int job)
        {
            if (avatars.TryGetValue(job, out var t)) return t; var s = set; var root = Plugin.Folder;
            return avatars[job] = Task.Run(() =>
            {
                try { return Library.Load(root, job, s, Plugin.Say); }
                catch (Exception e) { Plugin.Say($"Could not load the avatar for {Naming.Jobs[job - 1]}: {e.Message}"); return null; }
            }).ContinueWith(x =>
            {
                var av = x.Result; if (av == null) return av;
                foreach (var d in new[] { Dir.Down, Dir.Left, Dir.Right, Dir.Up }) { av.Get(Act.Idle, false, d); av.Get(Act.Walk, false, d); }
                foreach (var act in new[] { Act.BattleIdle, Act.Attack, Act.Hurt, Act.Magic, Act.KO, Act.Victory, Act.Weak }) av.Get(act, true, Dir.Left);
                return av;
            });
        }

        // ---- Every frame ----------------------------------------------------------------------

        readonly List<IntPtr> gone = new();

        public void Advance(float dt)
        {
            gone.Clear();
            foreach (var a in actors.Values)
            {
                if (!a.Alive) { gone.Add(a.Ptr); continue; }
                if (!Refresh(a)) { gone.Add(a.Ptr); continue; }
                var t = Load(a.Info.Job); if (!t.IsCompleted || t.Result == null) continue; var av = t.Result;
                if (a.Info.Battle && !a.Info.ActKnown) AskAnimator(a);
                var p = a.Tf.position; var sc = a.Tf.lossyScale; bool flip = (a.Sr != null && a.Sr.flipX) ^ (sc.x < 0);
                bool battle = a.Info.Battle;
                a.Pose.Update(a.Info, a.Changed, a.Img != null ? 0 : p.x, a.Img != null ? 0 : p.y, a.RefH * Math.Abs(sc.y), flip, dt, (x, d) => av.Get(x, battle, d).Length);
                a.Changed = false; Choose(a, av);
            }
            foreach (var p in gone) actors.Remove(p);
            Show();
        }

        /// <summary>Notices when the game switched the sprite. False if it no longer shows a character.</summary>
        bool Refresh(Actor a)
        {
            var cur = a.Current; if (cur == null) return false; var p = cur.Pointer;
            if (p == a.OriginalPtr || p == a.MinePtr || mine.Contains(p)) return true;
            if (!Identify(cur, a.Tf, out var info)) { if (a.Img != null) a.Img.overrideSprite = null; return false; }
            if (info.Job != a.Info.Job || info.Battle != a.Info.Battle) { a.RefH = 0; a.Mine = null; a.MinePtr = IntPtr.Zero; a.Pose = new PoseTracker(); if (a.Img != null) a.Img.overrideSprite = null; }
            Take(a, cur, info); return true;
        }

        void AskAnimator(Actor a)
        {
            if (!animatorWorks) return;
            try
            {
                if (!a.AnimChecked) { a.AnimChecked = true; var c = a.Tf.GetComponentInParent(Il2CppType.Of<Animator>()); a.Anim = c != null ? c.TryCast<Animator>() : null; }
                if (a.Anim == null) return; var infos = a.Anim.GetCurrentAnimatorClipInfo(0); if (infos == null || infos.Length == 0) return;
                var clip = infos[0].clip; if (clip != null && Naming.FindAct(clip.name, out var act)) a.Info.Act = act == Act.Idle ? Act.BattleIdle : act;
            }
            catch (Exception e) { animatorWorks = false; Plugin.Problem("animator names", e); }
        }

        void Choose(Actor a, Avatar av)
        {
            var s = av.Get(a.Pose.Act, a.Info.Battle, a.Pose.Dir); int k = s.FrameAt(a.Pose.Time);
            if (s.Frames[k] == null)
            {
                if (a.Mine != null) return; // keep the last picture until this one is drawn
                s = av.Get(a.Info.Battle ? Act.BattleIdle : Act.Idle, a.Info.Battle, a.Info.Battle ? Dir.Left : Dir.Down); k = 0; if (s.Frames[0] == null) return;
            }
            var sp = GetSprite(a, s, k); if (sp != null) { a.Mine = sp; a.MinePtr = sp.Pointer; }
        }

        public void Show()
        {
            foreach (var a in actors.Values)
            {
                if (a.Mine == null || !a.Alive) continue;
                if (a.Sr != null) { var c = a.Sr.sprite; if (c == null || c.Pointer == a.MinePtr) continue; if (c.Pointer != a.OriginalPtr && !mine.Contains(c.Pointer) && !Refresh(a)) continue; if (a.Mine != null) a.Sr.sprite = a.Mine; }
                else { var c = a.Img.overrideSprite; if (c == null || c.Pointer != a.MinePtr) a.Img.overrideSprite = a.Mine; }
            }
        }

        // ---- Pictures -------------------------------------------------------------------------

        Sprite GetSprite(Actor a, Strip strip, int k)
        {
            var up = strip.Uploaded[k] as Uploaded; if (up == null) { strip.Uploaded[k] = up = new Uploaded(); uploads.Add(up); }
            bool ui = a.Img != null; float h = a.RefH * (a.Info.Battle ? set.BattleSize : set.FieldSize); if (h <= 0) return null;
            var key = ui ? (-1f, a.Aspect, 0f) : (h, a.RefX, a.RefY);
            foreach (var s in up.Sprites) if (s.a == key.Item1 && s.b == key.Item2 && s.c == key.Item3 && s.s != null) return s.s;

            var f = strip.Frames[k]; int S = f.Size; Texture2D tex; Sprite sp;
            if (ui)
            {
                // Menus stretch the picture into a fixed box: give it the original's shape with the avatar filling it.
                int ch = (int)(S * View.Fill * 1.08f), cw = Math.Clamp((int)(ch * a.Aspect), 8, S);
                tex = Upload(f.Cut((S - cw) / 2, (int)(S * (View.Foot - 0.03f)), cw, ch), cw, ch); sp = Make(tex, cw, ch, new Vector2(0.5f, 0.5f), 100);
            }
            else
            {
                float ppu = View.Fill * S / h; tex = up.Textures.Count > 0 && up.Textures[0] != null ? up.Textures[0] : Upload(f.Rgba, f.W, f.H);
                var pivot = new Vector2((S * 0.5f - a.RefX * ppu - f.X) / f.W, (S * View.Foot - a.RefY * ppu - f.Y) / f.H); sp = Make(tex, f.W, f.H, pivot, ppu);
            }
            if (!up.Textures.Contains(tex)) up.Textures.Add(tex);
            up.Sprites.Add((key.Item1, key.Item2, key.Item3, sp)); mine.Add(sp.Pointer); return sp;
        }

        static Sprite Make(Texture2D t, int w, int h, Vector2 pivot, float ppu)
        {
            var s = Sprite.Create(t, new Rect(0, 0, w, h), pivot, ppu, 0, SpriteMeshType.FullRect); s.name = "VRoidAvatar"; s.hideFlags = HideFlags.HideAndDontSave; return s;
        }

        Texture2D Upload(byte[] px, int w, int h)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = set.PixelLook ? FilterMode.Point : FilterMode.Bilinear, name = "VRoidAvatar" };
            if (rawUpload) try { Raw(t, px); } catch (Exception e) { rawUpload = false; Plugin.Problem("fast texture upload, using the slower one", e); }
            if (!rawUpload) Slow(t, px);
            t.Apply(false, true); return t;
        }
        static bool rawUpload = true;
        static unsafe void Raw(Texture2D t, byte[] px) { fixed (byte* p = px) t.LoadRawTextureData((IntPtr)p, px.Length); }
        static void Slow(Texture2D t, byte[] px)
        {
            var c = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32>(px.Length / 4);
            for (int i = 0; i < c.Length; i++) c[i] = new Color32(px[i * 4], px[i * 4 + 1], px[i * 4 + 2], px[i * 4 + 3]); t.SetPixels32(c);
        }
    }
}
