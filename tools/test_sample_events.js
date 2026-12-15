// Run with node --test tools/test_sample_events.js. Each instance gets its own
// script scope. Snapshot arguments at the call boundary just as the host does.
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const { test } = require("node:test");
const vm = require("node:vm");

function sample(name, overrides = {}, game = {}) {
  const state = name === "NoiseFieldState";
  const dir = path.join(__dirname, "../src/Events", (state ? "NoiseField" : name) + ".event");
  const read = file => readFileSync(path.join(dir, file), "utf8");
  const manifest = JSON.parse(read(state ? "included/state.json" : "event.json"));
  const params = Object.fromEntries(manifest.params.map(p => [p.name, p.default]));
  const ctx = { floorSeq: 3, tileTime: 2, secondsPerBeat: 0.5, tileSecondsPerBeat: 0.25, game };
  const calls = [];
  const replies = {};
  const fx = new Proxy({}, {
    get: (_, method) => (...args) => {
      calls.push({ method, args: JSON.parse(JSON.stringify(args)) });
      return replies[method]?.shift() ?? { ok: true };
    }
  });
  const scope = vm.createContext({ fx });
  vm.runInContext(read(manifest.entry), scope, { filename: manifest.entry });
  const instance = scope.create(ctx, Object.assign(params, overrides));
  function tick(...times) {
    for (const t of times) {
      ctx.time = manifest.clock === "level" ? t : t + ctx.tileTime;
      instance.update(t);
    }
    return calls.at(-1)?.args.at(-1);
  }
  return { instance, calls, replies, tick };
}

test("CameraWarp sends native beats and opacity, retrying only the failed effect", () => {
  const requests = [];
  const s = sample("CameraWarp", { ease: "InSine", color: "55ccff" }, {
    native(type, values, floor) {
      requests.push({ type, values, floor });
      return { ok: true, value: 8 };
    }
  });
  s.replies.shake = [{ ok: false }, { ok: true }];
  s.tick(-1, 0.25, 0.375);
  assert.equal(requests.length, 1);
  const { type, values, floor } = requests[0];
  assert.deepEqual([type, floor, values.plane, values.ease, values.duration, values.startColor],
    ["Flash", 3, "Foreground", "InSine", 1, "55ccff"]);
  assert.ok(Math.abs(values.startOpacity - 14) < 1e-8);
  assert.deepEqual(s.calls.map(c => c.args[0].duration), [0.25, 0.125]);
  s.instance.onGameEvent({ type: "operation", data: { id: 9, ok: false } });
  s.tick(0.4);
  s.instance.onGameEvent({ type: "operation", data: { id: 8, ok: false } });
  s.tick(0.4375, 0.45);
  assert.deepEqual(s.calls.map(c => c.method), ["shake", "shake", "flash"]);
  assert.equal(s.calls[2].args[0].duration, 0.0625);
});

test("CameraWarp falls back immediately on rejection without retriggering shake", () => {
  const s = sample("CameraWarp", {}, { native: () => ({ ok: false }) });
  s.replies.flash = [{ ok: false }];
  s.tick(0, 0.1, 0.2);
  assert.deepEqual(s.calls.map(c => c.method), ["flash", "shake", "flash"]);
});

test("zero strength, zero duration and expired effects leave the camera alone", () => {
  for (const name of ["ScreenShake", "CameraWarp"]) {
    for (const params of [{ strength: 0 }, { duration: 0 }, {}]) {
      const s = sample(name, params);
      if (Object.keys(params).length) s.tick(0, 2);
      else s.tick(4);
      assert.equal(s.calls.length, 0);
    }
  }
});

