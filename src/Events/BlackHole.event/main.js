function finiteClamp(value, fallback, minimum, maximum) {
    var number = Number(value);
    if (!isFinite(number)) number = fallback;
    return Math.max(minimum, Math.min(maximum, number));
}

function create(ctx, params) {
    var key = "blackhole";
    var field = {
        distortion: finiteClamp(params.distortion, 1.0, 0.0, 2.5),
        radiusScale: finiteClamp(params.radiusScale, 1.0, 0.2, 1.0),
        coreSize: finiteClamp(params.coreSize, 0.26, 0.08, 0.65),
        ringWidth: finiteClamp(params.ringWidth, 0.06, 0.015, 0.2),
        ringIntensity: finiteClamp(params.ringIntensity, 1.6, 0.0, 3.0),
        falloff: finiteClamp(params.falloff, 1.5, 0.5, 4.0)
    };
    var disposed = false;

    return {
        update: function (time) {
            if (disposed || time < 0 || !isFinite(time)) return;
            fx.field(key, field);
        },
        dispose: function () {
            if (disposed) return;
            fx.fieldDestroy(key);
            disposed = true;
        }
    };
}
