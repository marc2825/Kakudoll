using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KeyformGpuMin
{
    public sealed class KfRigOptions
    {
        public bool MisalignedHead;          // Head rest axes rotated by Euler(90,0,90) relative to the canonical frame
        public float ArmatureScale = 1f;     // FBX-like rigs use 100 with bone offsets in 1/100 units
        public float RendererScale = 1f;     // mesh data stored in 1/RendererScale units
        public int SphereVertices = 10000;
        public bool Cylinder;                // 2-bone hair strand instead of the head sphere
        public int Layer = 30;
    }

    public enum KfPose { Rest, HeadYaw37, HeadPitchYawRoll, NeckHead, BodyYaw63, ExprPos100, ExprFull100, ExprFull50, Scale05, Scale2, Scale1e4, HeadScale0, HairPhi, ExprNormalOnly100, ExprTangentOnly100 }

    /// <summary>Procedural humanoid-like rig with one SkinnedMeshRenderer. Everything is generated; no external assets.</summary>
    public sealed class KfRig : IDisposable
    {
        public readonly KfRigOptions Options;
        public GameObject Root;
        public Transform Armature, Hips, Spine, Neck, Head, HeadAcc, HeadProxy, Hair1, Hair2, Face;
        public SkinnedMeshRenderer Smr;
        public Mesh Mesh;
        public Transform[] Bones;
        public bool[] Rigid;        // all weight on head-rigid bones (Head, HeadAcc)
        public bool[] SingleBone;   // exactly one bone with weight 1
        public int ExprPos = -1, ExprFull = -1, ExprNormalOnly = -1, ExprTangentOnly = -1;
        private readonly List<(Transform t, Vector3 p, Quaternion r, Vector3 s)> rest = new List<(Transform, Vector3, Quaternion, Vector3)>();
        public static readonly Vector3 HeadPivot = new Vector3(0, 1.62f, 0.01f);

        public KfRig(KfRigOptions o)
        {
            Options = o;
            Root = new GameObject("KfAvatar");
            Root.transform.SetPositionAndRotation(new Vector3(0.3f, 0, -0.2f), Quaternion.Euler(0, 20, 0));
            Quaternion R = Root.transform.rotation;
            Armature = Node("Armature", Root.transform);
            Armature.localRotation = Quaternion.Euler(-90, 0, 0);
            Armature.localScale = Vector3.one * o.ArmatureScale;
            Hips = Bone("Hips", Armature, new Vector3(0, 0.9f, 0), R * Quaternion.Euler(-90, 0, 0));
            Spine = Bone("Spine", Hips, new Vector3(0, 1.15f, 0), R * Quaternion.Euler(-85, 5, 0));
            Neck = Bone("Neck", Spine, new Vector3(0, 1.45f, -0.01f), R * Quaternion.Euler(-80, 10, 0));
            Head = Bone("Head", Neck, new Vector3(0, 1.55f, 0), o.MisalignedHead ? R * Quaternion.Euler(90, 0, 90) : R);
            HeadAcc = Bone("HeadAcc", Head, new Vector3(0.03f, 1.70f, 0.02f), Head.rotation * Quaternion.Euler(10, 20, 30));
            HeadProxy = Bone("HeadProxy", Head, HeadPivot, R);
            Hair1 = Bone("Hair1", Head, new Vector3(0, 1.70f, -0.09f), R * Quaternion.Euler(160, 0, 0));
            Hair2 = Bone("Hair2", Hair1, new Vector3(0, 1.61f, -0.12f), R * Quaternion.Euler(170, 0, 0));
            Face = Node("Face", Root.transform);
            Face.SetPositionAndRotation(Root.transform.TransformPoint(new Vector3(0, 1.0f, 0.02f)), R * Quaternion.Euler(-90, 0, 0));
            Face.localScale = Vector3.one * o.RendererScale;
            Bones = new[] { Head, HeadAcc, Neck, Spine, Hair1, Hair2 };
            foreach (Transform t in Root.GetComponentsInChildren<Transform>(true)) rest.Add((t, t.localPosition, t.localRotation, t.localScale));
            Mesh = o.Cylinder ? BuildCylinder() : BuildSphere(o.SphereVertices);
            Smr = Face.gameObject.AddComponent<SkinnedMeshRenderer>();
            Smr.sharedMesh = Mesh;
            Smr.bones = Bones;
            Smr.rootBone = HeadProxy;
            Smr.updateWhenOffscreen = true;
            Smr.localBounds = new Bounds(Vector3.zero, Vector3.one * 8);
            Smr.quality = SkinQuality.Bone4;
            foreach (Transform t in Root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = o.Layer;
        }

        private static Transform Node(string name, Transform parent)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        private Transform Bone(string name, Transform parent, Vector3 rootLocalPos, Quaternion worldRot)
        {
            Transform t = Node(name, parent);
            t.SetPositionAndRotation(Root.transform.TransformPoint(rootLocalPos), worldRot);
            t.localScale = Vector3.one;
            return t;
        }

        public void ResetPose()
        {
            foreach (var r in rest) { r.t.localPosition = r.p; r.t.localRotation = r.r; r.t.localScale = r.s; }
            for (int i = 0; i < Mesh.blendShapeCount; ++i) Smr.SetBlendShapeWeight(i, 0);
        }

        public void SetPose(KfPose pose, float hairPhi = 0, Vector3 hairAxis = default)
        {
            ResetPose();
            switch (pose)
            {
                case KfPose.HeadYaw37: Head.rotation = Quaternion.AngleAxis(37, Root.transform.up) * Head.rotation; break;
                case KfPose.HeadPitchYawRoll: Head.rotation = Root.transform.rotation * Quaternion.Euler(20, 35, -15) * Quaternion.Inverse(Root.transform.rotation) * Head.rotation; break;
                case KfPose.NeckHead:
                    Neck.rotation = Quaternion.AngleAxis(25, Root.transform.right) * Neck.rotation;
                    Head.rotation = Quaternion.AngleAxis(30, Root.transform.up) * Head.rotation; break;
                case KfPose.BodyYaw63: Root.transform.rotation = Quaternion.Euler(0, 63, 0) * Root.transform.rotation; break;
                case KfPose.ExprPos100: Smr.SetBlendShapeWeight(ExprPos, 100); break;
                case KfPose.ExprFull100: Smr.SetBlendShapeWeight(ExprFull, 100); break;
                case KfPose.ExprFull50: Smr.SetBlendShapeWeight(ExprFull, 50); break;
                case KfPose.ExprNormalOnly100: Smr.SetBlendShapeWeight(ExprNormalOnly, 100); break;
                case KfPose.ExprTangentOnly100: Smr.SetBlendShapeWeight(ExprTangentOnly, 100); break;
                case KfPose.Scale05: Root.transform.localScale = Vector3.one * 0.5f; break;
                case KfPose.Scale2: Root.transform.localScale = Vector3.one * 2f; break;
                case KfPose.Scale1e4: Root.transform.localScale = Vector3.one * 1e-4f; break;
                case KfPose.HeadScale0: Head.localScale = Vector3.zero; break;
                case KfPose.HairPhi:
                    Hair1.rotation = Quaternion.AngleAxis(hairPhi, Root.transform.TransformDirection(hairAxis)) * Hair1.rotation;
                    break;
            }
        }

        /// <summary>Head-relative canonical frame used by the CPU yaw (independent of the GPU calibration).</summary>
        public double CpuYaw(Vector3 cameraWorld)
        {
            Vector3 p = HeadProxy.InverseTransformPoint(cameraWorld);
            return Math.Atan2(p.x, p.z) * 180.0 / Math.PI;
        }

        // ----------------------------------------------------------------------------- meshes

        private Mesh BuildSphere(int target)
        {
            int nLat = Mathf.Max(8, Mathf.RoundToInt(Mathf.Sqrt(target / 2f)));
            int nLon = Mathf.Max(8, target / nLat);
            int count = nLat * nLon;
            var pos = new Vector3[count]; var nor = new Vector3[count]; var tan = new Vector4[count];
            var uv = new Vector2[count]; var bw = new BoneWeight[count];
            Rigid = new bool[count]; SingleBone = new bool[count];
            Vector3 radii = new Vector3(0.08f, 0.11f, 0.095f);
            Transform root = Root.transform;
            var exprD = new Vector3[count]; var exprN = new Vector3[count]; var exprT = new Vector3[count];
            Quaternion exprRot = Quaternion.AngleAxis(20, Vector3.right);
            for (int a = 0; a < nLat; ++a)
            {
                double theta = Math.PI * (a + 0.5) / nLat;        // 0..pi, poles excluded
                for (int b = 0; b < nLon; ++b)
                {
                    int i = a * nLon + b;
                    double phi = 2 * Math.PI * b / nLon;
                    var u = new Vector3((float)(Math.Sin(theta) * Math.Cos(phi)), (float)Math.Cos(theta), (float)(Math.Sin(theta) * Math.Sin(phi)));
                    Vector3 local = Vector3.Scale(u, radii);                  // root frame, relative to the head pivot
                    Vector3 n = new Vector3(u.x / radii.x, u.y / radii.y, u.z / radii.z).normalized;
                    Vector3 dPhi = new Vector3(-(float)Math.Sin(phi) * radii.x, 0, (float)Math.Cos(phi) * radii.z).normalized;
                    Vector3 t = (dPhi - Vector3.Dot(dPhi, n) * n).normalized;
                    Vector3 pw = root.TransformPoint(HeadPivot + local);
                    pos[i] = Face.InverseTransformPoint(pw);
                    nor[i] = Face.InverseTransformDirection(root.TransformDirection(n));
                    Vector3 tl = Face.InverseTransformDirection(root.TransformDirection(t));
                    tan[i] = new Vector4(tl.x, tl.y, tl.z, local.x >= 0 ? 1 : -1);
                    uv[i] = new Vector2((float)b / nLon, (float)a / nLat);
                    if (local.y < -0.07f)
                    {
                        float w = Mathf.Clamp01((-0.07f - local.y) / 0.04f) * 0.5f;
                        bw[i] = Weights(0, 1 - w, 2, w);
                    }
                    else if (local.z > 0.03f) { bw[i] = Weights(0, 0.7f, 1, 0.3f); Rigid[i] = true; }
                    else { bw[i] = Weights(0, 1, 1, 0); Rigid[i] = true; SingleBone[i] = true; }
                    if (local.z > 0.02f && local.y < 0)
                    {
                        float f = Mathf.Clamp01((0.02f - local.y) / 0.08f);
                        exprD[i] = Face.InverseTransformVector(root.TransformDirection(new Vector3(0, -0.004f * f, 0.001f * f)));
                        Vector3 nr = exprRot * n, tr = exprRot * t;
                        exprN[i] = Face.InverseTransformDirection(root.TransformDirection(nr)) - nor[i];
                        Vector3 tw = Face.InverseTransformDirection(root.TransformDirection(tr));
                        exprT[i] = tw - tl;
                    }
                }
            }
            var tris = new List<int>(count * 6);
            for (int a = 0; a + 1 < nLat; ++a)
                for (int b = 0; b < nLon; ++b)
                {
                    int i0 = a * nLon + b, i1 = a * nLon + (b + 1) % nLon, i2 = (a + 1) * nLon + b, i3 = (a + 1) * nLon + (b + 1) % nLon;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1); tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            return Finish("KfHeadSphere", pos, nor, tan, uv, bw, tris, exprD, exprN, exprT);
        }

        private Mesh BuildCylinder()
        {
            const int rings = 36, segs = 24;
            int count = rings * segs;
            var pos = new Vector3[count]; var nor = new Vector3[count]; var tan = new Vector4[count];
            var uv = new Vector2[count]; var bw = new BoneWeight[count];
            Rigid = new bool[count]; SingleBone = new bool[count];
            Transform root = Root.transform;
            Vector3 start = root.TransformPoint(new Vector3(0, 1.70f, -0.09f));
            Vector3 dir = root.TransformDirection(new Vector3(0, -0.94f, -0.34f)).normalized;
            Vector3 side = Vector3.Cross(dir, root.right).normalized, side2 = Vector3.Cross(dir, side);
            float[] headBand = { 0f, 0.25f, 0.5f, 0.75f, 1f };
            for (int a = 0; a < rings; ++a)
            {
                float along = 0.18f * a / (rings - 1);
                for (int b = 0; b < segs; ++b)
                {
                    int i = a * segs + b;
                    double ang = 2 * Math.PI * b / segs;
                    Vector3 radial = (float)Math.Cos(ang) * side + (float)Math.Sin(ang) * side2;
                    Vector3 pw = start + dir * along + radial * 0.012f;
                    pos[i] = Face.InverseTransformPoint(pw);
                    nor[i] = Face.InverseTransformDirection(radial);
                    Vector3 circ = Vector3.Cross(dir, radial).normalized;
                    Vector3 tl = Face.InverseTransformDirection(circ);
                    tan[i] = new Vector4(tl.x, tl.y, tl.z, (b & 1) == 0 ? 1 : -1);
                    uv[i] = new Vector2((float)b / segs, (float)a / rings);
                    if (a < 10)
                    {
                        float w = headBand[Mathf.Min(a / 2, 4)];        // Hair1 weight vs Head: 0, .25, .5, .75, 1
                        bw[i] = Weights(0, 1 - w, 4, w);
                        Rigid[i] = w == 0; SingleBone[i] = w == 0 || w == 1;
                    }
                    else
                    {
                        float w = Mathf.Clamp01((a - 10) / 20f);        // Hair1 -> Hair2 ramp (neither bone is rigid)
                        bw[i] = Weights(4, 1 - w, 5, w);
                        SingleBone[i] = w == 0 || w == 1;
                    }
                }
            }
            var tris = new List<int>();
            for (int a = 0; a + 1 < rings; ++a)
                for (int b = 0; b < segs; ++b)
                {
                    int i0 = a * segs + b, i1 = a * segs + (b + 1) % segs, i2 = (a + 1) * segs + b, i3 = (a + 1) * segs + (b + 1) % segs;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1); tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            return Finish("KfHairStrand", pos, nor, tan, uv, bw, tris, new Vector3[count], new Vector3[count], new Vector3[count]);
        }

        private static BoneWeight Weights(int i0, float w0, int i1, float w1)
        {
            if (w1 > w0) { (i0, i1) = (i1, i0); (w0, w1) = (w1, w0); }
            return new BoneWeight { boneIndex0 = i0, weight0 = w0, boneIndex1 = i1, weight1 = w1 };
        }

        private Mesh Finish(string name, Vector3[] pos, Vector3[] nor, Vector4[] tan, Vector2[] uv, BoneWeight[] bw, List<int> tris,
            Vector3[] exprD, Vector3[] exprN, Vector3[] exprT)
        {
            var mesh = new Mesh { name = name, indexFormat = pos.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = pos; mesh.normals = nor; mesh.tangents = tan; mesh.uv = uv;
            mesh.SetTriangles(tris, 0);
            mesh.boneWeights = bw;
            var bindposes = new Matrix4x4[Bones.Length];
            for (int i = 0; i < Bones.Length; ++i) bindposes[i] = Bones[i].worldToLocalMatrix * Face.localToWorldMatrix;
            mesh.bindposes = bindposes;
            mesh.AddBlendShapeFrame("ExprPos", 100, exprD, new Vector3[pos.Length], new Vector3[pos.Length]);
            mesh.AddBlendShapeFrame("ExprFull", 100, exprD, exprN, exprT);
            // attribute-only shapes (E2): does each skinning path apply a shape that has no position delta?
            mesh.AddBlendShapeFrame("ExprNormalOnly", 100, new Vector3[pos.Length], exprN, new Vector3[pos.Length]);
            mesh.AddBlendShapeFrame("ExprTangentOnly", 100, new Vector3[pos.Length], new Vector3[pos.Length], exprT);
            ExprPos = 0; ExprFull = 1; ExprNormalOnly = 2; ExprTangentOnly = 3;
            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
            return mesh;
        }

        public void Dispose()
        {
            if (Root != null) UnityEngine.Object.DestroyImmediate(Root);
            if (Mesh != null) UnityEngine.Object.DestroyImmediate(Mesh);
        }
    }
}