test("ScreenShake resolves both sides of the carrier and uses target speed", () => {
  for (const [target, index] of [
    [[-2, "ThisTile"], 1], [[2, "Start"], 2], [[-1, "End"], 4],
    [[99, "ThisTile"], 5], [[-2, "Start"], 0]
  ]) {
    const reads = [];
    const s = sample("ScreenShake", { target, duration: 2 }, {
      read(domain, query) {
        if (domain === "level") return { ok: true, value: { floorCount: 6 } };
        assert.equal(domain, "floor");
        reads.push(query.floor);
        return { ok: true, value: { time: index, speed: 4 } };
      }
    });
    s.tick(index - 0.1, index, index + 0.1);
    assert.deepEqual(reads, [index]);
    assert.deepEqual(s.calls, [{ method: "shake", args: [{ strength: 1, duration: 0.25 }] }]);
  }
});

test("ScreenShake retries missing camera within its window and keeps instances independent", () => {
  const a = sample("ScreenShake");
  const b = sample("ScreenShake");
  a.replies.shake = [{ ok: false }];
  a.tick(1.9, 2, 2.0625, 2.1);
  b.tick(2.0625, 2.125);
  assert.equal(a.calls.length, 2);
  assert.equal(b.calls.length, 1);
  assert.deepEqual(a.calls[1], b.calls[0]);
  assert.deepEqual(b.calls[0].args[0], { strength: 0.5, duration: 0.0625 });
});

test("Pulse has smooth boundaries, deterministic motion, and one release per lifetime", () => {
  const s = sample("Pulse");
  s.tick(-1, 4);
  assert.equal(s.calls.length, 0);
  s.replies.create = [{ ok: false }];
  assert.equal(s.tick(0).alpha, 0);
  const middle = s.tick(1);
  assert.equal(middle.x, 0.25);
  assert.equal(middle.angle, 90);
  assert.ok(s.tick(3.99).alpha < 0.01);
  s.tick(4, 5);
  assert.deepEqual(s.tick(1), middle);
  s.instance.dispose();
  s.instance.dispose();
  assert.deepEqual(s.calls.map(c => c.method), ["create", "create", "set", "destroy", "create", "destroy"]);
});

test("NoiseField sanitizes legacy vectors and derives each frame from song time", () => {
  const s = sample("NoiseField", {
    noiseMoveSpeed: [0.5, "bad"], noiseScale: { x: 2, y: Infinity },
    noiseEvolveSpeed: -1, noiseFrameCount: 8, preDuration: 1
  });
  const first = s.tick(0.5);
  assert.deepEqual(first.uv, [0.25, 0]);
  assert.deepEqual(first.tiling, [2, 1]);
  assert.equal(first.frame, 7);
  assert.equal(first.pre, true);
  assert.equal(s.tick(1).pre, false);
  assert.deepEqual(s.tick(0.5), first);
  s.instance.dispose();
  s.instance.dispose();
  assert.equal(s.calls.filter(c => c.method === "fieldDestroy").length, 1);

  const frozen = sample("NoiseField", { animationSpeed: 0, touchOpacity: 0, touchSize: 0 });
  assert.deepEqual(frozen.tick(1), frozen.tick(5));
  assert.equal(frozen.calls.length, 2);
  assert.equal(frozen.calls[0].args[1].touchOpacity, 0);
});

test("NoiseField State retries, switches exactly on time and restores warning on rewind", () => {
  const s = sample("NoiseFieldState", { tag: "  a b ", action: "WarnThenActive" });
  s.replies.tagValue = [{ ok: false }];
  s.tick(-0.1, 0, 0.1, 0.4, 0.5, 2, 0.2);
  assert.deepEqual(s.calls.map(c => c.args[0].value), ["Ready", "Ready", "Active", "Ready"]);
  assert.equal(s.calls[0].args[0].tag, "a b");
  const blank = sample("NoiseFieldState", { tag: "  " });
  blank.tick(0);
  assert.equal(blank.calls.length, 0);
});

