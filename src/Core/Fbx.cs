using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;

namespace VRoidFF.Core
{
    /// <summary>A pose source. Rotations are world-space changes from the T-pose, for a character facing +Z.</summary>
    public interface IClip
    {
        float Duration { get; }
        /// <param name="rot">One rotation per humanoid bone.</param>
        /// <param name="has">False where the clip doesn't drive the bone (it then follows its parent).</param>
        /// <returns>Hips height as a fraction of the standing hips height.</returns>
        float Sample(float t, VrmModel model, Quaternion[] rot, bool[] has);
    }

    /// <summary>Reads the skeleton animation from a binary Mixamo FBX file.</summary>
    public sealed class FbxClip : IClip
    {
        sealed class Node { public string Name; public List<object> P = new(); public List<Node> C = new(); public Node this[string n] => C.FirstOrDefault(x => x.Name == n); }
        sealed class Curve { public long[] T; public float[] V; }
        sealed class Joint
        {
            public string Name; public Joint Parent; public int Bone = -1, Order;
            public Vector3 T, Rot, Scale = Vector3.One, Pre, Post; public Curve[] TC = new Curve[3], RC = new Curve[3];
            public Quaternion RestW, W; public Vector3 RestP, Pos; public float RestScale, WScale;
        }

        readonly List<Joint> joints = new(); // parents first
        readonly Joint[] byBone = new Joint[Humanoid.Count];
        long start = long.MaxValue, end = long.MinValue;
        Quaternion axis = Quaternion.Identity; float legLength, hipsRest;
        const double Tick = 46186158000.0;
        public float Duration => (float)((end - start) / Tick);

        public static FbxClip Load(string path) => new(File.ReadAllBytes(path));

        FbxClip(byte[] d)
        {
            if (d.Length < 27 || Encoding.ASCII.GetString(d, 0, 18) != "Kaydara FBX Binary")
                throw new InvalidDataException("This is not a binary FBX file. On Mixamo choose Format: 'FBX Binary (.fbx)'.");
            int ver = BitConverter.ToInt32(d, 23); int p = 27; var root = new Node();
            while (p < d.Length) { var n = Read(d, ref p, ver >= 7500, 0); if (n == null) break; root.C.Add(n); }
            Build(root);
        }

        static Node Read(byte[] d, ref int p, bool w, int depth)
        {
            if (depth > 64) throw new InvalidDataException("The FBX file is damaged.");
            long I() { long v; if (w) { v = BitConverter.ToInt64(d, cur); cur += 8; } else { v = BitConverter.ToUInt32(d, cur); cur += 4; } return v; }
            cur = p; long end = I(), np = I(), pl = I(); int nl = d[cur++];
            if (end == 0) { p = cur; return null; }
            if (end > d.Length || end <= p) throw new InvalidDataException("The FBX file is incomplete or damaged.");
            var n = new Node { Name = Encoding.ASCII.GetString(d, cur, nl) }; int q = cur + nl; int body = q + (int)pl;
            // Geometry is by far the biggest part of a "with skin" download, and isn't needed.
            if (n.Name == "Geometry" || n.Name == "Video") { p = (int)end; return n; }
            for (long i = 0; i < np; i++)
            {
                char t = (char)d[q++];
                switch (t)
                {
                    case 'Y': n.P.Add((long)BitConverter.ToInt16(d, q)); q += 2; break;
                    case 'C': n.P.Add((long)d[q]); q += 1; break;
                    case 'I': n.P.Add((long)BitConverter.ToInt32(d, q)); q += 4; break;
                    case 'L': n.P.Add(BitConverter.ToInt64(d, q)); q += 8; break;
                    case 'F': n.P.Add((double)BitConverter.ToSingle(d, q)); q += 4; break;
                    case 'D': n.P.Add(BitConverter.ToDouble(d, q)); q += 8; break;
                    case 'S': case 'R': { int l = BitConverter.ToInt32(d, q); q += 4; n.P.Add(t == 'S' ? Encoding.UTF8.GetString(d, q, l) : null); q += l; break; }
                    case 'f': case 'd': case 'l': case 'i': case 'b':
                    {
                        int cnt = BitConverter.ToInt32(d, q), enc = BitConverter.ToInt32(d, q + 4), cl = BitConverter.ToInt32(d, q + 8); q += 12;
                        int sz = t is 'd' or 'l' ? 8 : t == 'b' ? 1 : 4; if (enc == 0) cl = cnt * sz;
                        var raw = new byte[checked(cnt * sz)];
                        if (enc == 0) Buffer.BlockCopy(d, q, raw, 0, raw.Length);
                        else { using var z = new ZLibStream(new MemoryStream(d, q, cl), CompressionMode.Decompress); int o = 0, g; while (o < raw.Length && (g = z.Read(raw, o, raw.Length - o)) > 0) o += g; }
                        q += cl;
                        Array a = t switch { 'f' => new float[cnt], 'd' => new double[cnt], 'l' => new long[cnt], 'i' => new int[cnt], _ => new byte[cnt] };
                        Buffer.BlockCopy(raw, 0, a, 0, raw.Length); n.P.Add(a); break;
                    }
                    default: throw new InvalidDataException("The FBX file is damaged.");
                }
            }
            p = body;
            while (p < end) { var c = Read(d, ref p, w, depth + 1); if (c == null) break; n.C.Add(c); }
            p = (int)end; return n;
        }
        [ThreadStatic] static int cur;

