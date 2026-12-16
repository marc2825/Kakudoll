"""Run with blender --background --factory-startup --python-exit-code 1 --python <this file>."""

import csv
from pathlib import Path
import sys
import tempfile
import unittest

import bpy
from mathutils import Euler, Quaternion, Vector

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from export_head_poses import export  # noqa: E402


class HeadPoseTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = Path(folder.name) / "poses.csv"
        bpy.ops.object.armature_add(enter_editmode=True)
        self.arm = bpy.context.object
        self.addCleanup(bpy.data.objects.remove, self.arm, do_unlink=True)
        bones = self.arm.data.edit_bones
        parent = bones[0]
        parent.head, parent.tail = (0, 0, 0), (0, 0, 1)
        bone = bones.new("Head")
        bone.head, bone.tail, bone.roll = (0, 0, 1), (0.2, -0.2, 2), .7
        bone.parent = parent
        bpy.ops.object.mode_set(mode="OBJECT")
        self.scene = bpy.context.scene
        self.scene.frame_set(8, subframe=.25)

    def write(self, **overrides):
        args = dict(armature=self.arm.name, bone="Head", output=self.path, import_scale=.1,
                    frame_zero=5, first_frame=3, last_frame=5)
        export(**(args | overrides))

    def rows(self):
        with self.path.open(encoding="utf-8") as f:
            reader = csv.reader(f)
            self.assertEqual(next(reader), "frame,headX,headY,headZ,qx,qy,qz,qw".split(","))
            return [list(map(float, row)) for row in reader]

    def test_rest_axes_and_no_overwrite(self):
        self.write()
        for frame, *row in self.rows():
            for value, expected in zip(row, [0, 10, 0, 0, 0, 0, 1], strict=True):
                self.assertAlmostEqual(value, expected, places=5)
        before = self.path.read_bytes()
        with self.assertRaises(FileExistsError):
            self.write()
        self.assertEqual(self.path.read_bytes(), before)

    def test_evaluated_constraint_and_animated_parent(self):
        # ルートの位置を別オブジェクトに拘束し、親の姿勢を毎フレーム変える。
        target = bpy.data.objects.new("Target", None)
        self.scene.collection.objects.link(target)
        self.addCleanup(bpy.data.objects.remove, target, do_unlink=True)
        constraint = self.arm.constraints.new("COPY_LOCATION")
        constraint.target = target
        parent = self.arm.pose.bones[0]
        parent.rotation_mode = "QUATERNION"
        rest = parent.bone.matrix_local.to_3x3()
        expected = []
        for i in range(3):
            t = Vector((i * .1, i * .2, 1))
            target.location = t
            target.keyframe_insert("location", frame=i + 8)
            rotation = Euler((.3 * i, -.9 * i, .5 * i)).to_matrix()
            parent.rotation_quaternion = (rest.transposed() @ rotation @ rest).to_quaternion()
            parent.keyframe_insert("rotation_quaternion", frame=i + 8)
            p = (t + rotation @ Vector((0, 0, 1))) * 10
            expected.append((p, rotation))
        self.write()
        self.assertEqual((self.scene.frame_current, self.scene.frame_subframe), (8, .25))
        rows = self.rows()
        self.assertEqual([r[0] for r in rows], [3, 4, 5])
        for (_, x, y, z, qx, qy, qz, qw), (p, rotation) in zip(rows, expected, strict=True):
            self.assertLess((Vector((x, z, y)) - p).length, 1e-5)
            # 回転の正負の表現は同等。MMD の正面・上方向で向きの一致を確認する。
            q = Quaternion((qw, qx, qy, qz))
            self.assertAlmostEqual(q.magnitude, 1.0, places=6)
            for mmd, blender in [((0, 0, -1), (0, -1, 0)), ((0, 1, 0), (0, 0, 1))]:
                dx, dy, dz = q @ Vector(mmd)
                self.assertLess((Vector((dx, dz, dy)) - rotation @ Vector(blender)).length, 1e-5)

    def test_ik_turns_the_rest_axis_toward_the_target(self):
        target = bpy.data.objects.new("Aim", None)
        self.scene.collection.objects.link(target)
        self.addCleanup(bpy.data.objects.remove, target, do_unlink=True)
        target.location = (2, 1, 4)
        bone = self.arm.pose.bones["Head"]
        constraint = bone.constraints.new("IK")
        constraint.target = target
        constraint.chain_count = 1
        constraint.use_stretch = False
        self.write(last_frame=3)
        (frame, x, y, z, qx, qy, qz, qw), = self.rows()
        self.assertEqual(frame, 3)
        self.assertLess((Vector((x, y, z)) - Vector((0, 10, 0))).length, 1e-5)
        rest_direction = Vector((.2, 1, -.2)).normalized()
        result = Quaternion((qw, qx, qy, qz)) @ rest_direction
        self.assertLess((result - Vector((2, 3, 1)).normalized()).length, 1e-4)

    def test_invalid_transform_during_export_removes_only_new_file(self):
        self.arm.keyframe_insert("scale", frame=8)
        self.arm.scale = (1, 1.2, 1)
        self.arm.keyframe_insert("scale", frame=9)
        with self.assertRaisesRegex(ValueError, "フレーム 4"):
            self.write()
        self.assertFalse(self.path.exists())
        self.assertEqual((self.scene.frame_current, self.scene.frame_subframe), (8, .25))

    def test_invalid_inputs(self):
        for options in [dict(armature="missing"), dict(bone="missing"), dict(first_frame=-1),
                        dict(import_scale=0), dict(import_scale=float("nan")), dict(last_frame=2),
                        dict(last_frame=500003), dict(frame_zero=10_000_000), dict(output=self.path.with_suffix(".pmx"))]:
            with self.subTest(args=options), self.assertRaises(ValueError):
                self.write(**options)
            self.assertFalse(self.path.exists())
        self.arm.data.pose_position = "REST"
        with self.assertRaises(ValueError):
            self.write()


if __name__ == "__main__":
    suite = unittest.defaultTestLoader.loadTestsFromTestCase(HeadPoseTests)
    if not unittest.TextTestRunner(verbosity=2).run(suite).wasSuccessful():
        raise RuntimeError("Kakudoll head pose tests failed")
