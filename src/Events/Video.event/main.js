// Video — driver for the host's video surface.
//
// The surface is a decoration: where it sits, how big it is, how it is rotated, its colour,
// opacity, depth and tag all live on the decoration row, which the editor gizmo and the
// engine's own MoveDecorations tweens write. Sending them from here would make the script
// fight the engine, so this file only decides *when* in the media the picture should be.
//
// Timing is expressed as an absolute media position, never as a delta. The host reconciles
// toward it, so pause, restart, checkpoint jumps and editor scrubbing all stay correct
// without the script tracking elapsed time.

function num(value, fallback) {
  var n = Number(value);
  return isFinite(n) ? n : fallback;
}

function bounded(value, fallback, min, max) {
  return Math.max(min, Math.min(max, num(value, fallback)));
}

function create(ctx, params) {
  var key = "video";
  var file = String(params.file || "").trim();
  // Legacy rows can use zero for the default playback rate.
  var speed = num(params.speed, 1);
  speed = speed <= 0.0001 ? 1 : Math.max(0.05, Math.min(8, speed));
  var trimStart = bounded(params.trimStart, 0, 0, 36000);
  var trimEnd = bounded(params.trimEnd, 0, 0, 36000);
  var holdEnd = params.holdEnd !== false;
  var beat = ctx.tileSecondsPerBeat || ctx.secondsPerBeat || 0.5;
  var begin = num(ctx.tileTime, 0) + bounded(params.start, 0, -3600, 3600) * beat;
  var end = trimEnd > trimStart ? trimEnd : Infinity;
  var requested = false;
  var surface = {
    file: file,
    loop: params.loop === true,
    speed: speed,
    trimStart: trimStart,
    trimEnd: trimEnd,
    volume: bounded(params.volume, 100, 0, 100) / 100,
    muted: params.muted !== false,
    fit: params.mode === "Fill" || params.mode === "Stretch" ? params.mode : "Fit"
  };

  return {
    update: function () {
      if (!file) return;
      var elapsed = num(ctx.time, 0) - begin;
      var media = trimStart + Math.max(0, elapsed) * speed;
      // An explicit end applies even on the first seek, before the decoder
      // reports its length. The host wraps looping clips in the actual window.
      var finished = elapsed >= 0 && !surface.loop && media >= end;
      surface.time = finished ? end : media;
      surface.playing = elapsed >= 0 && !finished;
      surface.visible = !finished || holdEnd;

      requested = true;
      var result = fx.video(key, surface);
      if (result && typeof result.duration === "number" && result.duration > 0) {
        end = trimEnd > trimStart ? Math.min(trimEnd, result.duration) : result.duration;
      }
    },

    dispose: function () {
      if (requested && fx.videoDestroy(key).ok) requested = false;
    }
  };
}
