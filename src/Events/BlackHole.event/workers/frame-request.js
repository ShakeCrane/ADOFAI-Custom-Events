// CPU compatibility fallback for the scene-dependent lens effect.
// The actual refraction is rendered by the package's depth-aware GPU compositor.
// Returning alpha 0 keeps the legacy sprite path transparent when GPU rendering is active.
function finite(value, fallback) {
    var n = Number(value);
    return isFinite(n) ? n : fallback;
}

function updateController(input) {
    var width = Math.max(0.1, finite(input && input.width, 1));
    var height = Math.max(0.1, finite(input && input.height, 1));
    var members = input && Array.isArray(input.members) ? input.members.length : 0;
    var request = {
        WidthWorld: width,
        HeightWorld: height,
        CenterX: finite(input && input.centerX, 0),
        CenterY: finite(input && input.centerY, 0),
        TargetPixelWidth: 96,
        FrameCount: 1,
        Seed: 0,
        Margin: 0,
        Members: []
    };
    return {
        request: request,
        key: "blackhole-transparent-cpu-v1:" + width.toFixed(3) + ":" + height.toFixed(3) + ":" + members,
        bucket: 96,
        margin: 0,
        alpha: 0,
        textureOffset: [0, 0]
    };
}
