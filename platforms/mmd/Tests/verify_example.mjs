// Optional independent read of the synthetic example, Node 24 + babylon-mmd 1.3.0 in a scratch directory.
import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";

const [modules, ...stems] = process.argv.slice(2);
if (!modules || !stems.length) throw new Error("verify_example.mjs <node_modules> <output-stem> ...");
const base = pathToFileURL(resolve(modules, "babylon-mmd/esm/Loader/Parser") + "/");
// This version publishes extensionless relative imports for bundlers.
registerHooks({
    resolve(specifier, context, next) {
        if (context.parentURL?.startsWith(base.href) && specifier.startsWith("./") && !specifier.endsWith(".js")) {
            specifier += ".js";
        }
        return next(specifier, context);
    }
});
const { PmxReader } = await import(new URL("pmxReader.js", base));
const { VmdObject } = await import(new URL("vmdObject.js", base));
const read = path => Uint8Array.from(readFileSync(path)).buffer;
const close = (a, b) => assert.ok(Math.abs(a - b) < 1e-6, `${a} != ${b}`);
// The moving head follows the camera target. The fixed head sees its horizontal offset.
function orbit(frame, fixed = false) {
    const t = (60 - Math.abs(60 - frame)) / 60;
    let u = t;
    if (frame < 60) {
        const bezier = (s, a, b) => 3 * s * (1 - s) * (a * (1 - s) + b * s) / 127 + s ** 3;
        let lo = 0, hi = 1;
        for (let i = 0; i < 48; i++) {
            const s = (lo + hi) / 2;
            if (bezier(s, 40, 87) < t) lo = s;
            else hi = s;
        }
        u = bezier(lo, 0, 35);
    }
    const distance = 35 - 5 * t;
    const azimuth = -.8 + 1.3 * u + (fixed ? 0 : -.1 + .55 * t);
    const elevation = -.20 + .40 * u;
    const x = distance * Math.sin(azimuth) * Math.cos(elevation) - .1 + (fixed ? 2 * u : 0);
    const y = distance * Math.sin(elevation) - .2;
    const z = distance * Math.cos(azimuth) * Math.cos(elevation) - .3;
    return [30 + Math.atan2(x, z) * 180 / Math.PI, Math.atan2(y, Math.hypot(x, z)) * 180 / Math.PI];
}

const keys = [0, 2, 3, 4, 5];
for (const stem of stems) {
    const pmx = await PmxReader.ParseAsync(read(stem + ".pmx"));
    const vmd = VmdObject.ParseFromBuffer(read(stem + ".vmd"));
    const existing = pmx.morphs[1]?.name === "Shape1" ? 128 : 1;
    const parts = pmx.morphs[1]?.name === "KD_View_01_00" ? 2 : 1;
    const retake = parts === 2 ? VmdObject.ParseFromBuffer(read(stem + "-retake.vmd")) : null;
    assert.equal(pmx.morphs.length, existing + parts * keys.length);
    assert.equal(pmx.morphs[0].name, "元の表情");
    if (existing === 128) {
        assert.equal(pmx.header.morphIndexSize, 2);
        for (let i = 1; i < existing; i++) assert.equal(pmx.morphs[i].name, "Shape" + i);
        for (const vertex of pmx.vertices) {
            assert.equal(vertex.weightType, 2);
            assert.deepEqual([...vertex.boneWeight.boneIndices], [1, 0, 0, 0]);
            assert.deepEqual([...vertex.boneWeight.boneWeights], [.75, .25, 0, 0]);
        }
    }
    const moving = vmd.boneKeyFrames.length !== 0;
    const original = moving ? 3 : 0;
    if (moving) {
        assert.equal(vmd.boneKeyFrames.length, 6);
        assert.equal(vmd.boneKeyFrames.get(3).boneName, "頭");
        assert.equal(pmx.bones[1].name, "頭");
        assert.equal(pmx.rigidBodies.length, pmx.vertices.length === 7 ? 1 : 0);
        for (let i = 0; i < original; i++) {
            const sample = vmd.morphKeyFrames.get(i);
            assert.equal(sample.morphName, "元の表情");
            assert.equal(sample.frameNumber, 60 * i);
            close(sample.weight, i === 1 ? .88 : .15);
        }
    }
    const perPart = 121 * keys.length;
    assert.equal(vmd.morphKeyFrames.length, original + parts * perPart);
    if (retake) assert.equal(retake.morphKeyFrames.length, vmd.morphKeyFrames.length);
    for (let k = 0; k < parts * keys.length; k++) {
        const part = Math.floor(k / keys.length);
        const idx = k % keys.length;
        const key = keys[idx];
        const morph = pmx.morphs[k + existing];
        assert.equal(morph.name, (parts === 2 ? `KD_View_0${part + 1}_0` : "KD_View_0") + key);
        assert.equal(morph.type, 1);
        assert.deepEqual([...morph.indices], [4 * part, 4 * part + 3]);
        [0.1 * (key + 1), 0.2, 0.3, -0.2, 0.4, 0].forEach((v, i) => close(morph.positions[i], v));
        for (let i = 0; i <= 120; i++) {
            const index = original + i * keys.length + idx;
            const sample = vmd.morphKeyFrames.get(part * perPart + index);
            assert.equal(sample.frameNumber, i);
            assert.equal(sample.morphName, morph.name);
            const [yaw, pitch] = moving || part ? orbit(i, part === 1) : [i * 3 - 180, 30 * Math.sin(i * Math.PI / 60)];
            const col = key % 3;
            let wx = Math.max(0, 1 - Math.abs((col - 1) * 90 - yaw) / 90);
            if (Math.abs(yaw) > 90) {
                const t = Math.max(0, (150 - Math.abs(yaw)) / 60);
                wx = (col === (yaw > 0 ? 2 : 0)) ? t * t * (3 - 2 * t) : 0;
            }
            const up = (1 + pitch / 30) / 2;
            close(sample.weight, wx * (key >= 3 ? up : 1 - up));
            if (retake) {
                const changed = retake.morphKeyFrames.get(part * perPart + index);
                assert.equal(changed.morphName, morph.name);
                assert.equal(changed.frameNumber, i);
                assert.equal(changed.weight, vmd.morphKeyFrames.get(index).weight);
            }
        }
    }
    console.log(`PASS PMX ${pmx.header.version.toFixed(1)} + VMD, ${existing} existing, ${keys.length * parts} added morphs and ${perPart * parts} weights`);
}
