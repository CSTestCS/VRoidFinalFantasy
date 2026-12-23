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
using Renderer = UnityEngine.Renderer;

namespace VRoidFF
{
    [BepInPlugin("vroid.finalfantasy", "VRoid Final Fantasy", "1.3.0")]
    public sealed class Plugin : BasePlugin
    {
        public static string Folder; static StreamWriter file; static readonly object Gate = new();

        public override void Load()
        {
            Folder = Path.Combine(Paths.GameRootPath, "VRoidAvatars");
            Library.CreateFolders(Folder); Directory.CreateDirectory(Path.Combine(Folder, "Log"));
            try { file = new StreamWriter(Path.Combine(Folder, "Log", "mod log.txt"), false) { AutoFlush = true }; } catch { /* still logs to BepInEx */ }
            Source = Log; Say("VRoid Final Fantasy 1.3.0, Unity " + Application.unityVersion);
            Il2CppInterop.Runtime.Injection.ClassInjector.RegisterTypeInIl2Cpp<Toast>();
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

        Swapper swapper; Toast toast; float nextScan, applyAt = -1; readonly bool[] down = new bool[3]; int percent;

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);

        void Start()
        {
            try { swapper = new Swapper(); toast = gameObject.AddComponent(Il2CppType.Of<Toast>()).TryCast<Toast>(); toast.enabled = false; } catch (Exception e) { Plugin.Problem("start", e); }
            try { Hook(); } catch (Exception e) { Plugin.Problem("before-render hook", e); }
        }

        // Runs after every script's LateUpdate, so the game can't put its own sprite back before drawing.
        // Kept separate so that a Unity version without this event only loses the event.
        [HideFromIl2Cpp] void Hook() => Canvas.add_willRenderCanvases(DelegateSupport.ConvertDelegate<Canvas.WillRenderCanvases>(new Action(BeforeRender)));

        void LateUpdate()
        {
            if (swapper == null) return;
            try
            {
                Keys(); if (Pressed(2, 0x77)) { Plugin.Say("F8: reloading avatars"); swapper.Reload(); }
                if (Time.unscaledTime >= nextScan) { nextScan = Time.unscaledTime + 0.1f; swapper.Scan(); }
                swapper.Advance(Time.deltaTime);
            }
            catch (Exception e) { Plugin.Problem("update", e); }
        }

        [HideFromIl2Cpp] void BeforeRender() { try { swapper?.Show(); } catch (Exception e) { Plugin.Problem("render", e); } }

        // F6 lowers and F7 raises the fidelity. The avatars are redrawn once the player stops pressing.
        [HideFromIl2Cpp] void Keys()
        {
            int step = Pressed(0, 0x75) ? -10 : Pressed(1, 0x76) ? 10 : 0; var path = Path.Combine(Plugin.Folder, "Settings.txt");
            if (step != 0)
            {
                if (applyAt < 0) percent = (int)Math.Round(swapper.Fidelity * 100);
                percent = Math.Clamp(percent + step, 0, 100); applyAt = Time.unscaledTime + 0.7f; if (toast != null) toast.Say("Avatar fidelity: " + percent + "%");
            }
            else if (applyAt >= 0 && Time.unscaledTime > applyAt)
            {
                applyAt = -1; if (percent == (int)Math.Round(swapper.Fidelity * 100)) return;
                Settings.SaveFidelity(path, percent); Plugin.Say("Fidelity set to " + percent + "%"); swapper.Reload();
            }
        }

