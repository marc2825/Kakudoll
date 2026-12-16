"""Blender で評価済みの頭の位置・回転を Kakudoll MMD の --head-poses 用に書き出す。"""

import argparse
import csv
import math
from pathlib import Path
import sys

import bpy


def sample(rig, bone_name, scale):
    # ボーンの初期向き（ロールを含む）を取り除き、MMD の初期姿勢を回転 0 にする。
    obj = rig.evaluated_get(bpy.context.evaluated_depsgraph_get())
    bone = obj.pose.bones[bone_name]
    world = obj.matrix_world @ bone.matrix
    rotation = world.to_3x3() @ bone.bone.matrix_local.to_3x3().transposed()
    axes = rotation.transposed() @ rotation
    if (not rotation.determinant() > 0 or
            not all(abs(axes[i][j] - int(i == j)) <= 1e-4 for i in range(3) for j in range(3))):
        raise ValueError("頭部のワールド変換に拡大縮小、反転またはせん断があります。")
    x, y, z = world.translation
    q = rotation.to_quaternion().normalized()
    # Blender から MMD へ Y と Z を交換。座標系の向きが反転するので回転軸の符号も反転。
    row = (x / scale, z / scale, y / scale, -q.x, -q.z, -q.y, q.w)
    if not all(math.isfinite(v) and abs(v) <= 3.4028234e38 for v in row):
        raise ValueError("頭部姿勢が単精度の範囲外です。")
    return row


def export(armature, bone, output, import_scale, last_frame, first_frame=0, frame_zero=0):
    scene = bpy.context.scene
    rig = bpy.context.view_layer.objects.get(armature)
    if not rig or rig.type != "ARMATURE" or bone not in rig.pose.bones:
        raise ValueError("対象のアーマチュアと頭ボーンの名前を確認してください。")
    if rig.data.pose_position != "POSE":
        raise ValueError("アーマチュアをポーズ位置で表示してください。")
    if not math.isfinite(import_scale) or import_scale <= 0:
        raise ValueError("取り込み倍率は正の有限値が必要です。")
    if not 0 <= first_frame <= last_frame <= 10_000_000 or last_frame - first_frame >= 500_000:
        raise ValueError("MMD のフレーム番号は 0～10000000、出力は 1～500000 フレームです。")
    bounds = scene.bl_rna.functions["frame_set"].parameters["frame"]
    if frame_zero + first_frame < bounds.hard_min or frame_zero + last_frame > bounds.hard_max:
        raise ValueError("Blender のフレーム範囲を超えています。")
    if output.suffix.lower() != ".csv":
        raise ValueError("新規の CSV ファイル名を指定してください。")
    original = scene.frame_current, scene.frame_subframe
    # 既存 CSV は上書きしない。失敗時は今回作った未完成の出力だけを破棄する。
    stream = output.open("x", encoding="utf-8", newline="")
    try:
        with stream:
            writer = csv.writer(stream, lineterminator="\n")
            writer.writerow(("frame", "headX", "headY", "headZ", "qx", "qy", "qz", "qw"))
            try:
                for frame in range(first_frame, last_frame + 1):
                    scene.frame_set(frame_zero + frame)
                    try:
                        values = sample(rig, bone, import_scale)
                    except ValueError as error:
                        raise ValueError(f"MMD フレーム {frame} で {error}") from error
                    writer.writerow([frame, *(format(v, ".9g") for v in values)])
            finally:
                scene.frame_set(original[0], subframe=original[1])
    except BaseException:
        output.unlink(missing_ok=True)
        raise


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--armature", required=True, help="Blender のアーマチュアオブジェクト名")
    parser.add_argument("--bone", default="頭", help="Blender の頭ボーン名")
    parser.add_argument("--import-scale", type=float, required=True, help="MMD Tools での PMX と VMD の取り込み倍率")
    parser.add_argument("--frame-zero", type=int, default=0, help="MMD の 0 フレームに対応する Blender フレーム")
    parser.add_argument("--first-frame", type=int, default=0, help="MMD の開始フレーム")
    parser.add_argument("--last-frame", type=int, required=True, help="MMD の終了フレーム（含む）")
    parser.add_argument("--output", type=Path, required=True, help="出力先の新規 CSV")
    args = parser.parse_args(argv)
    export(**vars(args))
    print(f"Kakudoll head poses: {args.last_frame - args.first_frame + 1} frames")


if __name__ == "__main__":
    main(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
