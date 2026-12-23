using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Il2CppInterop.Runtime;
using UnityEngine;
using VRoidFF.Core;
using Object = UnityEngine.Object;
using Renderer = UnityEngine.Renderer;

namespace VRoidFF
{
    /// <summary>Finds the party in battle, whatever kind of renderer the game draws it with, and writes a report of the scene.</summary>
    sealed class BattleFinder
    {
        public struct Found { public Renderer Rd; public Texture Tex; public Act Act; public bool Known; public int Job; }

        readonly Dictionary<IntPtr, (int side, IntPtr entity)> sides = new(); // 1 party, -1 enemy, 0 unknown
        List<float> homes = new(); static bool blocks = true; readonly HashSet<string> reported = new();
        readonly SortedDictionary<int, int> mapParty = new(); int leader; float began = -1, lastSeen; int reports; bool classesWritten;

        // ---- Party members seen on the map ----
        public void SawPartyMember(int order, int job) => mapParty[order] = job;
        public void SawLeader(int job) => leader = job;

        public static Camera BattleCamera() { var cams = Camera.allCameras; for (int i = 0; i < cams.Length; i++) if (cams[i] != null && cams[i].name == "CameraBattle") return cams[i]; return null; }

        public static Texture TextureOf(Renderer r)
        {
            var sr = r.TryCast<SpriteRenderer>(); if (sr != null) { var s = sr.sprite; return s != null ? s.texture : null; }
            if (blocks) try { var t = FromBlock(r); if (t != null) return t; } catch (Exception e) { blocks = false; Plugin.Problem("property blocks", e); }
            var m = r.sharedMaterial; return m != null && m.HasProperty("_MainTex") ? m.mainTexture : null;
        }

        static Texture FromBlock(Renderer r) { if (!r.HasPropertyBlock()) return null; var b = new MaterialPropertyBlock(); r.GetPropertyBlock(b); return b.GetTexture("_MainTex"); }

        public List<Found> Scan()
        {
            var res = new List<Found>(); var cam = BattleCamera(); float now = Time.unscaledTime;
            if (cam == null) { if (began >= 0 && now - lastSeen > 1) { began = -1; sides.Clear(); homes.Clear(); } return res; }
            lastSeen = now; if (began < 0) { began = now; reports = 0; }
            var all = Object.FindObjectsOfType(Il2CppType.Of<Renderer>());
            if (reports < 6 && now - began > new[] { 0.5f, 2, 4, 7, 12, 20 }[reports]) { reports++; try { Report(all, cam); } catch (Exception e) { Plugin.Problem("battle report", e); } }

            var party = new List<(Renderer r, Texture t, IntPtr entity, bool pose, Act act, float size)>();
            foreach (var o in all)
            {
                var r = o.TryCast<Renderer>(); if (r == null || r.name == Swapper.StandInName || (cam.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                var t = TextureOf(r); if (t == null) continue; var name = t.name ?? ""; if (name == "VRoidAvatar") continue;
                var (side, entity) = Side(r.transform); bool pose = Naming.PlainPose(name, out var act); if (side < 0) continue;
                if (side == 0)
                {
                    // No tell-tale component: accept small pose pictures on the party's (right) half of the screen.
                    if (!pose || t.height > 64 || cam.WorldToViewportPoint(r.bounds.center).x < 0.55f) continue;
                    entity = r.transform.Pointer;
                }
                var b = r.bounds.size; party.Add((r, t, entity, pose, act, b.x * b.y));
            }
            foreach (var g in party.GroupBy(x => x.entity))
            {
                var bodies = g.Where(x => x.pose).ToList();
                if (bodies.Count == 0 && now - began > 1.5f) bodies = g.Where(x => !Skip(x.t.name)).OrderByDescending(x => x.size).Take(1).ToList();
                // One object may hold the whole party, or one character in layers: pictures at the same place are the same character.
                var taken = new List<Bounds>();
                foreach (var x in bodies.OrderByDescending(x => x.r.enabled).ThenByDescending(x => x.size))
                {
                    var b = x.r.bounds; if (taken.Any(o => Math.Abs(o.center.y - b.center.y) < b.size.y * 0.3f && Math.Abs(o.center.x - b.center.x) < b.size.y * 0.5f)) continue;
                    taken.Add(b); res.Add(new Found { Rd = x.r, Tex = x.t, Act = x.act, Known = x.pose });
                }
            }
            if (res.Count == 0) return res;
            if (res.Count > homes.Count && res.Count <= 6) homes = res.Select(f => f.Rd.bounds.center.y).OrderByDescending(y => y).ToList(); // the party stands from top to bottom
            var order = Party.Order(DataParty(), mapParty.Values.ToList(), leader);
            for (int i = 0; i < res.Count; i++) { var f = res[i]; int slot = Party.Slot(homes, f.Rd.bounds.center.y); f.Job = slot < order.Count ? order[slot] : 0; res[i] = f; }
            if (reported.Add("order" + string.Join(",", order) + res.Count)) Plugin.Say($"Battle: {res.Count} party members found, classes from top to bottom: {(order.Count == 0 ? "unknown" : string.Join(", ", order.Select(j => Naming.Jobs[j - 1])))}");
            return res;
        }
        static bool Skip(string n) => n.Contains("shadow", StringComparison.OrdinalIgnoreCase) || n.Contains("weapon", StringComparison.OrdinalIgnoreCase) || n.Contains("effect", StringComparison.OrdinalIgnoreCase) || n.Contains("cursor", StringComparison.OrdinalIgnoreCase);

        (int, IntPtr) Side(Transform t)
        {
            var key = t.Pointer; if (sides.TryGetValue(key, out var known)) return known; var res = (0, IntPtr.Zero);
            for (int n = 0; t != null && n < 8; n++, t = t.parent)
            {
                var names = t.name + " " + string.Join(" ", Components(t));
                if (names.Contains("Enemy", StringComparison.OrdinalIgnoreCase) || names.Contains("Monster", StringComparison.OrdinalIgnoreCase)) { res = (-1, t.Pointer); break; }
                if (names.Contains("Player", StringComparison.OrdinalIgnoreCase)) { res = (1, t.Pointer); break; }
            }
            return sides[key] = res;
        }
        static List<string> Components(Transform t)
        {
            var l = new List<string>(); foreach (var c in t.GetComponents(Il2CppType.Of<Component>())) if (c != null) { var n = c.GetIl2CppType().Name; if (n != "Transform") l.Add(n); } return l;
        }

        // ---- The game's own party list, read by name so that a different game version can't break the mod ----
        float nextData; List<int> data; bool dataBroken;
        List<int> DataParty()
        {
            if (dataBroken || Time.unscaledTime < nextData) return data; nextData = Time.unscaledTime + 5;
            try
            {
                const BindingFlags F = BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
                var type = GameTypes().FirstOrDefault(x => x.Name == "UserDataManager"); if (type == null) throw new Exception("no UserDataManager");
                var inst = type.GetMethod("Instance", F, null, Type.EmptyTypes, null)?.Invoke(null, null) ?? type.GetProperty("Instance", F)?.GetValue(null); if (inst == null) return data;
                var get = type.GetMethods(F).FirstOrDefault(x => x.Name == "GetOwnedCharactersClone"); if (get == null) throw new Exception("no GetOwnedCharactersClone");
                var list = get.Invoke(inst, get.GetParameters().Select(p => p.ParameterType == typeof(bool) ? (object)false : null).ToArray()); if (list == null) return data;
                var lt = list.GetType(); int n = (int)lt.GetProperty("Count").GetValue(list); var item = lt.GetProperty("Item"); var r = new List<int>();
                for (int i = 0; i < n && i < 8; i++) { var c = item.GetValue(list, new object[] { i }); r.Add((int)c.GetType().GetProperty("JobId").GetValue(c)); }
                data = r; if (reported.Add("data" + string.Join(",", r))) Plugin.Say("Party classes in the game's data: " + string.Join(", ", r));
            }
            catch (Exception e) { dataBroken = true; Plugin.Say("Could not read the game's party list (" + (e.InnerException ?? e).Message + "), using the map's instead"); }
            return data;
        }
        static IEnumerable<Type> GameTypes()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(x => x.GetName().Name.StartsWith("Assembly-CSharp")))
            { Type[] ts; try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(x => x != null).ToArray(); } foreach (var t in ts) yield return t; }
        }

