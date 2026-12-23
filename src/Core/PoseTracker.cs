using System;

namespace VRoidFF.Core
{
    /// <summary>Turns what the game shows for one character (sprite names, position) into the animation to play.</summary>
    public sealed class PoseTracker
    {
        public Act Act { get; private set; } = Act.Idle;
        public Dir Dir { get; private set; } = Dir.Down;
        public float Time { get; private set; }
        float clock, movingUntil = -1, lastX, lastY, change1 = -9, change2 = -9, lastSeenAct = -9; bool hasPos, started; Act shown;
        Dir walked = Dir.Down;

        static bool OneShot(Act a) => a is Act.Attack or Act.Magic or Act.Item or Act.Hurt;

        /// <param name="size">Height of the original sprite, in the same unit as x and y.</param>
        /// <param name="mirrored">The game draws this sprite flipped left to right.</param>
        public void Update(SpriteInfo info, bool spriteChanged, float x, float y, float size, bool mirrored, float dt, Func<Act, Dir, float> length)
        {
            clock += dt; Time += dt; if (size <= 0) size = 1;
            if (info.Battle) { Battle(info, spriteChanged, length); hasPos = false; return; }

            if (spriteChanged) { change2 = change1; change1 = clock; }
            if (hasPos)
            {
                float dx = x - lastX, dy = y - lastY, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (d > size * 0.0005f && d < size * 2) // larger jumps are teleports, not steps
                {
                    movingUntil = clock + 0.12f;
                    if (Math.Abs(dx) > Math.Abs(dy) * 1.2f) walked = dx < 0 ? Dir.Left : Dir.Right;
                    else if (Math.Abs(dy) > Math.Abs(dx) * 1.2f) walked = dy < 0 ? Dir.Down : Dir.Up;
                }
            }
            lastX = x; lastY = y; hasPos = true;
            bool inPlace = clock - change1 < 0.5f && change1 - change2 < 0.5f;
            var act = info.ActKnown && info.Act is not (Act.Idle or Act.Walk or Act.Run) ? info.Act : clock < movingUntil || inPlace ? Act.Walk : Act.Idle;
            var dir = info.Dir != Dir.Unknown ? info.Dir : !mirrored ? walked : walked == Dir.Left ? Dir.Right : walked == Dir.Right ? Dir.Left : walked;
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
