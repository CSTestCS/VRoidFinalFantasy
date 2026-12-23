using System;
using System.Collections.Generic;

namespace VRoidFF.Core
{
    /// <summary>Humanoid bones, ordered so that a parent always precedes its children.</summary>
    public enum Bone
    {
        Hips, Spine, Chest, UpperChest, Neck, Head,
        LeftShoulder, LeftUpperArm, LeftLowerArm, LeftHand,
        RightShoulder, RightUpperArm, RightLowerArm, RightHand,
        LeftUpperLeg, LeftLowerLeg, LeftFoot, LeftToes,
        RightUpperLeg, RightLowerLeg, RightFoot, RightToes,
        LeftThumb1, LeftThumb2, LeftThumb3, LeftIndex1, LeftIndex2, LeftIndex3,
        LeftMiddle1, LeftMiddle2, LeftMiddle3, LeftRing1, LeftRing2, LeftRing3,
        LeftLittle1, LeftLittle2, LeftLittle3,
        RightThumb1, RightThumb2, RightThumb3, RightIndex1, RightIndex2, RightIndex3,
        RightMiddle1, RightMiddle2, RightMiddle3, RightRing1, RightRing2, RightRing3,
        RightLittle1, RightLittle2, RightLittle3,
        Count
    }

    public static class Humanoid
    {
        public const int Count = (int)Bone.Count;
        public static readonly int[] Parent = new int[Count];
        static readonly Dictionary<string, Bone> Vrm = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Bone> Mixamo = new(StringComparer.OrdinalIgnoreCase);

        static Humanoid()
        {
            void P(Bone b, Bone p) => Parent[(int)b] = (int)p;
            Parent[0] = -1;
            P(Bone.Spine, Bone.Hips); P(Bone.Chest, Bone.Spine); P(Bone.UpperChest, Bone.Chest);
            P(Bone.Neck, Bone.UpperChest); P(Bone.Head, Bone.Neck);
            foreach (var s in new[] { "Left", "Right" })
            {
                Bone B(string n) => Enum.Parse<Bone>(s + n);
                P(B("Shoulder"), Bone.UpperChest); P(B("UpperArm"), B("Shoulder"));
                P(B("LowerArm"), B("UpperArm")); P(B("Hand"), B("LowerArm"));
                P(B("UpperLeg"), Bone.Hips); P(B("LowerLeg"), B("UpperLeg"));
                P(B("Foot"), B("LowerLeg")); P(B("Toes"), B("Foot"));
                Mixamo[s + "Arm"] = B("UpperArm"); Mixamo[s + "ForeArm"] = B("LowerArm");
                Mixamo[s + "UpLeg"] = B("UpperLeg"); Mixamo[s + "Leg"] = B("LowerLeg");
                Mixamo[s + "ToeBase"] = B("Toes"); Mixamo[s + "Shoulder"] = B("Shoulder");
                Mixamo[s + "Hand"] = B("Hand"); Mixamo[s + "Foot"] = B("Foot");
                foreach (var f in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
                {
                    P(B(f + "1"), B("Hand")); P(B(f + "2"), B(f + "1")); P(B(f + "3"), B(f + "2"));
                    for (int i = 1; i <= 3; i++)
                        Mixamo[s + "Hand" + (f == "Little" ? "Pinky" : f) + i] = B(f + i);
                    Vrm[s + f + "Proximal"] = B(f + "1");
                    Vrm[s + f + "Intermediate"] = B(f + "2");
                    Vrm[s + f + "Distal"] = B(f + "3");
                }
            }
            for (int i = 0; i <= (int)Bone.RightToes; i++) Vrm[((Bone)i).ToString()] = (Bone)i;
            Mixamo["Hips"] = Bone.Hips; Mixamo["Spine"] = Bone.Spine; Mixamo["Spine1"] = Bone.Chest;
            Mixamo["Spine2"] = Bone.UpperChest; Mixamo["Neck"] = Bone.Neck; Mixamo["Head"] = Bone.Head;
        }

        public static bool FromVrm(string name, bool vrm1, out Bone b)
        {
            // The thumb bones were renamed between VRM 0.x and 1.0.
            if (vrm1 && name.EndsWith("ThumbMetacarpal")) name = name.Replace("Metacarpal", "Proximal");
            else if (vrm1 && name.EndsWith("ThumbProximal")) name = name.Replace("Proximal", "Intermediate");
            return Vrm.TryGetValue(name, out b);
        }

        public static bool FromMixamo(string name, out Bone b)
        {
            int c = name.LastIndexOf(':');
            if (c >= 0) name = name.Substring(c + 1);
            else if (name.StartsWith("mixamorig", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(9).TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_');
            return Mixamo.TryGetValue(name, out b);
        }
    }
}
