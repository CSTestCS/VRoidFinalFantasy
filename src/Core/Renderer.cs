using System;
using System.Numerics;

namespace VRoidFF.Core
{
    public sealed class View
    {
        public int Size = 256;          // output frame is Size x Size
        public float Yaw, Pitch;        // radians; yaw 0 faces the viewer, negative turns to screen-left
        public bool Outline = true, EyesClosed;
        public float HeadScale = 1f, OutlineWidth = 1 / 340f; // outline as a fraction of the frame
        public const float Fill = 0.60f, Foot = 0.16f; // standing height and foot line, as fractions of the frame
    }

    /// <summary>Small software renderer: skins, toon-shades and draws an avatar into an RGBA frame (bottom row first).</summary>
    public static class Renderer
    {
        internal static void Skin(VrmModel m, Prim p, Matrix4x4[] world, bool eyesClosed, ref Vector3[] pos, ref Vector3[] nrm)
        {
            int n = p.Pos.Length; if (pos == null || pos.Length < n) { pos = new Vector3[n]; nrm = new Vector3[n]; }
            Matrix4x4[] jm = null;
            if (p.Skin >= 0)
            {
                var (j, inv) = m.Skins[p.Skin]; jm = new Matrix4x4[j.Length];
                for (int i = 0; i < jm.Length; i++) jm[i] = inv[i] * world[j[i]];
            }
            for (int i = 0; i < n; i++)
            {
                var v = p.Pos[i]; if (eyesClosed && p.BlinkDelta != null) v += p.BlinkDelta[i];
                if (jm == null) { pos[i] = Vector3.Transform(v, world[p.Node]); nrm[i] = Vector3.TransformNormal(p.Nrm[i], world[p.Node]); continue; }
                Vector3 a = default, b = default; float tw = 0;
                for (int k = 0; k < 4; k++)
                {
                    float w = p.Weights[i * 4 + k]; if (w <= 0) continue; tw += w;
                    ref var q = ref jm[p.Joints[i * 4 + k]]; a += Vector3.Transform(v, q) * w; b += Vector3.TransformNormal(p.Nrm[i], q) * w;
                }
                if (tw > 0) { a /= tw; } else { a = v; b = p.Nrm[i]; }
                pos[i] = a; nrm[i] = b;
            }
        }

        static Matrix4x4[] PoseWorld(VrmModel m, IClip clip, float t, float headScale)
        {
            var d = new Quaternion[Humanoid.Count]; var has = new bool[Humanoid.Count];
            float hips = clip.Sample(t, m, d, has);
            for (int b = 0; b < d.Length; b++)
            {
                if (!has[b]) { d[b] = Humanoid.Parent[b] < 0 ? Quaternion.Identity : d[Humanoid.Parent[b]]; continue; }
                if (!m.IsVrm1) d[b] = new Quaternion(-d[b].X, d[b].Y, -d[b].Z, d[b].W); // VRM 0.x avatars face -Z
            }
            var rot = new Quaternion[m.T.Length]; var w = new Matrix4x4[m.T.Length]; int head = m.BoneNode[(int)Bone.Head];
            foreach (int i in m.Order)
            {
                int p = m.NodeParent[i], b = m.NodeBone[i]; var pr = p < 0 ? Quaternion.Identity : rot[p];
                rot[i] = b >= 0 ? Quaternion.Normalize(d[b] * m.RestRot[i]) : Quaternion.Normalize(pr * m.R[i]);
                var local = Quaternion.Normalize(Quaternion.Inverse(pr) * rot[i]);
                w[i] = Matrix4x4.CreateScale(m.S[i] * (i == head ? headScale : 1)) * Matrix4x4.CreateFromQuaternion(local) * Matrix4x4.CreateTranslation(m.T[i]);
                if (p >= 0) w[i] *= w[p];
            }
            // Keep the avatar centred over its feet line; only vertical hip motion is used.
            var h = w[m.BoneNode[0]].Translation;
            var shift = Matrix4x4.CreateTranslation(-h.X, m.HipsHeight * hips - h.Y, -h.Z);
            for (int i = 0; i < w.Length; i++) w[i] *= shift;
            return w;
        }

