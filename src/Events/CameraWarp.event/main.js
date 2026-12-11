// The native Flash understands the same Ease enum as the editor. Shake uses
// seconds, while Flash takes beats at the event's tile.
function create(ctx, params) {
  var beat = ctx.tileSecondsPerBeat || ctx.secondsPerBeat || 0.5;
  var duration = Math.min(16, Number(params.duration)) * beat;
  var strength = Math.min(2, Number(params.strength));
  var color = params.color || "ffffff";
  var shook = false;
  var flashed = false;
  var pending = null;
  var fallback = false;

  function flash(remaining, alpha) {
    if (!fallback) {
      var request = ctx.game.native("Flash", {
        plane: "Foreground",
        duration: remaining / beat,
        startColor: color,
        endColor: color,
        startOpacity: 100 * alpha,
        endOpacity: 0,
        ease: params.ease || "OutQuad"
      }, ctx.floorSeq);
      if (request.ok) {
        pending = request.value;
        return;
      }
      fallback = true;
    }
    flashed = fx.flash({ color: color, duration: remaining, alpha: alpha }).ok;
  }

  return {
    update: function (t) {
      if (!(strength > 0 && t >= 0 && t < duration)) return;
      var remaining = duration - t;
      var amplitude = strength * remaining / duration;
      if (!flashed && pending === null) flash(remaining, 0.35 * amplitude);
      if (!shook) shook = fx.shake({ strength: 0.05 * amplitude, duration: remaining }).ok;
    },

    // A queued native operation can still fail once the game executes it.
    onGameEvent: function (event) {
      if (event.type !== "operation" || event.data.id !== pending) return;
      pending = null;
      flashed = event.data.ok;
      fallback = !flashed;
    }
  };
}
