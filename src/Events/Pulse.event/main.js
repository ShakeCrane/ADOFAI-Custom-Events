// All motion follows tile-relative song time, including checkpoint jumps.
function bounded(value, fallback, min, max) {
  var n = Number(value);
  return isFinite(n) ? Math.max(min, Math.min(max, n)) : fallback;
}

function create(ctx, params) {
  var key = "pulse";
  var alive = false;
  var duration = bounded(params.duration, 4, 0.25, 32);
  var cycles = bounded(params.cycles, 2, 0.25, 32);
  var size = bounded(params.size, 0.8, 0.01, 3);
  var drift = bounded(params.drift, 0.25, 0, 1);
  var fade = Math.min(0.12, duration / 4);

  function clear() {
    if (alive && fx.destroy(key).ok) alive = false;
  }

  return {
    update: function (t) {
      if (!(t >= 0 && t < duration)) {
        clear();
        return;
      }

      var p = t / duration;
      var angle = p * Math.PI * 2;
      var wave = Math.sin(angle * cycles);
      var edge = Math.min(1, t / fade, (duration - t) / fade);
      var envelope = edge * edge * (3 - 2 * edge);
      var state = {
        color: params.color || "66ddff",
        x: Math.sin(angle) * drift,
        y: Math.cos(angle) * drift * 0.5,
        scale: size * (1 + wave * 0.25),
        alpha: 0.35 * (0.6 + 0.4 * wave) * envelope,
        angle: p * 360
      };
      if (alive) fx.set(key, state);
      else alive = fx.create(key, state).ok;
    },

    dispose: clear
  };
}
