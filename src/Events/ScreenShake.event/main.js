// A target may come before the tile carrying the event, so this script
// starts on the level clock. Resolve the target once the path is ready.
function create(ctx, params) {
  var strength = Math.min(10, Number(params.strength));
  var beats = Math.min(8, Number(params.duration));
  var target = params.target || [0, "ThisTile"];
  var offset = Number(target[0]) || 0;
  var fired = false;
  var start;
  var duration;

  function resolveTarget() {
    if (target[1] === "ThisTile" && offset === 0) {
      start = ctx.tileTime;
      duration = beats * ctx.tileSecondsPerBeat;
      return true;
    }

    var level = ctx.game.read("level");
    if (!level.ok || !level.value || !level.value.floorCount) return false;
    var last = level.value.floorCount - 1;
    var anchor = ctx.floorSeq;
    if (target[1] === "Start") anchor = 0;
    if (target[1] === "End") anchor = last;

    // Match the game's IDFromTile clamping at either end of the path.
    var index = Math.max(0, Math.min(last, anchor + offset));
    var floor = ctx.game.read("floor", { floor: index });
    if (!floor.ok || !floor.value || !(floor.value.speed > 0)) return false;
    start = floor.value.time;
    duration = beats * ctx.secondsPerBeat / floor.value.speed;
    return true;
  }

  return {
    update: function (t) {
      if (fired || !(strength > 0 && beats > 0) || t < 0) return;
      if (start === undefined && !resolveTarget()) return;
      var elapsed = t - start;
      if (elapsed < 0 || elapsed >= duration) return;

      var remaining = duration - elapsed;
      fired = fx.shake({ strength: strength * remaining / duration, duration: remaining }).ok;
    }
  };
}
