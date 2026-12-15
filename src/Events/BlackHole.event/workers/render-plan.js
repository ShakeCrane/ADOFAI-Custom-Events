function clamp(value, fallback, minimum, maximum) {
    var number = Number(value);
    if (!isFinite(number)) number = fallback;
    return Math.max(minimum, Math.min(maximum, number));
}

function readParameters(value) {
    if (value && typeof value === "object") return value;
    if (typeof value !== "string" || value.length > 8192) return {};
    try {
        var parsed = JSON.parse(value);
        return parsed && typeof parsed === "object" ? parsed : {};
    } catch (_) {
        return {};
    }
}

function updateController(input) {
    var groups = [];
    var byKey = Object.create(null);
    var items = input && Array.isArray(input.Items) ? input.Items : [];

    for (var i = 0; i < items.length; i++) {
        var item = items[i];
        if (!item || typeof item !== "object") continue;

        var key = String(item.SortingLayer) + ":" + String(item.SortingOrder) + ":" + String(item.UnityLayer);
        var group = byKey[key];
        if (!group) {
            group = {
                sorting: [Number(item.SortingLayer) || 0, Number(item.SortingOrder) || 0, Number(item.UnityLayer) || 0],
                members: [],
                data: []
            };
            byKey[key] = group;
            groups.push(group);
        }

        var p = readParameters(item.Parameters);
        group.members.push(i);
        group.data.push([
            Number(item.X) || 0,
            Number(item.Y) || 0,
            Math.max(0, Number(item.HalfX) || 0),
            Math.max(0, Number(item.HalfY) || 0),
            Number(item.Angle) || 0,
            clamp(p.distortion, 1.0, 0.0, 2.5),
            clamp(p.radiusScale, 1.0, 0.2, 1.0),
            clamp(p.coreSize, 0.26, 0.08, 0.65),
            clamp(p.ringWidth, 0.06, 0.015, 0.2),
            clamp(p.ringIntensity, 1.6, 0.0, 3.0),
            clamp(p.falloff, 1.5, 0.5, 4.0),
            clamp(item.Opacity, 1.0, 0.0, 1.0),
            clamp(item.Red, 1.0, 0.0, 1.0),
            clamp(item.Green, 0.7, 0.0, 1.0),
            clamp(item.Blue, 0.28, 0.0, 1.0),
            0
        ]);
    }

    return { groups: groups };
}
