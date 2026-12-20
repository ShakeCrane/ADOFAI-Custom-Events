import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import test from 'node:test'
import { compileGraph, blueprint } from '../shared/graph.js'
import { lintScript } from '../shared/script-check.js'
import { showcase } from '../shared/showcase.js'
import { simulateScript } from '../server/simulate.js'

const repoRoot = resolve(import.meta.dirname, '..', '..')

test('lintScript catches nonexistent pev.* calls, invalid native actions/props, and typos without executing code', () => {
  // Exact auditor negative counterexample
  const bad1 = lintScript('script/main.js', 'function onUpdate(ctx) { pev.nonexistent(); }')
  assert.equal(bad1.length, 1)
  assert.equal(bad1[0].severity, 'error')
  assert.equal(bad1[0].code, 'JS_API_UNKNOWN')

  // Unknown method on valid namespace
  const bad2 = lintScript('script/main.js', 'function onUpdate() { pev.camera.shake(1); }')
  assert.equal(bad2.some(d => d.severity === 'error' && d.code === 'JS_API_UNKNOWN'), true)

  // Calling namespace as function
  const bad3 = lintScript('script/main.js', 'function onUpdate() { pev.camera(1, 2); }')
  assert.equal(bad3.some(d => d.severity === 'error' && d.code === 'JS_API_NOT_CALLABLE'), true)

  // Property access on top-level function
  const bad4 = lintScript('script/main.js', 'function onUpdate() { pev.clock.foo(); }')
  assert.equal(bad4.some(d => d.severity === 'error' && d.code === 'JS_API_UNKNOWN'), true)

  // Unsupported native action in trigger & compile
  const bad5 = lintScript('script/main.js', 'function onTrigger(i) { pev.native.trigger("SetConditionalEvents", i.floor, {}); }')
  assert.equal(bad5.some(d => d.severity === 'error' && d.code === 'JS_NATIVE_ACTION_UNSUPPORTED'), true)

  const bad6 = lintScript('script/main.js', 'function onCompile(xs) { pev.native.emitCompile(0, "MoveCamera", {}); }')
  assert.equal(bad6.some(d => d.severity === 'error' && d.code === 'JS_NATIVE_ACTION_UNSUPPORTED'), true)

  // Compile-only property passed to live trigger
  const bad7 = lintScript('script/main.js', 'function onTrigger(i) { pev.native.trigger("Flash", i.floor, { duration: 1, angleOffset: 90 }); }')
  assert.equal(bad7.some(d => d.severity === 'error' && d.code === 'JS_NATIVE_PROP_UNSUPPORTED'), true)

  // Control key typo warning vs custom opaque key (no warning)
  const warn1 = lintScript('script/main.js', 'function onUpdate() { pev.controls.set("camera.scale", 1.5, 0); pev.controls.set("myMod.custom", 1, 0); }')
  assert.equal(warn1.length, 1)
  assert.equal(warn1[0].severity, 'warning')
  assert.equal(warn1[0].code, 'JS_CONTROL_KEY_UNKNOWN')

  // Mistyped lifecycle callback name warning
  const warn2 = lintScript('script/main.js', 'function onFrameUpdate(ctx) {}')
  assert.equal(warn2.length, 1)
  assert.equal(warn2[0].severity, 'warning')
  assert.equal(warn2[0].code, 'JS_CALLBACK_TYPO')

  // Comments, strings, regexes, property keys, and member-chained .pev must produce zero false positives
  const clean = lintScript('script/main.js', `
    // pev.nonexistent()
    /* pev.camera.bogus() */
    var s = "pev.nonexistent()";
    var t = \`hello \${pev.clock().beat} pev.nonexistent()\`;
    var r = /pev\\.nonexistent/g;
    var obj = { pev: { fake: 1 } };
    obj.pev.fake();
    var valid = pev.clock.call(null);
    function onCompile() { pev.native.emitCompile(1, "Flash", { duration: 1, angleOffset: 90, eventTag: "a", plane: "Foreground" }); }
    function onTrigger(i) { pev.native.trigger("Bloom", i.floor, { duration: 0.5, enabled: true, intensity: 50, color: "ffffff" }); }
  `)
  assert.deepEqual(clean, [])
})

