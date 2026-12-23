using System;
using System.Collections.Generic;

namespace VRoidFF.Core
{
    /// <summary>
    /// Works out which way a character on the map faces. The game has several clues and none is certain to exist, so a clue
    /// that never changes is not believed: a name that says "front" for every picture must not freeze the avatar.
    /// </summary>
    public sealed class Facing
    {
        Dir firstName, last = Dir.Down; bool nameVaries; int agree, differ; string lastKey;
        // Which direction each picture has been seen with, learned while walking. Used when nothing else is known (cutscenes, talking).
        readonly Dictionary<string, int[]> learned = new(); readonly HashSet<Dir> learnedDirs = new();
        public string Source { get; private set; } = "";

        public static Dir Mirror(Dir d) => d == Dir.Left ? Dir.Right : d == Dir.Right ? Dir.Left : d;

        /// <param name="fromName">Direction in the picture's name, as seen on screen.</param>
        /// <param name="moved">Direction the character moved across the world.</param>
        /// <param name="held">Direction the player is holding, only while the character walks or turns.</param>
        public Dir Update(Dir fromName, Dir moved, Dir held, string key)
        {
            var walking = moved != Dir.Unknown ? moved : held;
            if (walking != Dir.Unknown && key != null && key == lastKey && learned.Count < 500)
            {
                if (!learned.TryGetValue(key, out var v)) learned[key] = v = new int[5];
                if (++v[(int)walking] > 400) for (int i = 0; i < 5; i++) v[i] /= 2; if (v[(int)walking] >= 8) learnedDirs.Add(walking);
            }
            lastKey = key;
            if (fromName != Dir.Unknown)
            {
                if (firstName == Dir.Unknown) firstName = fromName; else if (fromName != firstName) nameVaries = true;
                if (walking != Dir.Unknown) { if (fromName == walking) agree++; else differ++; if (agree + differ > 2000) { agree /= 2; differ /= 2; } }
            }
            if (moved != Dir.Unknown) return Say(moved, "movement");
            if (fromName != Dir.Unknown && nameVaries && differ <= 20 + agree / 2) return Say(fromName, "picture names");
            if (held != Dir.Unknown) return Say(held, "the controls");
            if (learnedDirs.Count > 1 && key != null && learned.TryGetValue(key, out var w))
            {
                int best = 1, sum = 0; for (int i = 1; i < 5; i++) { sum += w[i]; if (w[i] > w[best]) best = i; }
                if (w[best] >= 8 && w[best] >= sum * 0.8f) return Say((Dir)best, "learned pictures");
            }
            return last;
        }
        Dir Say(Dir d, string s) { Source = s; return last = d; }
    }

    /// <summary>Turns what the game shows for one character (sprite names, position) into the animation to play.</summary>
    public sealed class PoseTracker
    {
        public Act Act { get; private set; } = Act.Idle;
        public Dir Dir { get; private set; } = Dir.Down;
        public float Time { get; private set; }
        float clock, movingUntil = -1, lastX, lastY, change1 = -9, change2 = -9, lastSeenAct = -9; bool hasPos, started; Act shown;
        public readonly Facing Facing = new();

        static bool OneShot(Act a) => a is Act.Attack or Act.Magic or Act.Item or Act.Hurt;

        /// <param name="size">Height of the original sprite, in the same unit as x and y.</param>
        /// <param name="mirrored">The game draws this sprite flipped left to right.</param>
        public void Update(SpriteInfo info, bool spriteChanged, float x, float y, float size, bool mirrored, float dt, Func<Act, Dir, float> length, Dir held = Dir.Unknown)
        {
            clock += dt; Time += dt; if (size <= 0) size = 1;
            if (info.Battle) { Battle(info, spriteChanged, length); hasPos = false; return; }

            if (spriteChanged) { change2 = change1; change1 = clock; }
            var moved = Dir.Unknown;
            if (hasPos)
            {
                float dx = x - lastX, dy = y - lastY, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (d > size * 0.0005f && d < size * 2) // larger jumps are teleports, not steps
                {
                    movingUntil = clock + 0.12f;
                    if (Math.Abs(dx) > Math.Abs(dy) * 1.2f) moved = dx < 0 ? Dir.Left : Dir.Right;
                    else if (Math.Abs(dy) > Math.Abs(dx) * 1.2f) moved = dy < 0 ? Dir.Down : Dir.Up;
                }
            }
            lastX = x; lastY = y; hasPos = true;
            bool inPlace = clock - change1 < 0.5f && change1 - change2 < 0.5f;
            var act = info.ActKnown && info.Act is not (Act.Idle or Act.Walk or Act.Run) ? info.Act : clock < movingUntil || inPlace ? Act.Walk : Act.Idle;
            // Held keys only count while the character reacts to them, so moving a menu cursor doesn't turn anyone.
            bool reacts = clock < movingUntil || inPlace || clock - change1 < 0.15f;
            var name = mirrored ? Facing.Mirror(info.Dir) : info.Dir;
            var dir = info.Forced && info.Dir != Dir.Unknown ? name : Facing.Update(name, moved, reacts ? held : Dir.Unknown, info.Key == null ? null : info.Key + (mirrored ? "|m" : ""));
            if (mirrored) dir = Facing.Mirror(dir); // the game flips the picture back
            Set(act, dir, act != Act);
        }

        void Battle(SpriteInfo info, bool changed, Func<Act, Dir, float> length)
        {
            var dir = info.Dir == Dir.Unknown ? Dir.Left : info.Dir; var want = info.Act;
            // The same action again after a pause (a second attack) starts over.
            bool again = OneShot(want) && changed && want == shown && clock - lastSeenAct > 0.25f && Act == want && Time >= length(want, dir);
            bool isNew = want != shown || !started; shown = want; started = true; if (OneShot(want)) lastSeenAct = clock;
            if (isNew && OneShot(want)) { Set(want, dir, true); return; }
            if (again) { Set(want, dir, true); return; }
            // Let a started action finish, even if the game's own short version is already over.
            if (OneShot(Act) && want != Act && want != Act.KO && Time < length(Act, Dir)) return;
            if (OneShot(want) && Act != want) return;
            Set(want, dir, want != Act);
        }

        void Set(Act a, Dir d, bool restart) { Act = a; Dir = d; if (restart) Time = 0; }
    }
}