        // ---- Report ----
        void Report(IEnumerable<Object> all, Camera cam)
        {
            var sb = new StringBuilder(); int n = 0;
            foreach (var o in all)
            {
                var r = o.TryCast<Renderer>(); if (r == null || (cam.cullingMask & (1 << r.gameObject.layer)) == 0 || n++ > 250) continue;
                var t = TextureOf(r); var path = ""; var comps = new List<string>(); int k = 0;
                for (var x = r.transform; x != null && k < 8; x = x.parent, k++) { path = "/" + x.name + path; var c = Components(x); if (c.Count > 0) comps.Add(x.name + ": " + string.Join(",", c)); }
                var v = cam.WorldToViewportPoint(r.bounds.center); var m = r.sharedMaterial;
                var line = $"{r.GetIl2CppType().Name} | {(t == null ? "no image" : $"{t.name} {t.width}x{t.height}")} | {path} | size {r.bounds.size.x:0.00}x{r.bounds.size.y:0.00} at {v.x:0.00},{v.y:0.00} | order {r.sortingOrder} | on {r.enabled} | {(m != null && m.shader != null ? m.shader.name : "")} | {string.Join(" ; ", comps)}";
                if (reported.Add(line)) sb.AppendLine(line);
            }
            File.AppendAllText(Path.Combine(Plugin.Folder, "Log", "battle.txt"), $"--- {DateTime.Now:HH:mm:ss}, report {reports}{Environment.NewLine}{sb}");
            if (classesWritten) return; classesWritten = true;
            // Names of the game's battle classes, which tell a developer how characters are drawn. Written away from the game's main thread.
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var w = new StringBuilder(); const BindingFlags D = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                    foreach (var t in GameTypes().Where(t => !t.IsNested && (System.Text.RegularExpressions.Regex.IsMatch(t.Name, "Battle.*(Player|Unit|Entity|Sprite|Chara|Anim|Actor|Draw|View)") || t.Name is "UserDataManager" or "OwnedCharacterData")))
                    {
                        if (w.Length > 600_000) break;
                        try { w.AppendLine($"{t.FullName} : {t.BaseType?.Name}").AppendLine("  " + string.Join(", ", t.GetProperties(D).Select(p => p.PropertyType.Name + " " + p.Name))).AppendLine("  " + string.Join(", ", t.GetMethods(D).Where(x => !x.IsSpecialName).Select(x => x.Name).Distinct())); } catch { }
                    }
                    File.WriteAllText(Path.Combine(Plugin.Folder, "Log", "game classes.txt"), w.ToString());
                }
                catch (Exception e) { Plugin.Problem("class list", e); }
            });
        }
    }
}