        [HideFromIl2Cpp] bool Pressed(int slot, int key)
        {
            try
            {
                bool d = (GetAsyncKeyState(key) & 0x8000) != 0, hit = d && !down[slot]; down[slot] = d; if (!hit) return false;
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid); return pid == (uint)Environment.ProcessId;
            }
            catch { return false; }
        }
    }

    /// <summary>The direction the player is holding on the keyboard or a controller.</summary>
    static class Controls
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
        [StructLayout(LayoutKind.Sequential)] struct Pad { public uint Packet; public ushort Buttons; public byte Lt, Rt; public short Lx, Ly, Rx, Ry; }
        [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint i, out Pad p);
        [StructLayout(LayoutKind.Sequential)] struct Joy { public uint Size, Flags, X, Y, Z, R, U, V, Buttons, Number, Pov, R1, R2; }
        [DllImport("winmm.dll")] static extern uint joyGetPosEx(uint id, ref Joy j);

        static readonly Dir[] All = { Dir.Down, Dir.Up, Dir.Left, Dir.Right };
        static readonly int[][] Keys = { new[] { 0x28, 'S', 0x62 }, new[] { 0x26, 'W', 0x68 }, new[] { 0x25, 'A', 0x64 }, new[] { 0x27, 'D', 0x66 } };
        static readonly bool[] was = new bool[5]; static readonly float[] retry = new float[5]; static bool noXinput, noJoy; static Dir current;

        public static Dir Held()
        {
            var now = new bool[5];
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var pid); if (pid != (uint)Environment.ProcessId) return current = Dir.Unknown;
                for (int i = 0; i < 4; i++) foreach (int k in Keys[i]) if ((GetAsyncKeyState(k) & 0x8000) != 0) now[(int)All[i]] = true;
            }
            catch { }
            Pads(now);
            // With two directions held, the newest one leads until it is let go.
            foreach (var d in All) if (now[(int)d] && !was[(int)d]) current = d;
            if (!now[(int)current]) { current = Dir.Unknown; foreach (var d in All) if (now[(int)d]) current = d; }
            Array.Copy(now, was, 5); return current;
        }

        static void Pads(bool[] now)
        {
            bool found = false; float t = Time.unscaledTime;
            // Asking about an unplugged controller is slow, so that is only done every few seconds.
            if (!noXinput) try
            {
                for (uint i = 0; i < 4; i++)
                {
                    if (t < retry[i]) continue; if (XInputGetState(i, out var p) != 0) { retry[i] = t + 3 + i; continue; }
                    found = true; Stick(now, p.Lx / 32768f, p.Ly / 32768f);
                    if ((p.Buttons & 1) != 0) now[(int)Dir.Up] = true; if ((p.Buttons & 2) != 0) now[(int)Dir.Down] = true; if ((p.Buttons & 4) != 0) now[(int)Dir.Left] = true; if ((p.Buttons & 8) != 0) now[(int)Dir.Right] = true;
                }
            }
            catch { noXinput = true; }
            if (found || noJoy || t < retry[4]) return;
            try
            {
                var j = new Joy { Size = (uint)Marshal.SizeOf<Joy>(), Flags = 0xFF }; if (joyGetPosEx(0, ref j) != 0) { retry[4] = t + 3; return; }
                Stick(now, j.X / 32768f - 1, 1 - j.Y / 32768f);
                if (j.Pov <= 35900) now[(int)(j.Pov < 4500 || j.Pov >= 31500 ? Dir.Up : j.Pov < 13500 ? Dir.Right : j.Pov < 22500 ? Dir.Down : Dir.Left)] = true;
            }
            catch { noJoy = true; }
        }
        static void Stick(bool[] now, float x, float y)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(y)) < 0.4f) return;
            now[(int)(Math.Abs(x) > Math.Abs(y) ? x < 0 ? Dir.Left : Dir.Right : y < 0 ? Dir.Down : Dir.Up)] = true;
        }
    }

    /// <summary>A short message in the corner of the screen.</summary>
    public sealed class Toast : MonoBehaviour
    {
        public Toast(IntPtr p) : base(p) { }
        string text = ""; float until; bool broken;
        [HideFromIl2Cpp] public void Say(string s) { text = s; until = Time.unscaledTime + 2.5f; enabled = !broken; }
        void OnGUI()
        {
            if (Time.unscaledTime > until) { enabled = false; return; }
            try { Draw(); } catch (Exception e) { broken = true; enabled = false; Plugin.Problem("on-screen message", e); }
        }
        [HideFromIl2Cpp] void Draw()
        {
            int h = Math.Max(18, Screen.height / 30); var st = new GUIStyle(GUI.skin.label) { fontSize = h };
            var r = new Rect(h, h, Screen.width, h * 2); GUI.color = Color.black; GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), text, st); GUI.color = Color.white; GUI.Label(r, text, st);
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
        // A battle character that isn't a sprite: Rd is the game's own renderer, hidden behind our stand-in Sr.
        public Renderer Rd; public bool IsMesh; public IntPtr TexPtr; public Vector3 Offset; public float LastFound; public bool WasOn = true, Mirrored;
        public bool Alive => IsMesh ? Rd != null && Sr != null : Sr != null || Img != null;
        public Sprite Current { get => Sr != null ? Sr.sprite : Img.sprite; }
    }

    /// <summary>
    /// The game draws battles into a tiny picture (384 x 216) and stretches it over the screen, which turns any detail into
    /// blocks. This enlarges that picture. The game's own art is unaffected, it is simply drawn with more, equal pixels.
    /// </summary>
    sealed class SharpView
    {
        sealed class Target { public RenderTexture Rt; public Camera Cam; public int W, H, NewW, NewH, Fails; public float Ortho, CheckUntil; public bool Off; }
        readonly Dictionary<IntPtr, Target> targets = new(); readonly HashSet<string> told = new(); float nextSearch;
        static void Once(HashSet<string> told, string s) { if (told.Count < 60 && told.Add(s)) Plugin.Say(s); }

        public void Update(IEnumerable<Actor> actors, float fidelity)
        {
            var gone = targets.Where(t => t.Value.Rt == null).Select(t => t.Key).ToList(); foreach (var g in gone) targets.Remove(g);
            int layers = 0; Actor any = null; foreach (var a in actors) if (a.Sr != null) { layers |= 1 << a.Sr.gameObject.layer; any = a; }
            foreach (var t in targets.Values) Check(t);
            if (any == null) return;
            var cams = Camera.allCameras;
            for (int i = 0; i < cams.Length; i++)
            {
                var c = cams[i]; if (c == null || (c.cullingMask & layers) == 0) continue; var rt = c.targetTexture;
                Once(told, $"Camera '{c.name}' ({(any.Info.Battle ? "battle" : "map")}) draws to {(rt == null ? "the screen" : $"'{rt.name}', originally or now {rt.width} x {rt.height}")}; screen {Screen.width} x {Screen.height}");
                if (c.orthographic && c.orthographicSize > 0 && told.Add(any.Info.Battle ? "size battle" : "size map"))
                    Plugin.Say($"A {(any.Info.Battle ? "battle" : "map")} character is about {any.RefH * Math.Abs(any.Tf.lossyScale.y) / (2 * c.orthographicSize) * Screen.height:0} pixels tall on the screen");
                if (rt != null) Enlarge(rt, c, fidelity);
            }
            // The game may attach its small picture only while drawing. Then look for it among all pictures instead.
            if (targets.Count > 0 || !any.Info.Battle || Time.unscaledTime < nextSearch) return; nextSearch = Time.unscaledTime + 1;
            foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<RenderTexture>()))
            {
                var rt = o.TryCast<RenderTexture>(); if (rt == null || !rt.IsCreated()) continue; var n = rt.name ?? "";
                Once(told, $"Picture '{n}' {rt.width} x {rt.height}"); if (rt.height <= 540 && !n.StartsWith("TempBuffer")) Enlarge(rt, null, fidelity);
            }
        }

        void Enlarge(RenderTexture rt, Camera c, float fidelity)
        {
            if (!targets.TryGetValue(rt.Pointer, out var t))
            {
                // Only full-view pictures smaller than the screen; portraits and effects keep their size.
                float shape = (float)rt.width / rt.height / ((float)Screen.width / Screen.height);
                if (rt.height >= Screen.height || rt.height < 120 || shape < 0.7f || shape > 1.4f) return;
                targets[rt.Pointer] = t = new Target { Rt = rt, Cam = c, W = rt.width, H = rt.height };
            }
            if (t.Off || (rt.width == t.NewW && rt.height == t.NewH)) return;
            if (t.NewW != 0 && ++t.Fails > 3) { t.Off = true; Plugin.Say($"The game keeps resetting '{rt.name}', leaving it alone."); return; }
            // Whole multiples keep the game's pixels even; 100% matches the screen exactly.
            float full = (float)Screen.height / t.H, k = fidelity >= 0.995f ? full : Math.Max(1, MathF.Round(1 + (full - 1) * fidelity));
            t.NewW = Math.Min(8192, (int)MathF.Round(t.W * k)); t.NewH = Math.Min(8192, (int)MathF.Round(t.H * k)); if (t.NewH == rt.height) return;
            t.Ortho = c != null ? c.orthographicSize : 0; t.CheckUntil = Time.unscaledTime + 2; t.Cam = c;
            if (Resize(rt, t.NewW, t.NewH)) Plugin.Say($"Game picture '{rt.name}' enlarged from {t.W} x {t.H} to {t.NewW} x {t.NewH}");
            else { t.Off = true; Resize(rt, t.W, t.H); Plugin.Say($"Could not enlarge '{rt.name}', put it back."); }
        }

        // Some cameras choose their zoom from the picture size. If the view jumps by that amount, undo the change.
        void Check(Target t)
        {
            if (t.Off || t.Cam == null || t.NewH == 0 || Time.unscaledTime > t.CheckUntil || t.Ortho <= 0) return;
            float zoom = t.Cam.orthographicSize / t.Ortho, k = (float)t.NewH / t.H; if (k < 1.3f || Math.Abs(zoom / k - 1) > 0.15f) return;
            t.Off = true; Resize(t.Rt, t.W, t.H); Plugin.Say($"Enlarging '{t.Rt.name}' changed the game's zoom, put it back.");
        }

        static bool Resize(RenderTexture rt, int w, int h) { rt.Release(); rt.width = w; rt.height = h; return rt.Create(); }

        public void Undo()
        {
            foreach (var t in targets.Values) if (t.Rt != null && !t.Off && t.NewH != 0 && t.Rt.height == t.NewH && t.NewH != t.H) Resize(t.Rt, t.W, t.H);
            targets.Clear();
        }
    }

    sealed class Swapper
    {
        sealed class Uploaded { public readonly List<(float a, float b, float c, Sprite s)> Sprites = new(); public readonly List<Texture2D> Textures = new(); public long Bytes; public float Used; }

        Settings set; List<(string text, SpriteInfo info)> overrides;
        readonly Dictionary<int, Task<Avatar>> avatars = new(); readonly HashSet<(int, bool)> warmed = new();
        readonly Dictionary<IntPtr, Actor> actors = new(); readonly HashSet<IntPtr> mine = new();
        readonly Dictionary<IntPtr, IntPtr> ignored = new(); readonly List<Uploaded> uploads = new();
        readonly HashSet<string> seen = new(); float nextClear; bool animatorWorks = true;

        public const string StandInName = "VRoid stand-in";
        readonly BattleFinder battle = new(); readonly Dictionary<IntPtr, Actor> madeFor = new(); bool oneForAll, canForceOff = true;
        readonly SharpView view = new(); long uploadedBytes;
        public float Fidelity => set.Fidelity;

        public Swapper() { Read(); }

        void Read()
        {
            set = Settings.Load(Path.Combine(Plugin.Folder, "Settings.txt")); if (Screen.height > 0) set.ScreenHeight = Screen.height; Plugin.Say($"Fidelity {set.Fidelity * 100:0}%, screen height {set.ScreenHeight}");
            oneForAll = Library.OneForAll(Plugin.Folder);
            overrides = Naming.ReadOverrides(Path.Combine(Plugin.Folder, "Sprite names.txt"));
            for (int j = 0; j <= 12; j++) { var (f, src) = Library.Resolve(Plugin.Folder, j); if (f != null && src == j) Plugin.Say($"Found {Path.GetFileName(f)} in {Naming.Folder(j)}"); }
        }

        public void Reload()
        {
            Avatar.StopDrawing(); Library.Forget(); view.Undo();
            foreach (var a in actors.Values) if (a.Alive) Restore(a);
            actors.Clear(); ignored.Clear(); avatars.Clear(); warmed.Clear(); mine.Clear(); madeFor.Clear();
            foreach (var u in uploads) Free(u);
            uploads.Clear(); Read();
        }

        void Free(Uploaded u)
        {
            foreach (var s in u.Sprites) if (s.s != null) { mine.Remove(s.s.Pointer); madeFor.Remove(s.s.Pointer); Object.Destroy(s.s); }
            foreach (var t in u.Textures) if (t != null) Object.Destroy(t);
            u.Sprites.Clear(); u.Textures.Clear(); uploadedBytes -= u.Bytes; u.Bytes = 0;
        }

        /// <summary>HD frames add up: beyond 160 MB, drop the ones that haven't been shown for a while.</summary>
        void SaveMemory()
        {
            if (uploadedBytes < 160L << 20) return;
            foreach (var u in uploads) if (u.Bytes > 0 && Time.unscaledTime - u.Used > 10) Free(u);
        }

        void Restore(Actor a)
        {
            if (a.IsMesh) { if (a.Rd != null) Hide(a, false); if (a.Sr != null) Object.Destroy(a.Sr.gameObject); return; }
            if (a.Mine == null) return; if (a.Sr != null) { if (a.Original != null) a.Sr.sprite = a.Original; } else a.Img.overrideSprite = null;
        }

        // ---- Finding characters ---------------------------------------------------------------

        public void Scan()
        {
            if (set.Hd && set.SharpenGame) try { view.Update(actors.Values, set.Fidelity); } catch (Exception e) { Plugin.Problem("sharper game picture", e); }
            if (Time.unscaledTime > nextClear) { nextClear = Time.unscaledTime + 5; ignored.Clear(); SaveMemory(); try { ReportOtherRenderers(); } catch (Exception e) { Plugin.Problem("renderer report", e); } }
            try { ScanBattle(); } catch (Exception e) { Plugin.Problem("battle characters", e); }
            foreach (var o in Object.FindObjectsOfType(Il2CppType.Of<SpriteRenderer>()))
            {
                var r = o.TryCast<SpriteRenderer>(); if (r == null || actors.ContainsKey(r.Pointer) || r.name == StandInName) continue;
                var s = r.sprite; if (s != null) Consider(r.Pointer, s, r, null);
            }
            foreach (var o in Object.FindObjectsOfType(Il2CppType.Of<Image>()))
            {
                var i = o.TryCast<Image>(); if (i == null || actors.ContainsKey(i.Pointer)) continue;
                var s = i.sprite; if (s != null) Consider(i.Pointer, s, null, i);
            }
        }

        /// <summary>Battle characters. Each gets a sprite of its own in front of the game's hidden one.</summary>
        void ScanBattle()
        {
            foreach (var f in battle.Scan())
            {
                int job = f.Job > 0 ? f.Job : oneForAll ? 1 : 0; if (job == 0 || Library.Resolve(Plugin.Folder, job).vrm == null) continue;
                if (!actors.TryGetValue(f.Rd.Pointer, out var a))
                {
                    var go = new GameObject(StandInName) { layer = f.Rd.gameObject.layer, hideFlags = HideFlags.HideAndDontSave }; var sr = go.AddComponent(Il2CppType.Of<SpriteRenderer>()).TryCast<SpriteRenderer>();
                    sr.sortingLayerID = f.Rd.sortingLayerID; sr.sortingOrder = f.Rd.sortingOrder;
                    actors[f.Rd.Pointer] = a = new Actor { IsMesh = true, Rd = f.Rd, Sr = sr, Ptr = f.Rd.Pointer, Tf = f.Rd.transform, Mirrored = f.Rd.transform.lossyScale.x < 0 };
                }
                a.LastFound = Time.unscaledTime;
                bool changed = a.TexPtr != f.Tex.Pointer; a.TexPtr = f.Tex.Pointer; a.Changed |= changed;
                a.Info = new SpriteInfo { Job = job, Battle = true, Act = f.Act, ActKnown = f.Known, Key = f.Tex.name };
                var b = f.Rd.bounds; float h = b.size.y;
                if (h > a.RefH * 1.01f && f.Act != Act.Attack) { a.RefH = h; a.Offset = new Vector3(b.center.x, b.min.y, b.center.z) - a.Tf.position; }
                if (warmed.Add((job, true))) Load(job);
            }
        }

        // Hides the game's renderer without touching the on/off switch the game itself uses.
        void Hide(Actor a, bool hide)
        {
            if (canForceOff) try { ForceOff(a.Rd, hide); return; } catch (Exception e) { canForceOff = false; Plugin.Problem("hiding the original, using the other way", e); }
            a.Rd.enabled = !hide;
        }
        static void ForceOff(Renderer r, bool off) => r.forceRenderingOff = off;

        void ShowMesh(Actor a)
        {
            if (canForceOff) a.WasOn = a.Rd.enabled; // otherwise 'enabled' is ours
            bool on = a.WasOn && a.Rd.gameObject.activeInHierarchy; if (a.Sr.gameObject.activeSelf != on) a.Sr.gameObject.SetActive(on);
            a.Sr.transform.position = a.Tf.position + a.Offset; a.Sr.flipX = a.Tf.lossyScale.x < 0 != a.Mirrored; // turned around since the battle began
            var m = a.Rd.sharedMaterial; if (m != null && m.HasProperty("_Color")) { var c = m.color; a.Sr.color = new Color(1, 1, 1, c.a); }
            a.Sr.sortingOrder = a.Rd.sortingOrder; if (a.Sr.sprite == null || a.Sr.sprite.Pointer != a.MinePtr) a.Sr.sprite = a.Mine; Hide(a, true);
        }

        void Consider(IntPtr p, Sprite s, SpriteRenderer sr, Image img)
        {
            if (ignored.TryGetValue(p, out var known) && known == s.Pointer) return;
            var tf = sr != null ? sr.transform : img.transform;
            // The game sometimes copies a character we already replaced: carry on from the original picture.
            if (madeFor.TryGetValue(s.Pointer, out var source) && source.Original != null) s = source.Original;
            if (!Identify(s, tf, out var info) || !Wanted(tf, info, sr != null)) { ignored[p] = s.Pointer; return; }
            var a = new Actor { Sr = sr, Img = img, Ptr = p, Tf = tf }; actors[p] = a; Take(a, s, info);
        }

        /// <summary>Skips the hidden copies the minimap keeps of every class, but notes who is in the party.</summary>
        bool Wanted(Transform tf, SpriteInfo info, bool sprite)
        {
            if (!sprite || info.Battle) return true; bool minimap = false;
            for (int n = 0; tf != null && n < 8; n++, tf = tf.parent)
            {
                var name = tf.name; if (name == "FieldMinimapEntity") minimap = true;
                if (name.StartsWith("ResidentPartyEntity")) { try { battle.SawPartyMember(tf.GetSiblingIndex(), info.Job); } catch (Exception e) { Plugin.Problem("party order", e); } break; }
            }
            if (!minimap) battle.SawLeader(info.Job); return !minimap;
        }

        static bool InMenuPortrait(Transform tf) { for (int n = 0; tf != null && n < 5; n++, tf = tf.parent) if (tf.name.StartsWith("chara_rect")) return true; return false; }

        bool Identify(Sprite s, Transform tf, out SpriteInfo info)
        {
            var name = s.name ?? ""; string tex = ""; try { var t = s.texture; if (t != null) tex = t.name ?? ""; } catch { }
            bool ok = false; info = default;
            foreach (var (text, i) in overrides)
                if (i.Job > 0 && (name.Contains(text, StringComparison.OrdinalIgnoreCase) || tex.Contains(text, StringComparison.OrdinalIgnoreCase))) { info = i; ok = true; break; }
            if (!ok) ok = Naming.Parse(name, out info);
            if (!ok && Naming.Parse(tex, out info)) { ok = true; Naming.ReadPose(name, ref info); } // the image name ends in random letters
            // Menu portraits don't say which class they are, which only matters if classes look different.
            if (!ok && oneForAll && Naming.PlainPose(name, out var act) && InMenuPortrait(tf)) { ok = true; info = new SpriteInfo { Job = 1, Battle = true, Act = act, ActKnown = true }; }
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
            info.Key = s.name; a.Original = s; a.OriginalPtr = s.Pointer; a.Info = info; a.Changed = true;
            var b = s.bounds; Vector3 c = b.center, e = b.extents; float h = e.y * 2;
            // Measure with the tallest normal pose, so kneeling or lying sprites don't shrink the avatar.
            if (a.RefH <= 0 || (h > a.RefH * 1.01f && info.Act != Act.Attack)) { a.RefH = h; a.RefY = c.y - e.y; a.RefX = c.x; a.Aspect = h > 0 ? e.x / e.y : 1; }
            if (!warmed.Add((info.Job, info.Battle))) return;
            if (avatars.Count == 0) set.SpritePixels = (int)Math.Clamp(s.rect.height, 32, 64); // decides how large the avatars are drawn
            Load(info.Job);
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
            gone.Clear(); var held = actors.Count > 0 ? Controls.Held() : Dir.Unknown;
            foreach (var a in actors.Values)
            {
                if (!a.Alive) { if (a.IsMesh && a.Sr != null) Object.Destroy(a.Sr.gameObject); gone.Add(a.Ptr); continue; }
                if (!Refresh(a)) { gone.Add(a.Ptr); continue; }
                var t = Load(a.Info.Job); if (!t.IsCompleted || t.Result == null) continue; var av = t.Result;
                if (a.Info.Battle && !a.Info.ActKnown) AskAnimator(a);
                var p = a.Tf.position; var sc = a.Tf.lossyScale; bool flip = (a.Sr != null && a.Sr.flipX) ^ (sc.x < 0);
                bool inBattle = a.Info.Battle;
                a.Pose.Update(a.Info, a.Changed, a.Img != null ? 0 : p.x, a.Img != null ? 0 : p.y, a.RefH * (a.IsMesh ? 1 : Math.Abs(sc.y)), flip, dt, (x, d) => av.Get(x, inBattle, d).Length, a.Img != null ? Dir.Unknown : held);
                var src = a.Pose.Facing.Source; if (src != "" && seen.Add("facing|" + src)) Plugin.Say("Facing on the map follows " + src);
                a.Changed = false; Choose(a, av);
            }
            foreach (var p in gone) actors.Remove(p);
            Show();
        }

        /// <summary>Notices when the game switched the sprite. False if it no longer shows a character.</summary>
        bool Refresh(Actor a)
        {
            if (a.IsMesh) { if (Time.unscaledTime - a.LastFound < 0.6f || !a.Rd.gameObject.activeInHierarchy) return true; Restore(a); return false; }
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
            var s = av.Need(a.Pose.Act, a.Info.Battle, a.Pose.Dir); int k = s.FrameAt(a.Pose.Time);
            for (int j = k; s.Frames[k] == null && j >= 0; j--) if (s.Frames[j] != null) k = j; // still being drawn: use the latest finished one
            if (s.Frames[k] == null)
            {
                if (a.Mine != null) return; // keep the last picture until this one is drawn
                s = av.Need(a.Info.Battle ? Act.BattleIdle : Act.Idle, a.Info.Battle, a.Info.Battle ? Dir.Left : Dir.Down); k = 0; if (s.Frames[0] == null) return;
            }
            var sp = GetSprite(a, s, k); if (sp != null) { a.Mine = sp; a.MinePtr = sp.Pointer; }
        }

        public void Show()
        {
            foreach (var a in actors.Values)
            {
                if (a.Mine == null || !a.Alive) continue;
                if (a.IsMesh) { ShowMesh(a); continue; }
                if (a.Sr != null) { var c = a.Sr.sprite; if (c == null || c.Pointer == a.MinePtr) continue; if (c.Pointer != a.OriginalPtr && !mine.Contains(c.Pointer) && !Refresh(a)) continue; if (a.Mine != null) a.Sr.sprite = a.Mine; }
                else { var c = a.Img.overrideSprite; if (c == null || c.Pointer != a.MinePtr) a.Img.overrideSprite = a.Mine; }
            }
        }

        // ---- Pictures -------------------------------------------------------------------------

        Sprite GetSprite(Actor a, Strip strip, int k)
        {
            var up = strip.Uploaded[k] as Uploaded; if (up == null) { strip.Uploaded[k] = up = new Uploaded(); uploads.Add(up); } up.Used = Time.unscaledTime;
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
            if (!up.Textures.Contains(tex)) { up.Textures.Add(tex); long n = tex.width * tex.height * 4L; if (set.Hd) n = n * 4 / 3; up.Bytes += n; uploadedBytes += n; }
            up.Sprites.Add((key.Item1, key.Item2, key.Item3, sp)); mine.Add(sp.Pointer); if (!a.IsMesh) madeFor[sp.Pointer] = a; return sp;
        }

        static Sprite Make(Texture2D t, int w, int h, Vector2 pivot, float ppu)
        {
            var s = Sprite.Create(t, new Rect(0, 0, w, h), pivot, ppu, 0, SpriteMeshType.FullRect); s.name = "VRoidAvatar"; s.hideFlags = HideFlags.HideAndDontSave; return s;
        }

        Texture2D Upload(byte[] px, int w, int h)
        {
            bool mips = set.Hd; // smaller copies keep HD frames smooth where the game shows them small
            var t = new Texture2D(w, h, TextureFormat.RGBA32, mips) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = set.PixelLook ? FilterMode.Point : mips ? FilterMode.Trilinear : FilterMode.Bilinear, name = "VRoidAvatar" };
            if (rawUpload) try { Raw(t, mips ? Frame.WithMips(px, w, h) : px); } catch (Exception e) { rawUpload = false; Plugin.Problem("fast texture upload, using the slower one", e); }
            if (!rawUpload) Slow(t, px);
            t.Apply(mips && !rawUpload, true); return t;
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
