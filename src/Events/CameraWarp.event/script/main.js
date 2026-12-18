// CameraWarp (Light Tier — pure JS, zero trust prompt)
var activeWarps = [];
var wasActive = false;

function onRewind() {
  activeWarps = [];
  if (wasActive) {
    pev.camera.clearDelta();
    wasActive = false;
  }
}

function onDispose() {
  activeWarps = [];
  pev.camera.clearDelta();
  wasActive = false;
}

function onTrigger(inst, ctx) {
  var p = inst.params || {};
  var strength = Math.max(0, Number(p.strength != null ? p.strength : 0.8));
  var beats = Math.max(0, Number(p.duration != null ? p.duration : 2));
  var ease = String(p.ease || "OutQuad");
  var color = String(p.color || "ffffff").replace(/^#/, "");
  if (!isFinite(beats) || !isFinite(strength) || beats <= 0 || strength <= 0) return;

  var durSec = pev.chart.beatsToSeconds(beats, ctx.floor);
  if (!isFinite(durSec) || durSec <= 0.001) return;

  var startTime = (typeof ctx.triggerTime === "number" && isFinite(ctx.triggerTime))
    ? ctx.triggerTime
    : ctx.songPosition;

  // On mid-chart start replay, skip warps that already finished before the start point,
  // and seamlessly resume only the remaining portion of an in-flight warp without re-flashing.
  if (ctx.isStartReplay) {
    if (ctx.songPosition >= startTime + durSec) return;
  } else {
    // Trigger native ADOFAI Flash with the chosen easing & color
    pev.native.trigger("Flash", ctx.floor, {
      duration: beats,
      plane: "Foreground",
      startColor: color,
      startOpacity: Math.min(100, Math.round(strength * 45)),
      endColor: color,
      endOpacity: 0,
      ease: ease
    });
  }

  activeWarps.push({
    startTime: startTime,
    duration: durSec,
    strength: strength,
    seed: (ctx.floor * 13 + 7) * 1.37
  });
}

function onUpdate(ctx) {
  if (activeWarps.length === 0) {
    if (wasActive) {
      pev.camera.clearDelta();
      wasActive = false;
    }
    return;
  }

  var dx = 0, dy = 0, rot = 0, zoom = 1;
  var alive = [];

  for (var i = 0; i < activeWarps.length; i++) {
    var w = activeWarps[i];
    var elapsed = ctx.songPosition - w.startTime;
    if (elapsed >= w.duration) continue;
    alive.push(w);
    if (elapsed < 0) continue;

    var t = elapsed / w.duration;
    var env = (1 - t) * (1 - t);
    var phase = elapsed * 28 + w.seed;
    dx += Math.sin(phase) * w.strength * 0.25 * env;
    dy += Math.cos(phase * 1.31) * w.strength * 0.25 * env;
    rot += Math.sin(phase * 0.73) * w.strength * 2.5 * env;
    zoom *= (1 - 0.06 * w.strength * env);
  }

  activeWarps = alive;
  if (dx !== 0 || dy !== 0 || rot !== 0 || zoom !== 1) {
    pev.camera.setDelta(dx, dy, rot, zoom);
    wasActive = true;
  } else if (wasActive) {
    pev.camera.clearDelta();
    wasActive = false;
  }
}
