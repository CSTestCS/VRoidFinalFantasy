using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace VRoidFF.Core
{
    public sealed class Tex
    {
        public int[] W, H; public byte[][] Mip; // RGBA

        public static Tex Decode(byte[] data, int limit)
        {
            var img = StbImageSharp.ImageResult.FromMemory(data, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            var ws = new List<int> { img.Width }; var hs = new List<int> { img.Height };
            var ms = new List<byte[]> { img.Data };
            while (ws[^1] > 1 && hs[^1] > 1)
            {
                int w = ws[^1], h = hs[^1], nw = w / 2, nh = h / 2; var s = ms[^1]; var d = new byte[nw * nh * 4];
                for (int y = 0; y < nh; y++) for (int x = 0; x < nw; x++)
                {
                    int a = (y * 2 * w + x * 2) * 4, b = a + 4, c = a + w * 4, e = c + 4, o = (y * nw + x) * 4;
                    int al = s[a + 3] + s[b + 3] + s[c + 3] + s[e + 3];
                    for (int k = 0; k < 3; k++)
                        d[o + k] = al == 0 ? (byte)((s[a + k] + s[b + k] + s[c + k] + s[e + k]) / 4)
                            : (byte)((s[a + k] * s[a + 3] + s[b + k] * s[b + 3] + s[c + k] * s[c + 3] + s[e + k] * s[e + 3]) / al);
                    d[o + 3] = (byte)(al / 4);
                }
                ws.Add(nw); hs.Add(nh); ms.Add(d);
            }
            // Levels far finer than the drawn frame are practically never sampled: don't keep them.
            int skip = 0; while (skip < ms.Count - 1 && Math.Max(ws[skip], hs[skip]) > limit) skip++;
            return new Tex { W = ws.Skip(skip).ToArray(), H = hs.Skip(skip).ToArray(), Mip = ms.Skip(skip).ToArray() };
        }
    }

    public sealed class Mat
    {
        public string Name = "";
        public Vector4 Color = Vector4.One; public Vector3 Shade = Vector3.One;
        public Tex Main, ShadeTex;
        public float Cutoff = 0.5f, ShadeShift = -0.05f, Toony = 0.9f;
        public bool Mask, Blend, DoubleSided, Unlit; public int Queue;
        public Vector2 UvOffset, UvScale = Vector2.One;
    }

    public sealed class Prim
    {
        public Mat Mat; public int Node, Skin = -1;
        public Vector3[] Pos, Nrm; public Vector2[] Uv;
        public int[] Joints; public float[] Weights; public int[] Idx;
        public Vector3[] BlinkDelta;
    }

    public sealed class VrmModel
    {
        public string Title = "";
        public bool IsVrm1;
        public int[] NodeParent; public int[] Order;
        public Vector3[] T, S; public Quaternion[] R;
        public Matrix4x4[] RestWorld; public Quaternion[] RestRot;
        public int[] BoneNode = new int[Humanoid.Count];
        public int[] NodeBone;
        public List<Prim> Prims = new();
        public (int[] joints, Matrix4x4[] inv)[] Skins;
        public float Height, HipsHeight, LegLength, Floor;

        JsonElement root; byte[][] buffers;

        int texLimit;
        public static VrmModel Load(string path, int textureLimit = 512) => Load(File.ReadAllBytes(path), textureLimit);

        public static VrmModel Load(byte[] d, int textureLimit)
        {
            if (d.Length < 20 || BitConverter.ToUInt32(d, 0) != 0x46546C67)
                throw new InvalidDataException("This is not a VRM file. Export your avatar from VRoid Studio with 'Export as VRM'.");
            int p = 12; string json = null; byte[] bin = Array.Empty<byte>();
            while (p + 8 <= d.Length)
            {
                int len = BitConverter.ToInt32(d, p); uint type = BitConverter.ToUInt32(d, p + 4); p += 8;
                if (len < 0 || p + len > d.Length) throw new InvalidDataException("The VRM file is incomplete or damaged.");
                if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(d, p, len);
                else if (type == 0x004E4942 && bin.Length == 0) { bin = new byte[len]; Buffer.BlockCopy(d, p, bin, 0, len); }
                p += len;
            }
            if (json == null) throw new InvalidDataException("The VRM file is incomplete or damaged.");
            using var doc = JsonDocument.Parse(json);
            var m = new VrmModel { root = doc.RootElement, buffers = new[] { bin }, texLimit = textureLimit };
            m.Build();
            m.buffers = null; m.root = default;
            return m;
        }

        // ---- JSON helpers -------------------------------------------------------------------
        static bool G(JsonElement e, string n, out JsonElement v)
        { v = default; return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out v) && v.ValueKind != JsonValueKind.Null; }
        static int I(JsonElement e, string n, int def) => G(e, n, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : def;
        static float F(JsonElement e, string n, float def) => G(e, n, out var v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : def;
        static string Str(JsonElement e, string n) => G(e, n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        static float[] Fs(JsonElement e, string n) => G(e, n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray() : null;
        static JsonElement[] Arr(JsonElement e, string n) => G(e, n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
        static int TexIdx(JsonElement e, string n) => G(e, n, out var v) ? I(v, "index", -1) : -1;

        JsonElement[] accessors, views;

        static float ReadComp(byte[] b, int o, int type, bool norm) => type switch
        {
            5126 => BitConverter.ToSingle(b, o),
            5121 => norm ? b[o] / 255f : b[o],
            5123 => norm ? BitConverter.ToUInt16(b, o) / 65535f : BitConverter.ToUInt16(b, o),
            5125 => BitConverter.ToUInt32(b, o),
            5120 => norm ? Math.Max((sbyte)b[o] / 127f, -1) : (sbyte)b[o],
            5122 => norm ? Math.Max(BitConverter.ToInt16(b, o) / 32767f, -1) : BitConverter.ToInt16(b, o),
            _ => throw new InvalidDataException("Unsupported data type " + type)
        };
        static int CompSize(int t) => t is 5120 or 5121 ? 1 : t is 5122 or 5123 ? 2 : 4;

        float[] Acc(int index, out int n)
        {
            var a = accessors[index]; int count = I(a, "count", 0), ct = I(a, "componentType", 5126);
            n = Str(a, "type") switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => throw new InvalidDataException("accessor type") };
            bool norm = G(a, "normalized", out var nv) && nv.ValueKind == JsonValueKind.True;
            var r = new float[count * n]; int cs = CompSize(ct);
            int vi = I(a, "bufferView", -1);
            if (vi >= 0)
            {
                var v = views[vi]; var b = buffers[I(v, "buffer", 0)];
                int off = I(v, "byteOffset", 0) + I(a, "byteOffset", 0), st = I(v, "byteStride", 0); if (st == 0) st = cs * n;
                for (int i = 0; i < count; i++) for (int k = 0; k < n; k++) r[i * n + k] = ReadComp(b, off + i * st + k * cs, ct, norm);
            }
            if (G(a, "sparse", out var sp))
            {
                int sc = I(sp, "count", 0); var ie = sp.GetProperty("indices"); var ve = sp.GetProperty("values");
                var iv = views[I(ie, "bufferView", 0)]; var vv = views[I(ve, "bufferView", 0)];
                int it = I(ie, "componentType", 5125), io = I(iv, "byteOffset", 0) + I(ie, "byteOffset", 0), vo = I(vv, "byteOffset", 0) + I(ve, "byteOffset", 0);
                for (int i = 0; i < sc; i++)
                {
                    int t = (int)ReadComp(buffers[I(iv, "buffer", 0)], io + i * CompSize(it), it, false);
                    for (int k = 0; k < n; k++) r[t * n + k] = ReadComp(buffers[I(vv, "buffer", 0)], vo + (i * n + k) * cs, ct, norm);
                }
            }
            return r;
        }
        Vector3[] V3(int i) { var f = Acc(i, out _); var r = new Vector3[f.Length / 3]; for (int k = 0; k < r.Length; k++) r[k] = new(f[k * 3], f[k * 3 + 1], f[k * 3 + 2]); return r; }

        static float ToSrgb(float c) => c <= 0.0031308f ? Math.Max(0, c) * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

        void Build()
        {
            foreach (var x in Arr(root, "extensionsRequired"))
            {
                var s = x.GetString();
                if (s is "KHR_draco_mesh_compression" or "EXT_meshopt_compression" or "KHR_texture_basisu")
                    throw new InvalidDataException("This VRM uses compression (" + s + ") that isn't supported. Export it straight from VRoid Studio.");
            }
            accessors = Arr(root, "accessors"); views = Arr(root, "bufferViews");
            if (!G(root, "extensions", out var ext)) throw new InvalidDataException("No VRM avatar data in this file.");
            IsVrm1 = G(ext, "VRMC_vrm", out var vrm);
            if (!IsVrm1 && !G(ext, "VRM", out vrm)) throw new InvalidDataException("No VRM avatar data in this file.");
            if (G(vrm, "meta", out var meta)) Title = Str(meta, IsVrm1 ? "name" : "title");

            // Nodes
            var nodes = Arr(root, "nodes"); int nn = nodes.Length;
            NodeParent = Enumerable.Repeat(-1, nn).ToArray(); T = new Vector3[nn]; S = new Vector3[nn]; R = new Quaternion[nn];
            for (int i = 0; i < nn; i++)
            {
                var e = nodes[i]; var t = Fs(e, "translation"); var r = Fs(e, "rotation"); var s = Fs(e, "scale"); var mx = Fs(e, "matrix");
                T[i] = t == null ? Vector3.Zero : new(t[0], t[1], t[2]); S[i] = s == null ? Vector3.One : new(s[0], s[1], s[2]);
                R[i] = r == null ? Quaternion.Identity : Quaternion.Normalize(new(r[0], r[1], r[2], r[3]));
                if (mx != null && Matrix4x4.Decompose(Mtx(mx, 0), out var ds, out var dr, out var dt)) { S[i] = ds; R[i] = dr; T[i] = dt; }
                foreach (var c in Arr(e, "children")) NodeParent[c.GetInt32()] = i;
            }
            var order = new List<int>(); var kids = Enumerable.Range(0, nn).ToLookup(i => NodeParent[i]);
            void Visit(int i) { order.Add(i); foreach (var c in kids[i]) Visit(c); }
            foreach (var r in kids[-1]) Visit(r);
            Order = order.ToArray();
            RestWorld = new Matrix4x4[nn]; RestRot = new Quaternion[nn];
            foreach (var i in Order)
            {
                var l = Matrix4x4.CreateScale(S[i]) * Matrix4x4.CreateFromQuaternion(R[i]) * Matrix4x4.CreateTranslation(T[i]);
                int p = NodeParent[i];
                RestWorld[i] = p < 0 ? l : l * RestWorld[p]; RestRot[i] = p < 0 ? R[i] : Quaternion.Normalize(RestRot[p] * R[i]);
            }

            // Humanoid
            Array.Fill(BoneNode, -1); NodeBone = Enumerable.Repeat(-1, nn).ToArray();
            void Map(string name, int node) { if (node >= 0 && node < nn && Humanoid.FromVrm(name, IsVrm1, out var b)) { BoneNode[(int)b] = node; NodeBone[node] = (int)b; } }
            var hb = vrm.GetProperty("humanoid").GetProperty("humanBones");
            if (IsVrm1) foreach (var kv in hb.EnumerateObject()) Map(kv.Name, I(kv.Value, "node", -1));
            else foreach (var e in hb.EnumerateArray()) Map(Str(e, "bone"), I(e, "node", -1));
            foreach (var b in new[] { Bone.Hips, Bone.Head, Bone.LeftUpperLeg, Bone.LeftLowerLeg, Bone.LeftFoot, Bone.LeftUpperArm, Bone.RightUpperArm })
                if (BoneNode[(int)b] < 0) throw new InvalidDataException("The avatar has no " + b + " bone.");

            // Materials
            var textures = Arr(root, "textures"); var images = Arr(root, "images"); var cache = new Dictionary<int, Tex>();
            Tex GetTex(int ti)
            {
                if (ti < 0 || ti >= textures.Length) return null;
                int ii = I(textures[ti], "source", -1); if (ii < 0) return null;
                if (cache.TryGetValue(ii, out var t)) return t;
                int bv = I(images[ii], "bufferView", -1);
                if (bv >= 0)
                {
                    var v = views[bv]; int o = I(v, "byteOffset", 0), l = I(v, "byteLength", 0);
                    try { t = Tex.Decode(buffers[I(v, "buffer", 0)].AsSpan(o, l).ToArray(), texLimit); } catch { t = null; }
                }
                return cache[ii] = t;
            }
            var v0 = IsVrm1 ? Array.Empty<JsonElement>() : Arr(vrm, "materialProperties");
            var mats = Arr(root, "materials").Select((e, i) => ReadMat(e, i < v0.Length ? v0[i] : default, GetTex)).ToArray();
            var defMat = new Mat { DoubleSided = true };

            // Skins
            Skins = Arr(root, "skins").Select(e =>
            {
                var j = Arr(e, "joints").Select(x => x.GetInt32()).ToArray(); int ib = I(e, "inverseBindMatrices", -1);
                var inv = Enumerable.Repeat(Matrix4x4.Identity, j.Length).ToArray();
                if (ib >= 0) { var f = Acc(ib, out _); for (int k = 0; k < j.Length; k++) inv[k] = Mtx(f, k * 16); }
                return (j, inv);
            }).ToArray();

            // Closed-eyes expression, used for the KO pose: (mesh, morph index) -> weight
            var blink = new Dictionary<(int, int), float>();
            if (IsVrm1)
            {
                if (G(vrm, "expressions", out var ex) && G(ex, "preset", out var pr) && G(pr, "blink", out var bl))
                    foreach (var b in Arr(bl, "morphTargetBinds"))
                    { int nd = I(b, "node", -1); if (nd >= 0) blink[(I(nodes[nd], "mesh", -1), I(b, "index", 0))] = F(b, "weight", 1); }
            }
            else if (G(vrm, "blendShapeMaster", out var bm))
                foreach (var g in Arr(bm, "blendShapeGroups"))
                    if (Str(g, "presetName").Equals("blink", StringComparison.OrdinalIgnoreCase))
                        foreach (var b in Arr(g, "binds")) blink[(I(b, "mesh", -1), I(b, "index", 0))] = F(b, "weight", 100) / 100f;

            // Meshes
            var meshes = Arr(root, "meshes");
            for (int ni = 0; ni < nn; ni++)
            {
                int mi = I(nodes[ni], "mesh", -1); if (mi < 0) continue;
                int skin = I(nodes[ni], "skin", -1);
                foreach (var pe in Arr(meshes[mi], "primitives"))
                {
                    if (I(pe, "mode", 4) != 4) continue;
                    var at = pe.GetProperty("attributes"); int ap = I(at, "POSITION", -1); if (ap < 0) continue;
                    var pos = V3(ap); int an = I(at, "NORMAL", -1), au = I(at, "TEXCOORD_0", -1), aj = I(at, "JOINTS_0", -1), aw = I(at, "WEIGHTS_0", -1);
                    int ii = I(pe, "indices", -1);
                    int[] idx = ii >= 0 ? Array.ConvertAll(Acc(ii, out _), x => (int)x) : Enumerable.Range(0, pos.Length / 3 * 3).ToArray();
                    // VRoid shares one big vertex buffer between primitives: keep only the vertices in use.
                    var map = new Dictionary<int, int>(); var used = new List<int>();
                    for (int k = 0; k < idx.Length; k++)
                    { if (!map.TryGetValue(idx[k], out int q)) { q = used.Count; map[idx[k]] = q; used.Add(idx[k]); } idx[k] = q; }
                    var nrm = an >= 0 ? V3(an) : null; var uv = au >= 0 ? Acc(au, out _) : null;
                    int mt = I(pe, "material", -1);
                    var pr = new Prim
                    {
                        Mat = mt >= 0 && mt < mats.Length ? mats[mt] : defMat, Node = ni, Idx = idx,
                        Pos = used.Select(k => pos[k]).ToArray(),
                        Nrm = used.Select(k => nrm == null ? Vector3.UnitY : nrm[k]).ToArray(),
                        Uv = used.Select(k => uv == null ? Vector2.Zero : new Vector2(uv[k * 2], uv[k * 2 + 1])).ToArray()
                    };
                    for (int k = 0; k < pr.Uv.Length; k++) pr.Uv[k] = pr.Uv[k] * pr.Mat.UvScale + pr.Mat.UvOffset;
                    if (skin >= 0 && aj >= 0 && aw >= 0)
                    {
                        var j = Acc(aj, out _); var w = Acc(aw, out _); pr.Skin = skin;
                        pr.Joints = used.SelectMany(k => Enumerable.Range(0, 4).Select(c => (int)j[k * 4 + c])).ToArray();
                        pr.Weights = used.SelectMany(k => Enumerable.Range(0, 4).Select(c => w[k * 4 + c])).ToArray();
                    }
                    var targets = Arr(pe, "targets");
                    for (int t = 0; t < targets.Length; t++)
                        if (blink.TryGetValue((mi, t), out float bw) && I(targets[t], "POSITION", -1) is int ta && ta >= 0)
                        {
                            var dl = V3(ta); pr.BlinkDelta ??= new Vector3[used.Count];
                            for (int k = 0; k < used.Count; k++) pr.BlinkDelta[k] += dl[used[k]] * bw;
                        }
                    Prims.Add(pr);
                }
            }
            if (Prims.Count == 0) throw new InvalidDataException("The avatar has no mesh.");
            Prims = Prims.OrderBy(q => q.Mat.Blend ? 1 : 0).ThenBy(q => q.Mat.Blend ? q.Mat.Queue : 0).ToList();

            Vector3 WP(Bone b) => RestWorld[BoneNode[(int)b]].Translation;
            LegLength = Vector3.Distance(WP(Bone.LeftUpperLeg), WP(Bone.LeftLowerLeg)) + Vector3.Distance(WP(Bone.LeftLowerLeg), WP(Bone.LeftFoot));
            float lo = float.MaxValue, hi = float.MinValue; Vector3[] sp = null, sn = null;
            foreach (var pr in Prims) { Renderer.Skin(this, pr, RestWorld, false, ref sp, ref sn); for (int k = 0; k < pr.Pos.Length; k++) { lo = Math.Min(lo, sp[k].Y); hi = Math.Max(hi, sp[k].Y); } }
            Floor = lo; Height = Math.Max(0.1f, hi - lo); HipsHeight = WP(Bone.Hips).Y - lo;
        }

        static Matrix4x4 Mtx(float[] f, int o) => new(f[o], f[o + 1], f[o + 2], f[o + 3], f[o + 4], f[o + 5], f[o + 6], f[o + 7],
            f[o + 8], f[o + 9], f[o + 10], f[o + 11], f[o + 12], f[o + 13], f[o + 14], f[o + 15]);

        Mat ReadMat(JsonElement e, JsonElement p0, Func<int, Tex> tex)
        {
            var m = new Mat { Name = Str(e, "name"), Cutoff = F(e, "alphaCutoff", 0.5f), DoubleSided = G(e, "doubleSided", out var ds) && ds.ValueKind == JsonValueKind.True };
            var am = Str(e, "alphaMode"); m.Mask = am == "MASK"; m.Blend = am == "BLEND";
            if (G(e, "pbrMetallicRoughness", out var pbr))
            {
                var c = Fs(pbr, "baseColorFactor"); if (c != null) m.Color = new(ToSrgb(c[0]), ToSrgb(c[1]), ToSrgb(c[2]), c[3]);
                m.Main = tex(TexIdx(pbr, "baseColorTexture"));
                if (G(pbr, "baseColorTexture", out var bt) && G(bt, "extensions", out var be) && G(be, "KHR_texture_transform", out var tt))
                { var o = Fs(tt, "offset"); var s = Fs(tt, "scale"); if (o != null) m.UvOffset = new(o[0], o[1]); if (s != null) m.UvScale = new(s[0], s[1]); }
            }
            m.Shade = new Vector3(m.Color.X, m.Color.Y, m.Color.Z) * 0.82f; m.ShadeTex = m.Main;
            if (G(e, "extensions", out var ex) && G(ex, "VRMC_materials_mtoon", out var mt))
            {
                var s = Fs(mt, "shadeColorFactor"); m.Shade = s == null ? Vector3.One : new(ToSrgb(s[0]), ToSrgb(s[1]), ToSrgb(s[2]));
                m.ShadeTex = tex(TexIdx(mt, "shadeMultiplyTexture"));
                m.ShadeShift = F(mt, "shadingShiftFactor", 0); m.Toony = F(mt, "shadingToonyFactor", 0.9f); m.Queue = I(mt, "renderQueueOffsetNumber", 0);
            }
            else if (p0.ValueKind == JsonValueKind.Object)
            {
                G(p0, "floatProperties", out var fp); G(p0, "vectorProperties", out var vp); G(p0, "textureProperties", out var tp);
                var c = Fs(vp, "_Color"); if (c != null) m.Color = new(c[0], c[1], c[2], c[3]);
                int t = I(tp, "_MainTex", -1); if (t >= 0) m.Main = tex(t);
                var st = Fs(vp, "_MainTex"); if (st != null && st.Length == 4) { m.UvOffset = new(st[0], 1 - st[1] - st[3]); m.UvScale = new(st[2], st[3]); }
                m.Queue = I(p0, "renderQueue", 0); m.Cutoff = F(fp, "_Cutoff", m.Cutoff);
                if (Str(p0, "shader").Contains("MToon"))
                {
                    var s = Fs(vp, "_ShadeColor"); m.Shade = s != null ? new(s[0], s[1], s[2]) : Vector3.One;
                    m.ShadeTex = tex(I(tp, "_ShadeTexture", -1)); m.ShadeShift = F(fp, "_ShadeShift", 0); m.Toony = F(fp, "_ShadeToony", 0.9f);
                    int bm = I(fp, "_BlendMode", 0); m.Mask = bm == 1; m.Blend = bm >= 2; m.DoubleSided = I(fp, "_CullMode", 2) != 2;
                }
            }
            else if (ex.ValueKind == JsonValueKind.Object && G(ex, "KHR_materials_unlit", out _)) m.Unlit = true;
            return m;
        }
    }
}