        static double Num(object o) => o switch { double x => x, long l => l, _ => 0 };
        static Vector3 Vec(Node pr) => new((float)Num(pr.P[4]), (float)Num(pr.P[5]), (float)Num(pr.P[6]));

        void Build(Node root)
        {
            var objs = root["Objects"] ?? throw new InvalidDataException("The FBX file has no objects.");
            var models = new Dictionary<long, Joint>(); var curves = new Dictionary<long, Curve>();
            var curveNodes = new HashSet<long>(); var layers = new HashSet<long>(); var stacks = new HashSet<long>();
            foreach (var o in objs.C)
            {
                if (o.P.Count == 0 || o.P[0] is not long id) continue;
                switch (o.Name)
                {
                    case "Model":
                        var j = new Joint { Name = ((o.P.Count > 1 ? o.P[1] as string : null) ?? "").Split('\0')[0] };
                        foreach (var pr in o["Properties70"]?.C ?? new List<Node>())
                            switch (pr.P[0] as string)
                            {
                                case "Lcl Translation": j.T = Vec(pr); break;
                                case "Lcl Rotation": j.Rot = Vec(pr); break;
                                case "Lcl Scaling": j.Scale = Vec(pr); break;
                                case "PreRotation": j.Pre = Vec(pr); break;
                                case "PostRotation": j.Post = Vec(pr); break;
                                case "RotationOrder": j.Order = (int)Num(pr.P[4]); break;
                            }
                        if (Humanoid.FromMixamo(j.Name, out var b)) j.Bone = (int)b;
                        models[id] = j; break;
                    case "AnimationCurve":
                        var kt = o["KeyTime"]?.P[0] as long[]; var kv = o["KeyValueFloat"]?.P[0]; var vf = kv as float[] ?? (kv as double[])?.Select(x => (float)x).ToArray();
                        if (kt != null && vf != null && kt.Length > 0 && kt.Length == vf.Length) curves[id] = new Curve { T = kt, V = vf };
                        break;
                    case "AnimationCurveNode": curveNodes.Add(id); break;
                    case "AnimationLayer": layers.Add(id); break;
                    case "AnimationStack": stacks.Add(id); break;
                }
            }
            var target = new Dictionary<long, (Joint, bool rot)>(); var nodeLayer = new Dictionary<long, long>(); var layerStack = new Dictionary<long, long>();
            var links = new List<(long c, long n, int axis)>();
            foreach (var c in root["Connections"]?.C ?? new List<Node>())
            {
                if (c.P.Count < 3 || c.P[1] is not long a || c.P[2] is not long bId) continue;
                var prop = c.P.Count > 3 ? c.P[3] as string : null;
                if (models.TryGetValue(a, out var ch) && models.TryGetValue(bId, out var pa)) ch.Parent = pa;
                else if (curveNodes.Contains(a) && layers.Contains(bId)) nodeLayer[a] = bId;
                else if (layers.Contains(a) && stacks.Contains(bId)) layerStack[a] = bId;
                else if (curveNodes.Contains(a) && models.TryGetValue(bId, out var mj)) { if (prop == "Lcl Rotation") target[a] = (mj, true); else if (prop == "Lcl Translation") target[a] = (mj, false); }
                else if (curves.ContainsKey(a) && curveNodes.Contains(bId) && prop != null) links.Add((a, bId, prop.EndsWith("X") ? 0 : prop.EndsWith("Y") ? 1 : 2));
            }
            // A file can hold an empty "Take 001" next to the real animation: use the take with the most keys.
            long Layer(long n) => nodeLayer.TryGetValue(n, out var l) ? l : 0;
            var best = links.Where(l => target.ContainsKey(l.n)).GroupBy(l => Layer(l.n)).OrderByDescending(g => g.Sum(x => curves[x.c].T.Length)).FirstOrDefault();
            if (best == null) throw new InvalidDataException("There is no animation in this FBX file.");
            foreach (var (c, n, ax) in best)
            {
                var (j, rot) = target[n]; var cv = curves[c]; (rot ? j.RC : j.TC)[ax] = cv;
                start = Math.Min(start, cv.T[0]); end = Math.Max(end, cv.T[^1]);
            }
            var done = new HashSet<Joint>();
            void Add(Joint j, int depth) { if (depth > 256) throw new InvalidDataException("The FBX skeleton is damaged."); if (j.Parent != null && !done.Contains(j.Parent)) Add(j.Parent, depth + 1); if (done.Add(j)) joints.Add(j); }
            foreach (var j in models.Values) if (j.Bone >= 0 && byBone[j.Bone] == null) { byBone[j.Bone] = j; Add(j, 0); }
            foreach (var b in new[] { Bone.Hips, Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot, Bone.LeftUpperArm, Bone.RightUpperArm })
                if (byBone[(int)b] == null) throw new InvalidDataException("This FBX doesn't have a Mixamo skeleton (missing " + b + ").");

            int up = 1; foreach (var pr in root["GlobalSettings"]?["Properties70"]?.C ?? new List<Node>()) if (pr.P[0] as string == "UpAxis") up = (int)Num(pr.P[4]);
            if (up == 2) axis = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);

