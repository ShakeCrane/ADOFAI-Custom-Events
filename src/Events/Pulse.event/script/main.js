// Pulse (Light Tier — pure JS, smooth fade-in/out overlay pulse with clean disposal)
var activePulses = [];

function clearAll() {
  for (var i = 0; i < activePulses.length; i++) {
    pev.overlay.clearBox(activePulses[i].key);
  }
  activePulses = [];
}

function onRewind() { clearAll(); }
function onDispose() { clearAll(); }

function onTrigger(inst, ctx) {
  var p = inst.params || {};
  var duration = Math.max(0.05, Number(p.duration != null ? p.duration : 4));
  var startTime = ctx.isStartReplay && ctx.triggerTime > 0 ? ctx.triggerTime : ctx.songPosition;
  if (ctx.isStartReplay && ctx.songPosition >= startTime + duration) return;
  var cycles = Math.max(0.25, Number(p.cycles != null ? p.cycles : 2));
  var size = Math.max(0.01, Number(p.size != null ? p.size : 0.8));
  var drift = Math.max(0, Number(p.drift != null ? p.drift : 0.25));
  var color = String(p.color || "66ddff").replace(/^#/, "");

  activePulses.push({
    key: "pulse_" + inst.uid,
    startTime: startTime,
    duration: duration,
    cycles: cycles,
    size: size,
    drift: drift,
    color: color
  });
}

function onUpdate(ctx) {
  if (activePulses.length === 0) return;
  var alive = [];
  for (var i = 0; i < activePulses.length; i++) {
    var b = activePulses[i];
    var elapsed = ctx.songPosition - b.startTime;
    if (elapsed < 0 || elapsed >= b.duration) {
      pev.overlay.clearBox(b.key);
      continue;
    }
    alive.push(b);

    var t = elapsed / b.duration;
    var fadeIn = Math.min(1, t / 0.12);
    var fadeOut = Math.min(1, (1 - t) / 0.12);
    var env = fadeIn * fadeOut;
    var wave = 0.5 + 0.5 * Math.sin(t * b.cycles * Math.PI * 2);
    var scale = b.size * (0.12 + 0.08 * wave);
    var angle = t * Math.PI * 2;
    var cx = 0.5 + Math.cos(angle) * b.drift * 0.25;
    var cy = 0.5 + Math.sin(angle) * b.drift * 0.25;

    pev.overlay.setBox(b.key, {
      x: cx,
      y: cy,
      width: scale,
      height: scale * (16 / 9),
      alpha: env * (0.25 + 0.45 * wave),
      color: b.color
    });
  }
  activePulses = alive;
}
