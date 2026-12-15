var cachedGroup = null;
var cachedRows = [];

function updateController(input) {
    if (input && input.Group) {
        cachedGroup = input.Group;
        cachedRows = Array.isArray(cachedGroup.data) ? cachedGroup.data : [];
    }

    var rows = [];
    for (var i = 0; i < cachedRows.length; i++) {
        var row = cachedRows[i];
        if (Array.isArray(row) && row.length === 16) rows.push(row);
    }

    return {
        continuous: false,
        buffers: {
            holes: rows
        },
        compute: {
            holeCount: rows.length,
            aspect: Number(input && input.Aspect) || 1.7777778
        },
        conditions: {
            showBlackHole: rows.length > 0
        },
        values: {},
        vector: null
    };
}