            // Mixamo's T-pose is every joint at its pre-rotation. Joints above the hips keep their own transform.
            foreach (var j in joints)
            {
                bool above = j.Bone < 0 && !IsUnderHips(j);
                Pose(j, above ? j.Rot : Vector3.Zero, j.T); j.RestW = j.W; j.RestP = j.Pos; j.RestScale = j.WScale;
            }
            Vector3 Rp(Bone b) => byBone[(int)b].RestP;
            legLength = Vector3.Distance(Rp(Bone.LeftUpperLeg), Rp(Bone.LeftLowerLeg)) + Vector3.Distance(Rp(Bone.LeftLowerLeg), Rp(Bone.LeftFoot));
            if (!(legLength > 0)) throw new InvalidDataException("The FBX skeleton has no leg length.");
            hipsRest = Rp(Bone.Hips).Y;
        }
        bool IsUnderHips(Joint j) { for (; j != null; j = j.Parent) if (j.Bone == 0) return true; return false; }

        static Quaternion Euler(Vector3 deg, int order)
        {
            const float D = MathF.PI / 180;
            var x = Quaternion.CreateFromAxisAngle(Vector3.UnitX, deg.X * D); var y = Quaternion.CreateFromAxisAngle(Vector3.UnitY, deg.Y * D); var z = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, deg.Z * D);
            return order switch { 1 => y * z * x, 2 => x * z * y, 3 => z * x * y, 4 => y * x * z, 5 => x * y * z, _ => z * y * x };
        }

        void Pose(Joint j, Vector3 rot, Vector3 t)
        {
            var l = Euler(j.Pre, 0) * Euler(rot, j.Order) * Quaternion.Inverse(Euler(j.Post, 0));
            if (j.Parent == null) { j.W = Quaternion.Normalize(axis * l); j.Pos = Vector3.Transform(t, axis); j.WScale = j.Scale.X; }
            else { j.W = Quaternion.Normalize(j.Parent.W * l); j.Pos = j.Parent.Pos + Vector3.Transform(t * j.Parent.WScale, j.Parent.W); j.WScale = j.Parent.WScale * j.Scale.X; }
        }

        static float Eval(Curve c, long t, float def)
        {
            if (c == null) return def; if (t <= c.T[0]) return c.V[0]; if (t >= c.T[^1]) return c.V[^1];
            int i = Array.BinarySearch(c.T, t); if (i >= 0) return c.V[i]; i = ~i;
            float f = (float)((t - c.T[i - 1]) / (double)(c.T[i] - c.T[i - 1])), a = c.V[i - 1], b = c.V[i];
            return a + (b - a) * f;
        }
        static float Wrap(float a) { a %= 360; return a > 180 ? a - 360 : a < -180 ? a + 360 : a; }
        static Quaternion EvalRot(Joint j, long t)
        {
            // Interpolate between neighbouring keys as quaternions: Euler curves jump at +-180 degrees.
            Curve k = j.RC[0] ?? j.RC[1] ?? j.RC[2]; if (k == null) return Euler(j.Rot, j.Order);
            Quaternion At(long x) => Euler(new(Eval(j.RC[0], x, j.Rot.X), Eval(j.RC[1], x, j.Rot.Y), Eval(j.RC[2], x, j.Rot.Z)), j.Order);
            int i = Array.BinarySearch(k.T, t); if (i >= 0) return At(t); i = ~i; if (i == 0 || i >= k.T.Length) return At(t);
            return Quaternion.Slerp(At(k.T[i - 1]), At(k.T[i]), (float)((t - k.T[i - 1]) / (double)(k.T[i] - k.T[i - 1])));
        }

        static Quaternion FromTo(Vector3 a, Vector3 b)
        {
            a = Vector3.Normalize(a); b = Vector3.Normalize(b); float d = Vector3.Dot(a, b);
            if (d > 0.9999f || d < -0.999f) return Quaternion.Identity;
            return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1 + d));
        }
        static readonly (Bone, Bone)[] Limbs = {
            (Bone.LeftUpperArm, Bone.LeftLowerArm), (Bone.LeftLowerArm, Bone.LeftHand), (Bone.RightUpperArm, Bone.RightLowerArm), (Bone.RightLowerArm, Bone.RightHand),
            (Bone.LeftUpperLeg, Bone.LeftLowerLeg), (Bone.LeftLowerLeg, Bone.LeftFoot), (Bone.RightUpperLeg, Bone.RightLowerLeg), (Bone.RightLowerLeg, Bone.RightFoot) };

        public float Sample(float time, VrmModel m, Quaternion[] rot, bool[] has)
        {
            lock (joints)
            {
                long t = start + (long)(Math.Clamp(time, 0, Duration) * Tick);
                foreach (var j in joints)
                {
                    var tr = new Vector3(Eval(j.TC[0], t, j.T.X), Eval(j.TC[1], t, j.T.Y), Eval(j.TC[2], t, j.T.Z));
                    var l = Euler(j.Pre, 0) * EvalRot(j, t) * Quaternion.Inverse(Euler(j.Post, 0));
                    if (j.Parent == null) { j.W = Quaternion.Normalize(axis * l); j.Pos = Vector3.Transform(tr, axis); j.WScale = j.Scale.X; }
                    else { j.W = Quaternion.Normalize(j.Parent.W * l); j.Pos = j.Parent.Pos + Vector3.Transform(tr * j.Parent.WScale, j.Parent.W); j.WScale = j.Parent.WScale * j.Scale.X; }
                }
                for (int b = 0; b < Humanoid.Count; b++)
                { var j = byBone[b]; has[b] = j != null; if (j != null) rot[b] = Quaternion.Normalize(j.W * Quaternion.Inverse(j.RestW)); }
                // Compensate for limbs whose rest direction differs between the two skeletons.
                foreach (var (a, c) in Limbs)
                {
                    var ja = byBone[(int)a]; var jc = byBone[(int)c]; int na = m.BoneNode[(int)a], nc = m.BoneNode[(int)c];
                    if (ja == null || jc == null || na < 0 || nc < 0) continue;
                    var dv = m.RestWorld[nc].Translation - m.RestWorld[na].Translation; if (!m.IsVrm1) dv = new(-dv.X, dv.Y, -dv.Z);
                    rot[(int)a] = rot[(int)a] * FromTo(dv, jc.RestP - ja.RestP);
                }
                float s = m.LegLength / legLength, expect = m.HipsHeight / s, rest = Math.Abs(hipsRest / expect - 1) < 0.15f ? hipsRest : expect;
                return (m.HipsHeight + s * (byBone[0].Pos.Y - rest)) / m.HipsHeight;
            }
        }
    }
}
