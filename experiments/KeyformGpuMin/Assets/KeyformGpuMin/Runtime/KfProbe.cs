using System;
using UnityEngine;

namespace KeyformGpuMin
{
    /// <summary>
    /// Vertex-id readback (generalisation of the existing RealAvatarVertexProbe): a point-topology clone of the GPU
    /// mesh is skinned by Unity with the same bones, and each vertex writes one float texel at its vertex id.
    /// </summary>
    public sealed class KfProbe : IDisposable
    {
        public const int ProbeLayer = 31;
        public readonly int Side;
        private readonly RenderTexture target;
        private readonly Texture2D readback;
        public readonly Material Material;
        public SkinnedMeshRenderer Renderer;
        private Mesh pointMesh;
        private GameObject go;
        private readonly KfRig rig;

        public KfProbe(KfRig rig, int maxVertices)
        {
            this.rig = rig;
            Side = Mathf.Max(8, Mathf.CeilToInt(Mathf.Sqrt(maxVertices)));
            Shader shader = Shader.Find("KeyformGpuMin/Probe");
            if (shader == null || !shader.isSupported) throw new InvalidOperationException("Probe shader is not available");
            target = new RenderTexture(Side, Side, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { antiAliasing = 1, filterMode = FilterMode.Point };
            target.Create();
            readback = new Texture2D(Side, Side, TextureFormat.RGBAFloat, false, true);
            Material = new Material(shader);
            Material.SetFloat("_ProbeSide", Side);
        }

        /// <summary>Attach a point clone of `gpuMesh` (same bones and rootBone as the rig).</summary>
        public void Attach(Mesh gpuMesh)
        {
            Detach();
            if (gpuMesh.vertexCount > Side * Side) throw new InvalidOperationException("probe capacity exceeded");
            pointMesh = KfBake.PointClone(gpuMesh);
            go = new GameObject("KfProbeRenderer") { layer = ProbeLayer };
            go.transform.SetParent(rig.Face, false);
            Renderer = go.AddComponent<SkinnedMeshRenderer>();
            Renderer.sharedMesh = pointMesh;
            Renderer.bones = rig.Smr.bones;
            Renderer.rootBone = rig.Smr.rootBone;
            Renderer.quality = rig.Smr.quality;
            Renderer.updateWhenOffscreen = true;
            Renderer.localBounds = new Bounds(Vector3.zero, Vector3.one * 8);
            Renderer.sharedMaterial = Material;
            SyncBlendShapes();
        }

        public void SyncBlendShapes()
        {
            if (Renderer == null) return;
            for (int i = 0; i < pointMesh.blendShapeCount; ++i) Renderer.SetBlendShapeWeight(i, rig.Smr.GetBlendShapeWeight(i));
        }

        public void Detach()
        {
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
            if (pointMesh != null) UnityEngine.Object.DestroyImmediate(pointMesh);
            go = null; pointMesh = null; Renderer = null;
        }

        public static Camera MakeCamera(string name)
        {
            var cam = new GameObject(name).AddComponent<Camera>();
            cam.enabled = false;
            cam.cullingMask = 1 << ProbeLayer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.orthographic = true;
            cam.nearClipPlane = 0.001f; cam.farClipPlane = 1000;
            cam.allowMSAA = false; cam.allowHDR = false;
            return cam;
        }

        /// <summary>Render with `cam` and return value per GPU vertex (xyz) and a seen mask.</summary>
        public Vector3[] Read(Camera cam, int mode, int expectedCount, out int seenCount, bool allowMissing = false)
        {
            Material.SetFloat("_ProbeMode", mode);
            // The probe shader writes texels directly, but Unity frustum-culls the renderer by its bounds first:
            // always look at the head. Only the camera POSITION enters the Keyform evaluation.
            cam.transform.LookAt(rig.HeadProxy.position);
            RenderTexture oldActive = RenderTexture.active, oldTarget = cam.targetTexture;
            try
            {
                cam.targetTexture = target;
                cam.Render();
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, Side, Side), 0, 0);
                readback.Apply(false, false);
                Color[] px = readback.GetPixels();
                var result = new Vector3[expectedCount];
                for (int i = 0; i < result.Length; ++i) result[i] = new Vector3(float.NaN, float.NaN, float.NaN);
                var seen = new bool[expectedCount];
                seenCount = 0;
                foreach (Color c in px)
                {
                    if (!(c.a >= 0.5f)) continue;
                    int id = Mathf.RoundToInt(c.a) - 1;
                    if (id < 0 || id >= expectedCount || seen[id] || Mathf.Abs(c.a - (id + 1)) > 0.001f)
                        throw new InvalidOperationException("invalid or duplicated vertex id in the probe readback");
                    seen[id] = true; ++seenCount;
                    result[id] = new Vector3(c.r, c.g, c.b);
                }
                if (!allowMissing && seenCount != expectedCount) throw new InvalidOperationException($"probe read {seenCount}/{expectedCount} vertices");
                return result;
            }
            finally
            {
                cam.targetTexture = oldTarget;
                RenderTexture.active = oldActive;
            }
        }

        /// <summary>Observed model matrix (unity_ObjectToWorld) of the probe renderer.</summary>
        public Matrix4x4 ModelMatrix(Camera cam, int count)
        {
            var m = Matrix4x4.identity;
            for (int c = 0; c < 4; ++c)
            {
                Vector3 col = Read(cam, 5 + c, count, out _)[0];
                m.SetColumn(c, new Vector4(col.x, col.y, col.z, c == 3 ? 1 : 0));
            }
            return m;
        }

        public void Dispose()
        {
            Detach();
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(readback);
            UnityEngine.Object.DestroyImmediate(Material);
        }
    }
}
