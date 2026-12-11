// NoiseField — driver for the host's field primitive.
//
// All animation state is derived from t (seconds since this event's tile). The host keeps
// no cursor of its own, so pause, restart and checkpoint jumps stay in sync with the song.

function num(v, fallback) {
  var n = Number(v);
  return isFinite(n) ? n : fallback;
}

function bounded(value, fallback, min, max) {
  return Math.max(min, Math.min(max, num(value, fallback)));
}

function vec(value, x, y) {
  if (Array.isArray(value)) return [num(value[0], x), num(value[1], y)];
  if (value && typeof value === "object") return [num(value.x, x), num(value.y, y)];
  return [x, y];
}

function create(ctx, params) {
  var key = "noisefield";
  var alive = false;
  var moveSpeed = vec(params.noiseMoveSpeed, 0.15, 0);
  var preDuration = num(params.preDuration, 0);

  // The host reads live geometry, opacity, colour and tags from the decoration.
  // Keep the legacy field arguments for charts using the original frame renderer.
  var field = {
    invert: params.invert === true || String(params.invert).toLowerCase() === "true",
    coastWidth: bounded(params.coastWidth, 0.5, 0, 4),
    outlineWidth: bounded(params.outlineWidth, 0.045, 0.005, 0.5),
    touchOpacity: bounded(params.touchOpacity, 1, 0, 1),
    touchSize: bounded(params.touchSize, 1, 0, 3),
    animationSpeed: bounded(params.animationSpeed, 1, 0, 3),
    uv: [0, 0],
    shape: params.shape || "Rect",
    feather: num(params.feather, 0),

    brightness: num(params.noiseBrightness, 1),
    saturation: num(params.noiseSaturation, 1),
    sampleRate: num(params.noiseSampleRate, 1),
    lineOpacity: num(params.lineOpacity, 0.35),
    frameCount: Math.round(bounded(params.noiseFrameCount, 96, 2, 128)),
    evolveSpeed: num(params.noiseEvolveSpeed, 48),
    tiling: vec(params.noiseScale, 1, 1),
    color: params.color || "ff5454",

    fillOpacity: num(params.fillOpacity, 0.667),
    exposure: num(params.exposure, 0.15),
    edgeColor: params.edgeColor || "ff5454",
    edgeOpacity: num(params.edgeOpacity, 0.8),
    sparkColor: params.sparkColor || "ff5a5a",
    sparkOpacity: num(params.sparkOpacity, 1),
    glowColor: params.glowColor || "ff5454",
    glowOpacity: num(params.glowOpacity, 0.8),
    glowPasses: num(params.glowPasses, 5),
    displace: num(params.displace, 0.35),

    edgeDistance: num(params.edgeDistance, 0.7),
    edgeDetail: num(params.edgeDetail, 8),
    edgeThickness: Math.max(1, Math.round(num(params.edgeThickness, 1))),
    edgeMargin: num(params.edgeMargin, 0.6),
    edgeFragment: num(params.edgeFragment, 1),
    glitch: num(params.glitchRange, 0)
  };

  return {
    update: function (t) {
      if (!(t >= 0) || !isFinite(t)) return;
      var time = t * field.animationSpeed;
      var frame = Math.floor(time * field.evolveSpeed) % field.frameCount;
      field.frame = frame < 0 ? frame + field.frameCount : frame;
      field.uv[0] = time * moveSpeed[0];
      field.uv[1] = time * moveSpeed[1];
      field.pre = t < preDuration;

      // Frozen animation still follows moving decorations and planet contacts.
      var result = fx.field(key, field);
      if (result.ok) alive = true;
    },

    dispose: function () {
      if (alive && fx.fieldDestroy(key).ok) alive = false;
    }
  };
}
