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
const keys = [0, 2, 3, 4, 5];
for (const stem of stems) {
    const pmx = await PmxReader.ParseAsync(read(stem + ".pmx"));
    const vmd = VmdObject.ParseFromBuffer(read(stem + ".vmd"));
    assert.equal(pmx.morphs.length, 6);
    assert.equal(pmx.morphs[0].name, "元の表情");
    assert.equal(vmd.morphKeyFrames.length, 121 * keys.length);
    for (const [idx, key] of keys.entries()) {
        const morph = pmx.morphs[idx + 1];
        assert.equal(morph.name, "KD_View_0" + key);
        assert.equal(morph.type, 1);
        assert.deepEqual([...morph.indices], [0, 3]);
        [0.1 * (key + 1), 0.2, 0.3, -0.2, 0.4, 0].forEach((v, i) => close(morph.positions[i], v));
        for (let i = 0; i <= 120; i++) {
            const sample = vmd.morphKeyFrames.get(i * keys.length + idx);
            assert.equal(sample.frameNumber, i);
            assert.equal(sample.morphName, morph.name);
            const yaw = i * 3 - 180;
            const col = key % 3;
            let wx = Math.max(0, 1 - Math.abs((col - 1) * 90 - yaw) / 90);
            if (Math.abs(yaw) > 90) {
                const t = Math.max(0, (150 - Math.abs(yaw)) / 60);
                wx = (col === (yaw > 0 ? 2 : 0)) ? t * t * (3 - 2 * t) : 0;
            }
            const up = (1 + Math.sin(i * Math.PI / 60)) / 2;
            close(sample.weight, wx * (key >= 3 ? up : 1 - up));
        }
    }
    console.log(`PASS PMX ${pmx.header.version.toFixed(1)} + VMD, 5 morphs and 605 weights`);
}
