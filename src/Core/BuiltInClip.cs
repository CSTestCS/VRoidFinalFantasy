using System;
using System.Numerics;

namespace VRoidFF.Core
{
    public enum Act { Idle, Walk, Run, BattleIdle, Attack, Magic, Item, Defend, Hurt, Weak, KO, Victory }

    /// <summary>Simple hand-made motions, used for every action that has no Mixamo file.</summary>
    public sealed class BuiltInClip : IClip
    {
        readonly Act act; public BuiltInClip(Act a) { act = a; }
        public float Duration => act switch { Act.Idle or Act.BattleIdle or Act.Weak => 2f, Act.Walk => 0.9f, Act.Run => 0.6f, Act.Victory => 1f, Act.Hurt => 0.5f, Act.Defend => 1f, _ => 0.8f };

        static Quaternion X(float d) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, d * MathF.PI / 180);
        static Quaternion Y(float d) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, d * MathF.PI / 180);
        static Quaternion Z(float d) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, d * MathF.PI / 180);
        static float Mix(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0, 1);

        public float Sample(float t, VrmModel m, Quaternion[] rot, bool[] has)
        {
            var q = new Quaternion[Humanoid.Count]; Array.Fill(q, Quaternion.Identity); Array.Fill(has, true);
            float u = t / Duration, w = MathF.Sin(u * 2 * MathF.PI), hips = 1;
            // forward = degrees the arm is swung forward from hanging, spread = degrees away from the body, elbow = bend
            void Arm(bool left, float forward, float spread, float elbow)
            {
                int s = left ? 1 : -1; int b = (int)(left ? Bone.LeftUpperArm : Bone.RightUpperArm);
                q[b] = X(-forward) * Z(-s * (90 - spread)); q[b + 1] = Y(-s * elbow);
                int f = (int)(left ? Bone.LeftIndex1 : Bone.RightIndex1); for (int i = f; i < f + 12; i++) q[i] = Z(-s * 25);
            }
            void Leg(bool left, float forward, float knee, float spread = 0)
            {
                int b = (int)(left ? Bone.LeftUpperLeg : Bone.RightUpperLeg);
                q[b] = X(-forward) * Z(left ? spread : -spread); q[b + 1] = X(knee); q[b + 2] = X(forward - knee);
            }
            void Set(Bone b, Quaternion r) => q[(int)b] = r;

            switch (act)
            {
                case Act.Idle:
                    Arm(true, 3 + w, 14 + w, 12); Arm(false, 3 + w, 14 + w, 12); Set(Bone.Chest, X(1.2f * w)); Leg(true, 0, 0, 2); Leg(false, 0, 0, 2); break;
                case Act.Walk:
                case Act.Run:
                {
                    float a = act == Act.Run ? 42 : 27, el = act == Act.Run ? 75 : 22; float c = MathF.Cos(u * 2 * MathF.PI);
                    Leg(true, a * w + 4, Mix(6, act == Act.Run ? 80 : 48, c)); Leg(false, -a * w + 4, Mix(6, act == Act.Run ? 80 : 48, -c));
                    Arm(true, -a * w, 12, el); Arm(false, a * w, 12, el); Set(Bone.Spine, X(act == Act.Run ? 10 : 3) * Y(5 * w));
                    hips = 0.985f - 0.02f * MathF.Abs(w); break;
                }
                case Act.BattleIdle:
                    Leg(true, 22, 30, 8); Leg(false, -8, 26, 8); hips = 0.945f + 0.008f * w; Set(Bone.Spine, X(6 + w));
                    Arm(true, 28 + 2 * w, 22, 75); Arm(false, 20 + 2 * w, 24, 80); Set(Bone.Neck, X(-4)); break;
                case Act.Attack:
                {
                    float up = u < 0.35f ? u / 0.35f : 1, dn = u < 0.35f ? 0 : (u - 0.35f) / 0.25f;
                    float arm = dn > 0 ? Mix(165, 45, dn) : Mix(20, 165, up);
                    Leg(true, Mix(15, 40, dn), Mix(25, 40, dn), 6); Leg(false, Mix(-5, -28, dn), 15, 6); hips = Mix(0.96f, 0.9f, dn);
                    Arm(false, arm, 14, Mix(70, 10, dn)); Arm(true, Mix(30, -25, dn), 25, 50); Set(Bone.Spine, X(Mix(-10, 18, dn)) * Y(Mix(-15, 20, dn))); break;
                }
                case Act.Magic:
                    Leg(true, 8, 14, 7); Leg(false, -4, 12, 7); hips = 0.985f; { float r = Mix(20, 150, u / 0.4f); Arm(true, r, 28 + 2 * w, 15); Arm(false, r, 28 + 2 * w, 15); }
                    Set(Bone.Spine, X(-6)); Set(Bone.Neck, X(-10)); break;
                case Act.Item:
                    Arm(false, Mix(10, 140, u / 0.4f), 12, 25); Arm(true, 5, 16, 20); Leg(true, 6, 8, 4); Leg(false, -2, 6, 4); hips = 0.99f; Set(Bone.Neck, X(-8)); break;
                case Act.Defend:
                    Leg(true, 30, 45, 8); Leg(false, -5, 42, 8); hips = 0.88f; Arm(true, 62, 5, 105); Arm(false, 58, 5, 105); Set(Bone.Spine, X(14)); Set(Bone.Neck, X(6)); break;
                case Act.Hurt:
                {
                    float k = MathF.Sin(MathF.PI * Math.Clamp(u, 0, 1)); Set(Bone.Spine, X(-18 * k)); Set(Bone.Neck, X(-14 * k)); Arm(true, 35 * k, 30, 45); Arm(false, 35 * k, 30, 45);
                    Leg(true, 18 * k, 22 * k, 6); Leg(false, -12 * k, 14 * k, 6); hips = 1 - 0.025f * k; break;
                }
                case Act.Weak:
                    // down on one knee
                    Leg(true, 88, 92, 6); Leg(false, 2, 92, 6); q[(int)Bone.RightFoot] = X(20); hips = 0.56f; Set(Bone.Spine, X(20 + 2 * w)); Set(Bone.Neck, X(16)); Arm(true, 45, 12, 40); Arm(false, 15, 10, 15); break;
                case Act.KO:
                {
                    float k = Math.Clamp(u / 0.7f, 0, 1); k *= k; Set(Bone.Hips, X(-88 * k)); hips = Mix(1, 0.13f, k); Arm(true, 0, Mix(15, 40, k), 15); Arm(false, 0, Mix(15, 50, k), 15); Leg(true, 0, 0, 5); Leg(false, 14 * k, 26 * k, 6); break;
                }
                case Act.Victory:
                {
                    float j = MathF.Abs(w); Arm(false, 170, 18, 12 + 10 * j); Arm(true, 10, 32, 80); hips = 1 + 0.05f * j; Leg(true, 4, 14 * j, 4); Leg(false, 4, 14 * j, 4); Set(Bone.Neck, X(-6)); break;
                }
            }
            for (int b = 0; b < q.Length; b++) rot[b] = Humanoid.Parent[b] < 0 ? q[b] : rot[Humanoid.Parent[b]] * q[b];
            return hips;
        }
    }
}
