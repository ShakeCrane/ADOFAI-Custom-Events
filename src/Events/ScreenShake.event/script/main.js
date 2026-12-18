// ScreenShake (Light Tier — pure JS, target-tile BPM-aware composable camera delta)
var scheduledShakes = [];
var wasActive = false;

function onStart(instances) {
  scheduledShakes = [];
  if (wasActive) {
    pev.camera.clearDelta();
    wasActive = false;
  }
  if (!instances) return;
  for (var i = 0; i < instances.length; i++) {
    var inst = instances[i];
    if (!inst || !inst.enabled || inst.kind !== "action") continue;
    var p = inst.params || {};
    var strength = Math.max(0, Number(p.strength != null ? p.strength : 1.0));
    var beats = Math.max(0, Number(p.duration != null ? p.duration : 0.5));
    if (!isFinite(strength) || !isFinite(beats) || strength <= 0 || beats <= 0) continue;

    var target = p.target;
    var offset = 0;
    var rel = "ThisTile";
    if (Array.isArray(target) && target.length >= 2) {
      offset = Number(target[0]) | 0;
      rel = String(target[1] || "ThisTile");
    }
    var targetFloor = pev.chart.resolveTargetFloor(inst.floor | 0, rel, offset);
    var startTime = pev.chart.floorToSeconds(targetFloor);
    var angleOffset = Number(p.angleOffset != null ? p.angleOffset : 0);
    if (isFinite(angleOffset) && angleOffset !== 0) {
      startTime += pev.chart.beatsToSeconds(angleOffset / 180.0, targetFloor);
    }
    var durSec = pev.chart.beatsToSeconds(beats, targetFloor);
    if (!isFinite(durSec) || durSec <= 0.001) continue;

    scheduledShakes.push({
      startTime: startTime,
      duration: durSec,
      strength: strength,
      seed: (targetFloor * 31 + i * 17 + 3) * 0.71
    });
  }
}

function onRewind() {
  if (wasActive) {
    pev.camera.clearDelta();
    wasActive = false;
  }
}

function onDispose() {
  scheduledShakes = [];
  pev.camera.clearDelta();
  wasActive = false;
}

function onUpdate(ctx) {
  if (scheduledShakes.length === 0) {
    if (wasActive) {
      pev.camera.clearDelta();
      wasActive = false;
    }
    return;
  }
  var dx = 0, dy = 0, rot = 0;
  var any = false;

  for (var i = 0; i < scheduledShakes.length; i++) {
    var s = scheduledShakes[i];
    var elapsed = ctx.songPosition - s.startTime;
    if (elapsed < 0 || elapsed >= s.duration) continue;
    any = true;
    var t = elapsed / s.duration;
    var decay = (1 - t) * (1 - t);
    var phase = elapsed * 46 + s.seed;
    dx += Math.sin(phase) * s.strength * 0.3 * decay;
    dy += Math.cos(phase * 1.37) * s.strength * 0.3 * decay;
    rot += Math.sin(phase * 0.89) * s.strength * 1.4 * decay;
  }

  if (any) {
    pev.camera.setDelta(dx, dy, rot, 1);
    wasActive = true;
  } else if (wasActive) {
    pev.camera.clearDelta();
    wasActive = false;
  }
}