test('all official script packages, Studio templates, and showcase pass lintScript and simulateScript cleanly', async () => {
  // 1. Official script packages
  for (const name of ['CameraWarp.event', 'ScreenShake.event', 'Pulse.event']) {
    const manifest = JSON.parse(await readFile(resolve(repoRoot, 'src/Events', name, 'manifest.json'), 'utf8'))
    const scriptSource = await readFile(resolve(repoRoot, 'src/Events', name, manifest.runtime.script), 'utf8')
    assert.deepEqual(lintScript(manifest.runtime.script, scriptSource), [], `${name} failed lintScript`)
    const ev = manifest.events?.[0] ?? manifest
    const report = simulateScript({ scriptSource, event: ev })
    assert.equal(report.ok, true, `${name} failed simulateScript: ${JSON.stringify(report.errors)}`)
    assert.equal(report.rewindCheck.clean, true, `${name} leaked state after rewind`)
    assert.equal(report.startReplayCheck.nativeTriggerFired, false, `${name} fired native trigger on startReplay`)
  }

  // 2. Studio graph blueprints
  for (const tpl of ['pulse', 'shake', 'spectrum', 'blank'] as const) {
    const { event, graph } = blueprint(tpl, 'studio.' + tpl)
    const js = compileGraph(graph, event)
    assert.deepEqual(lintScript('script/main.js', js), [], `blueprint ${tpl} failed lintScript`)
    const report = simulateScript({ scriptSource: js, event })
    assert.equal(report.ok, true, `blueprint ${tpl} failed simulateScript: ${JSON.stringify(report.errors)}`)
    assert.equal(report.rewindCheck.clean, true, `blueprint ${tpl} leaked state after rewind`)
  }

  // 3. Showcase hybrid script
  const sc = showcase('studio.show')
  const scJs = sc.sources['script/main.js']
  assert.deepEqual(lintScript('script/main.js', scJs), [])
  const scReport = simulateScript({
    scriptSource: scJs,
    event: sc.manifest.events[0],
    params: { flash: 'Live', camera: 'Add' },
  })
  assert.equal(scReport.ok, true, JSON.stringify(scReport.errors))
  assert.equal(scReport.rewindCheck.clean, true)
  assert.equal(scReport.startReplayCheck.nativeTriggerFired, false)
  assert.equal(scReport.play.nativeTriggers.length, 1)
  assert.ok(scReport.play.peakVisibleBoxes > 0)
  assert.equal(scReport.editorPreview.ran, true)
})

test('simulateScript catches runtime errors, infinite loops, eval escape, rewind leaks, and startReplay bugs', () => {
  const ev = { id: 'test.ev', kind: 'action' as const, category: 'VisualFx', params: [] }

  // Runtime nonexistent API error
  const r1 = simulateScript({ scriptSource: 'function onUpdate() { pev.nonexistent(); }', event: ev })
  assert.equal(r1.ok, false)
  assert.equal(r1.errors[0].stage, 'onUpdate')

  // Infinite loop timeout
  const r2 = simulateScript({ scriptSource: 'function onStart() { while (true) {} }', event: ev })
  assert.equal(r2.ok, false)
  assert.equal(r2.errors[0].stage, 'onStart')

  // Code generation (eval / Function) blocked
  const r3 = simulateScript({ scriptSource: 'function onStart() { eval("1+1"); }', event: ev })
  assert.equal(r3.ok, false)

  // Rewind leak detection (forgetting to clear internal active array!)
  const r4 = simulateScript({
    scriptSource: `
      var active = false;
      function onTrigger() { active = true; }
      function onUpdate() { if (active) pev.overlay.setBox("leak", { x: 0.5, y: 0.5, width: 0.2, height: 0.2, alpha: 1, color: "ffffff" }); }
      function onRewind() { /* BUG: forgot active = false */ }
    `,
    event: ev,
  })
  assert.equal(r4.ok, true)
  assert.equal(r4.rewindCheck.clean, false)
  assert.equal(r4.rewindCheck.postRewindVisibleBoxes, 1)
  assert.ok(r4.warnings.some(w => w.code === 'REWIND_STATE_LEAK'))

  // isStartReplay guard violation
  const r5 = simulateScript({
    scriptSource: `
      function onTrigger(inst) {
        pev.native.trigger("Flash", inst.floor, { plane: "Foreground", duration: 0.5, startColor: "ffffff", endColor: "ffffff", startOpacity: 50, endOpacity: 0 });
      }
    `,
    event: ev,
  })
  assert.equal(r5.ok, true)
  assert.equal(r5.startReplayCheck.nativeTriggerFired, true)
  assert.ok(r5.warnings.some(w => w.code === 'START_REPLAY_NATIVE_TRIGGER'))
})
