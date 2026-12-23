using System;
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
    /// <summary>
    /// The picture on one of the game's battle panels. The game draws a fighter as a flat mesh and changes its texture for every pose.
    /// The avatar goes onto that same mesh, so the game keeps deciding where it stands, what covers it, and how it flashes or fades.
    /// </summary>
    static class Panel
    {
        const string Main = "_MainTex";
        static MaterialPropertyBlock block; static MaterialPropertyBlock Block => block ??= new MaterialPropertyBlock();
        static bool blocks = true; // some games lack parts of Unity they don't use themselves

        /// <summary>What the panel shows now, and whether that is set for this panel alone or on its material.</summary>
        public static Texture Get(Renderer r, out bool own)
        {
            own = false;
            if (blocks) try { if (r.HasPropertyBlock()) { r.GetPropertyBlock(Block); var t = Block.GetTexture(Main); if (t != null) { own = true; return t; } } } catch (Exception e) { blocks = false; Plugin.Problem("property blocks", e); }
            var m = r.sharedMaterial; return m != null && m.HasProperty(Main) ? m.mainTexture : null;
        }

        /// <summary>Changes the picture in the same place the game itself put it.</summary>
        public static void Set(Renderer r, Texture t, bool own)
        {
            if (own) { r.GetPropertyBlock(Block); Block.SetTexture(Main, t); r.SetPropertyBlock(Block); }
            else { var m = r.sharedMaterial; if (m != null) m.mainTexture = t; }
        }
    }

    /// <summary>Finds the party in battle: every fighter is an object with the game's BattlePlayerEntity on it.</summary>
    sealed class BattleFinder
    {
        public struct Found { public Renderer Rd; public int Job; }

        sealed class Fighter { public Renderer Body; public Component Entity; public int Job; }
        readonly Dictionary<IntPtr, Fighter> known = new(); // by renderer; null = not a party member
        readonly HashSet<string> reported = new(); readonly SortedDictionary<int, int> mapParty = new(); int leader; float began = -1, lastSeen; int reports;

        // ---- Party members seen on the map ----
        public void SawPartyMember(int order, int job) => mapParty[order] = job;
        public void SawLeader(int job) => leader = job;

        static bool InBattle() { var cams = Camera.allCameras; for (int i = 0; i < cams.Length; i++) if (cams[i] != null && cams[i].name == "CameraBattle") return true; return false; }

        public List<Found> Scan()
        {
            var res = new List<Found>(); float now = Time.unscaledTime;
            if (!InBattle()) { if (began >= 0 && now - lastSeen > 1) { began = -1; known.Clear(); } return res; }
            lastSeen = now; if (began < 0) { began = now; reports = 0; }
            var all = Object.FindObjectsOfType(Il2CppType.Of<MeshRenderer>());
            if (reports < 6 && now - began > new[] { 2f, 5, 8, 12, 18, 25 }[reports]) { reports++; try { Report(all); } catch (Exception e) { Plugin.Problem("battle report", e); } }

            var party = new List<Fighter>();
            foreach (var o in all)
            {
                var r = o.TryCast<Renderer>(); if (r == null) continue;
                if (!known.TryGetValue(r.Pointer, out var f)) known[r.Pointer] = f = Look(r);
                if (f != null && f.Body != null && f.Entity != null) party.Add(f);
            }
            if (party.Count == 0) return res;
            foreach (var f in party) if (f.Job == 0) f.Job = JobOf(f.Entity);
            if (party.Any(f => f.Job == 0))
            {
                // Fall back on where they stand: the party lines up from top to bottom.
                var order = Party.Order(DataParty(), mapParty.Values.ToList(), leader); int i = 0;
                foreach (var f in party.OrderByDescending(x => x.Body.bounds.center.y)) { if (f.Job == 0 && party.Count == order.Count) f.Job = order[i]; i++; }
            }
            foreach (var f in party) res.Add(new Found { Rd = f.Body, Job = f.Job });
            var who = string.Join(", ", party.Select(f => f.Job == 0 ? "unknown" : Naming.Jobs[f.Job - 1])); if (reported.Add("party" + who)) Plugin.Say($"Battle: {party.Count} party members: {who}");
            return res;
        }

        /// <summary>The body is BattlePlayer/CharaObject/Mesh. Shadow, weapon and shield are other panels of the same fighter.</summary>
        static Fighter Look(Renderer r)
        {
            var t = r.transform; var p = t.parent; if (t.name != "Mesh" || p == null || p.name != "CharaObject") return null;
            for (int n = 0; p != null && n < 5; n++, p = p.parent)
                foreach (var c in p.GetComponents(Il2CppType.Of<Component>())) if (c != null && c.GetIl2CppType().Name == "BattlePlayerEntity") return new Fighter { Body = r, Entity = c };
            return null;
        }

        // ---- The game's own data, read by name so that a different game version can't break the mod ----
        const BindingFlags F = BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
        static PropertyInfo jobId; static ConstructorInfo entity; static bool entityBroken;
        static int JobOf(Component c)
        {
            if (entityBroken) return 0;
            try
            {
                if (jobId == null)
                {
                    var type = GameTypes().FirstOrDefault(x => x.Name == "BattlePlayerEntity") ?? throw new Exception("no BattlePlayerEntity");
                    entity = type.GetConstructor(new[] { typeof(IntPtr) }); jobId = type.GetProperty("JobId", F) ?? throw new Exception("no JobId");
                }
                int j = (int)jobId.GetValue(entity.Invoke(new object[] { c.Pointer })); return j >= 1 && j <= 12 ? j : 0;
            }
            catch (Exception e) { entityBroken = true; Plugin.Say("Could not ask a fighter for its class (" + (e.InnerException ?? e).Message + "), using the party order"); return 0; }
        }

        float nextData; List<int> data; bool dataBroken;
        List<int> DataParty()
        {
            if (dataBroken || Time.unscaledTime < nextData) return data; nextData = Time.unscaledTime + 5;
            try
            {
                var type = GameTypes().FirstOrDefault(x => x.Name == "UserDataManager"); if (type == null) throw new Exception("no UserDataManager");
                var inst = type.GetMethod("Instance", F, null, Type.EmptyTypes, null)?.Invoke(null, null) ?? type.GetProperty("Instance", F)?.GetValue(null); if (inst == null) return data;
                var get = type.GetMethods(F).FirstOrDefault(x => x.Name == "GetOwnedCharactersClone"); if (get == null) throw new Exception("no GetOwnedCharactersClone");
                var list = get.Invoke(inst, get.GetParameters().Select(p => p.ParameterType == typeof(bool) ? (object)false : null).ToArray()); if (list == null) return data;
                var lt = list.GetType(); int n = (int)lt.GetProperty("Count").GetValue(list); var item = lt.GetProperty("Item"); var r = new List<int>();
                for (int i = 0; i < n && i < 8; i++) { var c = item.GetValue(list, new object[] { i }); r.Add((int)c.GetType().GetProperty("JobId").GetValue(c)); }
                data = r;
            }
            catch (Exception e) { dataBroken = true; Plugin.Say("Could not read the game's party list (" + (e.InnerException ?? e).Message + "), using the map's instead"); }
            return data;
        }
        static IEnumerable<Type> GameTypes()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(x => x.GetName().Name.StartsWith("Assembly-CSharp")))
            { Type[] ts; try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(x => x != null).ToArray(); } foreach (var t in ts) yield return t; }
        }

        /// <summary>Everything drawn for the party, for finding problems.</summary>
        void Report(IEnumerable<Object> all)
        {
            var sb = new StringBuilder();
            foreach (var o in all)
            {
                var r = o.TryCast<Renderer>(); if (r == null) continue; var path = ""; int k = 0; for (var x = r.transform; x != null && k < 8; x = x.parent, k++) path = "/" + x.name + path;
                if (!path.Contains("PlayerParty")) continue; var t = Panel.Get(r, out bool own); var b = r.bounds; var tf = r.transform; var m = r.sharedMaterial; string mesh = "";
                try
                {
                    var f = r.GetComponent(Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>(); var s = f != null ? f.sharedMesh : null;
                    if (s != null) { mesh = $"mesh {s.bounds.size.x:0.##}x{s.bounds.size.y:0.##}x{s.bounds.size.z:0.##}"; if (s.isReadable) { var uv = s.uv; var l = new List<string>(); for (int i = 0; i < uv.Length && i < 6; i++) l.Add($"{uv[i].x:0.###},{uv[i].y:0.###}"); mesh += " uv " + string.Join(" ", l); } }
                }
                catch (Exception e) { mesh = e.GetType().Name; }
                var line = $"{(t == null ? "no image" : $"{t.name} {t.width}x{t.height}")} ({(own ? "panel" : "material")}) | {path} | size {b.size.x:0.0}x{b.size.y:0.0}x{b.size.z:0.0} at {b.center.x:0.0},{b.center.y:0.0},{b.center.z:0.00} | object at {tf.position.x:0.0},{tf.position.y:0.0},{tf.position.z:0.00} scale {tf.lossyScale.x:0.##},{tf.lossyScale.y:0.##} turned {tf.eulerAngles.x:0},{tf.eulerAngles.y:0},{tf.eulerAngles.z:0} | {mesh} | on {r.enabled} | queue {(m != null ? m.renderQueue : 0)}";
                if (reported.Add(line)) sb.AppendLine(line);
            }
            File.AppendAllText(Path.Combine(Plugin.Folder, "Log", "battle.txt"), $"--- {DateTime.Now:HH:mm:ss}, report {reports}{Environment.NewLine}{sb}");
        }
    }
}