test("Video enforces a known trim end before metadata and respects hold on rewind", () => {
  for (const holdEnd of [false, true]) {
    const s = sample("Video", { file: "clip.mp4", start: 2, trimStart: 1, trimEnd: 3, speed: 2, holdEnd });
    s.replies.video = [{ ok: true, duration: 2 }];
    const first = s.tick(3.5);
    assert.deepEqual([first.time, first.playing, first.visible], [3, false, holdEnd]);
    assert.equal(s.tick(4).time, 2);
    const before = s.tick(2);
    assert.deepEqual([before.time, before.playing, before.visible], [1, false, true]);
    const playing = s.tick(2.75);
    assert.deepEqual([playing.time, playing.playing, playing.visible], [1.5, true, true]);
  }
});

test("Video leaves wrapping to the decoder and skips empty paths", () => {
  const s = sample("Video", { file: "clip.mp4", trimEnd: 2, loop: true, holdEnd: false });
  s.replies.video = [{ ok: true, duration: 1 }];
  const frame = s.tick(2, 6);
  assert.deepEqual([frame.time, frame.visible, frame.playing], [4, true, true]);
  const empty = sample("Video");
  empty.tick(2);
  empty.instance.dispose();
  assert.equal(empty.calls.length, 0);
});

test("Video preserves legacy rate fallback and clamps malformed controls", () => {
  const s = sample("Video", { file: "clip.mp4", speed: 0, volume: 120, mode: "Unknown" });
  const frame = s.tick(3);
  assert.deepEqual([frame.time, frame.speed, frame.volume, frame.fit], [1, 1, 1, "Fit"]);
  s.instance.dispose();
  s.instance.dispose();
  assert.equal(s.calls.filter(c => c.method === "videoDestroy").length, 1);
});

test("ColorGrading reaches full weight again after rewind and shortens a late replacement", () => {
  const s = sample("ColorGrading", { duration: 4, ease: "Linear" });
  s.replies.screen = [{ ok: false }];
  s.tick(0.25, 0.5, 0.5, 1, 2, 0.125, 1, 2);
  assert.deepEqual(s.calls.map(c => c.args[0].weight), [0.25, 0.5, 1, 0.125, 1]);
  assert.equal(s.calls[1].args[0].fade, 0.5);
  s.instance.dispose();
  s.instance.dispose();
  assert.equal(s.calls.filter(c => c.method === "screenClear").length, 1);
});

test("ColorGrading detects partial curves and handles disabled, static and invalid presets", () => {
  const disabled = sample("ColorGrading", { enabled: false });
  disabled.tick(0, 1);
  assert.equal(disabled.calls.length, 0);
  const s = sample("ColorGrading", {
    curveMaster: "0.2,0.2; ,0.9;0.8,0.8", lutPreset: "constructor", lutFile: " scene.cube "
  });
  const grade = s.tick(0, 1, 2);
  assert.equal(s.calls.length, 1);
  assert.equal(grade.floats._CurveEnabled, 1);
  assert.deepEqual(grade.curves._CurveTex.master, [0.2, 0.2, 0.8, 0.8]);
  assert.equal(grade.lut.path, "scene.cube");
  assert.equal(sample("ColorGrading").tick(0).floats._CurveEnabled, 0);
});


test("BlackHole clamps lens parameters and releases its field exactly once", () => {
  const s = sample("BlackHole", {
    distortion: 9,
    radiusScale: 0,
    coreSize: 0.01,
    ringWidth: 1,
    ringIntensity: -2,
    falloff: 9
  });
  assert.equal(s.tick(-1), undefined);
  const field = s.tick(0);
  assert.deepEqual(field, {
    distortion: 2.5,
    radiusScale: 0.2,
    coreSize: 0.08,
    ringWidth: 0.2,
    ringIntensity: 0,
    falloff: 4
  });
  assert.equal(s.calls[0].method, "field");
  assert.equal(s.calls[0].args[0], "blackhole");
  s.instance.dispose();
  s.instance.dispose();
  assert.deepEqual(s.calls.map(c => c.method), ["field", "fieldDestroy"]);
});

