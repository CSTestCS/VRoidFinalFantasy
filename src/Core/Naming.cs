using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace VRoidFF.Core
{
    public enum Dir { Unknown, Down, Up, Left, Right }

    public struct SpriteInfo { public int Job; public bool Battle, ActKnown; public Act Act; public Dir Dir; /* fixed by the player */ public bool Forced; public string Key; }

    /// <summary>Understands sprite names and animation file names.</summary>
    public static class Naming
    {
        public static readonly string[] Jobs = { "Warrior", "Thief", "Monk", "Red Mage", "White Mage", "Black Mage", "Knight", "Ninja", "Master", "Red Wizard", "White Wizard", "Black Wizard" };
        /// <summary>Folder 0 holds the avatar for every class that has none of its own.</summary>
        public static string Folder(int job) => job == 0 ? "00 Everyone Else" : $"{job:00} {Jobs[job - 1]}";

        // First match wins. A trailing * also accepts longer words ("attack*" matches "attacking").
        static readonly (Act act, string[] words)[] Words =
        {
            (Act.KO, new[] { "ko", "dead", "death*", "die", "dying*", "defeat*", "faint*", "knocked", "down2" }),
            (Act.Weak, new[] { "weak*", "injur*", "kneel*", "crouch*", "tired*", "exhaust*", "pinch", "dying", "near" }),
            (Act.Defend, new[] { "defend*", "defen*", "block*", "guard*", "protect*" }),
            (Act.Attack, new[] { "attack*", "atk", "slash*", "punch*", "kick*", "swing*", "strike*", "stab*", "shoot*", "melee*", "combo*", "hook", "uppercut", "fight" }),
            (Act.Hurt, new[] { "hurt*", "hit", "damage*", "dmg", "impact*", "react*", "reaction*", "flinch*" }),
            (Act.Magic, new[] { "magic*", "cast*", "spell*", "chant*", "abracadabra" }),
            (Act.Item, new[] { "item*", "drink*", "throw*", "use", "potion*" }),
            (Act.Victory, new[] { "victory*", "win", "winner", "cheer*", "danc*", "celebrat*", "fanfare", "joy*", "salsa", "samba", "banzai" }),
            (Act.BattleIdle, new[] { "battle*", "combat*", "ready*", "stance*", "fighting", "fighter", "wait*" }),
            (Act.Run, new[] { "run", "running", "runs", "sprint*", "dash*", "jog*", "escape*" }),
            (Act.Walk, new[] { "walk*", "step*", "move*", "strut*" }),
            (Act.Idle, new[] { "idle*", "stand*", "breath*", "stay*", "normal" }),
        };

        static IEnumerable<string> Tokens(string s) =>
            Regex.Matches(Regex.Replace(s, "([a-z])([A-Z])", "$1 $2"), "[A-Za-z]+").Select(m => m.Value.ToLowerInvariant());

        public static bool FindAct(string name, out Act act)
        {
            var tk = Tokens(name).ToArray();
            // Exact action names always win: "Battle Idle.fbx", "KO.fbx", "Attack.fbx"
            var joined = string.Concat(tk);
            foreach (Act a in Enum.GetValues(typeof(Act))) if (joined.Equals(a.ToString(), StringComparison.OrdinalIgnoreCase)) { act = a; return true; }
            // "Fighting Idle", "Combat Idle" and similar are stances, not attacks.
            foreach (var (a, words) in Words)
                foreach (var w in words)
                    foreach (var t in tk)
                        if (w[^1] == '*' ? t.StartsWith(w.Substring(0, w.Length - 1)) : t == w)
                        {
                            act = a == Act.Attack && t == "fight" && tk.Contains("idle") ? Act.BattleIdle : a;
                            return true;
                        }
            act = Act.Idle; return false;
        }

        // Confirmed by published mods: bc_ff1_p001-012 are battle sprites and mo_ff1_p001-012 are map sprites, one per class.
        static readonly Regex Code = new(@"(?<![a-z])(bc|mo)_ff1_p0*(\d{1,2})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool Parse(string name, out SpriteInfo info)
        {
            info = default; if (string.IsNullOrEmpty(name)) return false;
            var m = Code.Match(name); if (!m.Success) return false;
            int job = int.Parse(m.Groups[2].Value); if (job < 1 || job > 12) return false;
            var rest = name.Substring(m.Index + m.Length); if (rest.Contains("shadow", StringComparison.OrdinalIgnoreCase)) return false;
            info.Job = job; info.Battle = char.ToLowerInvariant(m.Groups[1].Value[0]) == 'b';
            ReadPose(rest, ref info);
            return true;
        }

        public static void ReadPose(string rest, ref SpriteInfo info)
        {
            var tk = Tokens(rest).Where(t => t != "clone").ToArray();
            info.Dir = Dir.Unknown;
            foreach (var t in tk)
            {
                var d = t switch
                {
                    "down" or "front" or "south" or "d" or "f" => Dir.Down,
                    "up" or "back" or "north" or "u" or "b" => Dir.Up,
                    "left" or "west" or "l" or "side" => Dir.Left,
                    "right" or "east" or "r" => Dir.Right,
                    _ => Dir.Unknown
                };
                if (d != Dir.Unknown) info.Dir = d;
            }
            if (info.Battle) info.Dir = Dir.Unknown; // the party always faces the enemy; L and R can mean hands there
            if (!info.Battle && info.Dir == Dir.Unknown && tk.Length > 0 && tk[0] == "default") info.Dir = Dir.Down; // Default_00 is the front view, next to WalkL and WalkB
            info.ActKnown = FindAct(string.Join(" ", tk.Where(t => t is not ("down" or "up"))), out info.Act);
            if (!info.ActKnown) info.Act = info.Battle ? Act.BattleIdle : Act.Idle;
            else if (info.Battle && info.Act == Act.Idle) info.Act = Act.BattleIdle;
        }

        static readonly Regex Plain = new(@"^([A-Za-z]+(?:_[A-Za-z]+)?)_?\d*(\(Clone\))?$", RegexOptions.Compiled);

        /// <summary>
        /// Battle pictures are only called "Default_00", "Down_00" (knocked out) and so on, without a class code.
        /// Only meaningful for something already known to be a party member.
        /// </summary>
        public static bool PlainPose(string name, out Act act, out Dir dir)
        {
            act = Act.BattleIdle; dir = Dir.Unknown; var m = Plain.Match(name ?? ""); if (!m.Success) return false;
            var w = m.Groups[1].Value; if (Regex.IsMatch(w, "shadow|weapon|effect|^wp|cursor|^bg|icon", RegexOptions.IgnoreCase)) return false;
            // The game's own names: "DamageR" and so on face right, for when enemies attack from behind.
            if (Regex.IsMatch(w, "[a-z]R$")) dir = Dir.Right; else if (Regex.IsMatch(w, "[a-z]L$")) dir = Dir.Left; else if (Regex.IsMatch(w, "[a-z]B$")) dir = Dir.Up;
            if (w.StartsWith("Dying", StringComparison.OrdinalIgnoreCase)) { act = Act.Weak; return true; } // on one knee; "Down" is knocked out
            if (w.StartsWith("Skill", StringComparison.OrdinalIgnoreCase)) { act = Act.Magic; return true; }
            if (w.StartsWith("Default", StringComparison.OrdinalIgnoreCase)) return true;
            if (w.StartsWith("Down", StringComparison.OrdinalIgnoreCase)) { act = Act.KO; return true; }
            if (!FindAct(w, out act)) { act = Act.BattleIdle; return false; } if (act == Act.Idle) act = Act.BattleIdle; return true;
        }

        /// <summary>"text in the sprite name = Class, Action, Direction" lines written by the player.</summary>
        public static List<(string text, SpriteInfo info)> ReadOverrides(string path)
        {
            var r = new List<(string, SpriteInfo)>(); if (!File.Exists(path)) return r;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Split('#')[0]; int eq = line.IndexOf('='); if (eq < 1) continue;
                var parts = line.Substring(eq + 1).Split(',').Select(x => x.Trim()).ToArray(); var i = new SpriteInfo { Battle = true, Forced = true };
                foreach (var p in parts)
                {
                    int j = Array.FindIndex(Jobs, x => x.Equals(p, StringComparison.OrdinalIgnoreCase));
                    if (j >= 0) i.Job = j + 1;
                    else if (p.Equals("Map", StringComparison.OrdinalIgnoreCase)) i.Battle = false;
                    else if (Enum.TryParse<Act>(p.Replace(" ", ""), true, out var a) && !int.TryParse(p, out _)) { i.Act = a; i.ActKnown = true; }
                    else if (Enum.TryParse<Dir>(p, true, out var d) && !int.TryParse(p, out _)) i.Dir = d;
                }
                var key = line.Substring(0, eq).Trim(); if (key.Length > 0) r.Add((key, i));
            }
            return r;
        }
    }
}
