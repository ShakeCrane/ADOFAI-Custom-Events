var zoom = 1;
function onStart(items) {
    if (items.length !== 1) throw new Error("expected exactly one enabled action");
    zoom = Number(items[0].params.zoom);
    pev.log("LENS-START:" + zoom);
}
function onUpdate() { pev.camera.setDelta(0, 0, 0, zoom); }
function onDispose() { pev.camera.clearDelta(); pev.log("LENS-DISPOSE"); }
