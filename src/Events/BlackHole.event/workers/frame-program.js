function run(command) {
    return __compute(JSON.stringify(command));
}

function computeVector(input) {
    var width = Math.max(1, Number(input && input.width) || 1);
    var height = Math.max(1, Number(input && input.height) || 1);
    var zero = run({ op: "pixelFill", width: width, height: height, value: 0 });
    var packed = run({ op: "pixelPack", channels: [zero, zero, zero, zero] });
    return [packed];
}
