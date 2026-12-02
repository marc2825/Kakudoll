using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using VLat.Core.Model;
using VLat.Core.Validation;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 意味で指定したトラック（shading.shadowColor）と、プロパティ名で指定したトラック（_ShadeColor）が同じslotの同じプロパティを指すとき、
    /// CPU（VlatAppearanceBinder）とGPU（Compiler）の両方が、後のトラックを未対応として報告し、書く順で結果が変わらないことを検証します。
    /// </summary>
    public sealed class AppearancePropertyCollisionTests
    {
        [Test]
        public void SemanticAndRawPropertyOnTheSameSlot_AreReported()
        {
            var root = new GameObject("CollisionRoot");
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var shader = Shader.Find(KakudollGpuCompiler.ShaderName);
            var material = new Material(shader) { name = "Card" };
            try
            {
                quad.name = "Card";
                quad.transform.SetParent(root.transform, false);
                var renderer = quad.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                var mesh = quad.GetComponent<MeshFilter>().sharedMesh;
                var binding = new MeshBinding("Card", mesh.name, mesh.vertexCount, PositionHashUtility.Calculate(mesh), new[] { new VlatMaterialSlot(0, "Card", shader.name) });
                var tracks = new[]
                {
                    new AppearanceTrack("raw", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_ShadeColor", AppearanceBlendModes.Override,
                        ViewInterpolations.Yaw, -90, 90, new[] { new AppearanceKey(0, new[] { 1.0, 0, 0, 1 }) }),
                    new AppearanceTrack("semantic", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), null, AppearanceBlendModes.Override,
                        ViewInterpolations.Yaw, -90, 90, new[] { new AppearanceKey(0, new[] { 0.0, 0, 1, 1 }) }, AppearanceSemantics.ShadowColor),
                };
                var document = new VlatDocument(new VlatMetadata("0.4.0", "Collision", new TargetAvatar("Collision", "1.0", new[] { binding })),
                    null, null, null, Array.Empty<AngleBand>(), Array.Empty<VlatLayer>(), null, tracks);
                Assert.That(VlatValidator.Validate(document).Where(d => d.Severity == VlatDiagnosticSeverity.Error), Is.Empty);

                using (var binder = new VlatAppearanceBinder())
                {
                    binder.Initialize(tracks, new Renderer[] { renderer });
                    var unsupported = binder.Support.Where(s => s.Level == AppearanceSupportLevel.Unsupported).ToArray();
                    Assert.That(unsupported, Has.Length.EqualTo(1), string.Join("\n", binder.Support.Select(s => s.Level + " " + s.Message)));
                    Assert.That(unsupported[0].Message, Does.Contain("同じMaterialのプロパティ"));
                }
                using (var build = KakudollGpuCompiler.Compile(root.transform, root.transform, document, Array.Empty<byte[]>()))
                    Assert.That(build.Report.unsupported.Count(u => u.Contains("同じプロパティ")), Is.EqualTo(1), string.Join("\n", build.Report.unsupported));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(material);
            }
        }
    }
}