        public static byte[] Render(VrmModel m, IClip clip, float time, View v)
        {
            const int SS = 2; int N = v.Size * SS; var col = new Vector4[N * N]; var zb = new float[N * N]; Array.Fill(zb, float.MinValue);
            var world = PoseWorld(m, clip, time, v.HeadScale);
            float yaw = v.Yaw + (m.IsVrm1 ? 0 : MathF.PI);
            float k = View.Fill * N / m.Height;
            var view = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateRotationX(v.Pitch) * Matrix4x4.CreateScale(k) * Matrix4x4.CreateTranslation(N / 2f, View.Foot * N, 0);
            var light = Vector3.Normalize(new Vector3(-0.35f, 0.55f, 0.85f));
            Vector3[] wp = null, wn = null;
            foreach (var p in m.Prims)
            {
                Skin(m, p, world, v.EyesClosed, ref wp, ref wn); int n = p.Pos.Length; var mat = p.Mat;
                for (int i = 0; i < n; i++) { wp[i] = Vector3.Transform(wp[i], view); var q = Vector3.TransformNormal(wn[i], view); float l = q.Length(); wn[i] = l > 0 ? q / l : Vector3.UnitZ; }
                var tex = mat.Main; var stex = mat.ShadeTex;
                for (int t = 0; t + 2 < p.Idx.Length; t += 3)
                {
                    int i0 = p.Idx[t], i1 = p.Idx[t + 1], i2 = p.Idx[t + 2]; Vector3 a = wp[i0], b = wp[i1], c = wp[i2];
                    float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X); if (area == 0 || float.IsNaN(area)) continue;
                    bool back = area < 0; if (back && !mat.DoubleSided) continue;
                    int x0 = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f)), x1 = Math.Min(N - 1, (int)MathF.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f));
                    int y0 = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f)), y1 = Math.Min(N - 1, (int)MathF.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f));
                    if (x0 > x1 || y0 > y1) continue;
                    float inv = 1 / area; Vector2 u0 = p.Uv[i0], u1 = p.Uv[i1], u2 = p.Uv[i2];
                    float uvA = Math.Abs((u1.X - u0.X) * (u2.Y - u0.Y) - (u1.Y - u0.Y) * (u2.X - u0.X)) * Math.Abs(inv);
                    int lod = Lod(tex, uvA), slod = Lod(stex, uvA);
                    for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        float w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) * inv, w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) * inv, w2 = 1 - w0 - w1;
                        if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                        float z = a.Z * w0 + b.Z * w1 + c.Z * w2; int o = y * N + x; if (z <= zb[o]) continue;
                        var uv = u0 * w0 + u1 * w1 + u2 * w2;
                        var s = Sample(tex, lod, uv); float al = s.W * mat.Color.W;
                        if (mat.Mask) { if (al < mat.Cutoff) continue; al = 1; } else if (!mat.Blend) al = 1; else if (al < 0.004f) continue;
                        var lit = new Vector3(s.X * mat.Color.X, s.Y * mat.Color.Y, s.Z * mat.Color.Z);
                        if (!mat.Unlit)
                        {
                            var nn = wn[i0] * w0 + wn[i1] * w1 + wn[i2] * w2; if (back) nn = -nn;
                            float d = Vector3.Dot(Vector3.Normalize(nn), light) + mat.ShadeShift, lo = -1 + mat.Toony, hi = 1 - mat.Toony;
                            float f = hi - lo < 1e-4f ? (d > 0 ? 1 : 0) : Math.Clamp((d - lo) / (hi - lo), 0, 1);
                            if (f < 1) { var st = stex == null ? Vector4.One : stex == tex ? s : Sample(stex, slod, uv); lit = Vector3.Lerp(new Vector3(st.X, st.Y, st.Z) * mat.Shade, lit, f); }
                        }
                        if (al >= 0.999f) { col[o] = new Vector4(lit, 1); zb[o] = z; }
                        else { var dst = col[o]; col[o] = new Vector4(lit * al + new Vector3(dst.X, dst.Y, dst.Z) * (1 - al), al + dst.W * (1 - al)); }
                    }
                }
            }
            return Resolve(col, N, SS, v);
        }

        // Colours in 'col' are premultiplied. Adds a thin dark silhouette so the avatar reads against busy backgrounds.
        static byte[] Resolve(Vector4[] col, int N, int ss, View v)
        {
            if (v.Outline)
            {
                // Stamp a disc of ink around every edge pixel of the silhouette. Cost follows the outline, not the frame.
                var ink = new Vector4(0.10f, 0.07f, 0.12f, 1); int r = Math.Max(1, (int)MathF.Round(N * v.OutlineWidth)); var solid = new bool[N * N];
                for (int i = 0; i < solid.Length; i++) solid[i] = col[i].W > 0.5f;
                var inked = new bool[N * N];
                for (int y = r; y < N - r; y++) for (int x = r; x < N - r; x++)
                {
                    int o = y * N + x; if (!solid[o] || (solid[o - 1] && solid[o + 1] && solid[o - N] && solid[o + N])) continue;
                    for (int j = -r; j <= r; j++) for (int i = -r; i <= r; i++)
                    { int q = o + j * N + i; if (i * i + j * j <= r * r + 1 && !solid[q] && !inked[q]) { inked[q] = true; col[q] += ink * (1 - col[q].W); } }
                }
            }
            int S = N / ss; var res = new byte[S * S * 4];
            for (int y = 0; y < S; y++) for (int x = 0; x < S; x++)
            {
                Vector4 c = default; for (int j = 0; j < ss; j++) for (int i = 0; i < ss; i++) c += col[(y * ss + j) * N + x * ss + i];
                c /= ss * ss; int o = (y * S + x) * 4; if (c.W <= 0) continue;
                res[o] = B(c.X / c.W); res[o + 1] = B(c.Y / c.W); res[o + 2] = B(c.Z / c.W); res[o + 3] = B(c.W);
            }
            return res;
        }
        static byte B(float f) => (byte)Math.Clamp(f * 255 + 0.5f, 0, 255);

        static int Lod(Tex t, float uvPerPixel)
        {
            if (t == null) return 0; float texels = uvPerPixel * t.W[0] * t.H[0]; if (!(texels > 1)) return 0;
            return Math.Clamp((int)(0.5f * MathF.Log2(texels) + 0.3f), 0, t.Mip.Length - 1);
        }
        static Vector4 Sample(Tex t, int l, Vector2 uv)
        {
            if (t == null) return Vector4.One; int w = t.W[l], h = t.H[l]; var d = t.Mip[l];
            float u = (uv.X - MathF.Floor(uv.X)) * w - 0.5f, v = (uv.Y - MathF.Floor(uv.Y)) * h - 0.5f; int x = (int)MathF.Floor(u), y = (int)MathF.Floor(v); float fx = u - x, fy = v - y;
            int xa = x < 0 ? w - 1 : Math.Min(x, w - 1), xb = x + 1 >= w ? 0 : x + 1, ya = y < 0 ? h - 1 : Math.Min(y, h - 1), yb = y + 1 >= h ? 0 : y + 1;
            Vector4 P(int px, int py) { int o = (py * w + px) * 4; return new Vector4(d[o], d[o + 1], d[o + 2], d[o + 3]); }
            return Vector4.Lerp(Vector4.Lerp(P(xa, ya), P(xb, ya), fx), Vector4.Lerp(P(xa, yb), P(xb, yb), fx), fy) / 255f;
        }
    }
}