test("BlackHole render workers group by native depth and produce the declared buffer layout", () => {
  const dir = path.join(__dirname, "../src/Events/BlackHole.event/workers");
  const planScope = vm.createContext({});
  vm.runInContext(readFileSync(path.join(dir, "render-plan.js"), "utf8"), planScope);
  const plan = planScope.updateController({
    Items: [
      {
        SortingLayer: 1, SortingOrder: 20, UnityLayer: 0,
        X: 0.1, Y: -0.2, HalfX: 0.5, HalfY: 0.4, Angle: 0.2, Opacity: 0.8,
        Red: 1, Green: 0.5, Blue: 0.25,
        Parameters: JSON.stringify({ distortion: 4, radiusScale: 0.1, coreSize: 0.01, ringWidth: 0.3, ringIntensity: 4, falloff: 8 })
      },
      {
        SortingLayer: 1, SortingOrder: 20, UnityLayer: 0,
        X: -0.3, Y: 0.25, HalfX: 0.3, HalfY: 0.3, Angle: 0, Opacity: 1,
        Red: 0.2, Green: 0.4, Blue: 0.8,
        Parameters: "{}"
      },
      {
        SortingLayer: 1, SortingOrder: 21, UnityLayer: 0,
        X: 0, Y: 0, HalfX: 0.2, HalfY: 0.2, Angle: 0, Opacity: 1,
        Red: 1, Green: 1, Blue: 1,
        Parameters: "{}"
      }
    ]
  });
  assert.equal(plan.groups.length, 2);
  assert.deepEqual(Array.from(plan.groups[0].members), [0, 1]);
  assert.deepEqual(Array.from(plan.groups[1].members), [2]);
  assert.equal(plan.groups[0].data[0].length, 16);
  assert.deepEqual(Array.from(plan.groups[0].data[0].slice(5, 12)), [2.5, 0.2, 0.08, 0.2, 3, 4, 0.8]);

  const groupScope = vm.createContext({});
  vm.runInContext(readFileSync(path.join(dir, "render-group.js"), "utf8"), groupScope);
  const result = groupScope.updateController({ Group: plan.groups[0], Aspect: 1.7777778 });
  assert.equal(result.compute.holeCount, 2);
  assert.equal(result.buffers.holes.length, 2);
  assert.equal(result.conditions.showBlackHole, true);
  assert.equal(result.compute.aspect, 1.7777778);
  assert.equal(result.vector, null);
});


test("BlackHole field CPU fallback is valid, bounded and visually transparent", () => {
  const dir = path.join(__dirname, "../src/Events/BlackHole.event/workers");
  const requestScope = vm.createContext({});
  vm.runInContext(readFileSync(path.join(dir, "frame-request.js"), "utf8"), requestScope);
  const request = requestScope.updateController({ width: 4, height: 3, members: [{ id: 1 }] });
  assert.equal(request.bucket, 96);
  assert.equal(request.alpha, 0);
  assert.deepEqual(Array.from(request.textureOffset), [0, 0]);
  assert.equal(request.request.WidthWorld, 4);
  assert.equal(request.request.HeightWorld, 3);
  assert.equal(request.request.FrameCount, 1);

  const planScope = vm.createContext({});
  vm.runInContext(readFileSync(path.join(dir, "frame-plan.js"), "utf8"), planScope);
  assert.deepEqual(JSON.parse(JSON.stringify(planScope.updateController({ request: request.request }))),
    { width: 1, height: 1, frames: 1 });

  const calls = [];
  const frameScope = vm.createContext({
    __compute: command => {
      const parsed = JSON.parse(command);
      calls.push(parsed);
      return calls.length;
    }
  });
  vm.runInContext(readFileSync(path.join(dir, "frame-program.js"), "utf8"), frameScope);
  assert.deepEqual(Array.from(frameScope.computeVector({ width: 1, height: 1 })), [2]);
  assert.equal(calls[0].op, "pixelFill");
  assert.equal(calls[1].op, "pixelPack");
  assert.deepEqual(Array.from(calls[1].channels), [1, 1, 1, 1]);
});
