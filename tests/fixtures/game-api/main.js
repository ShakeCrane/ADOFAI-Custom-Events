var gameProbe = {};

function prepareChart(ctx) {
  if (!Object.isFrozen(ctx.settings) || ctx.game.command("pause").ok || fx.flash({}).ok)
    throw Error("prepareChart must be read-only");
  var level = ctx.game.read("level");
  var angles = ctx.game.read("angles", { start: 1, count: 2 });
  if (!level.ok || level.value.floorCount <= 1 || !angles.ok || angles.value.length !== 2)
    throw Error("missing chart data during prepareChart");
  return [{ type: "ScaleMargin", floor: 1, values: { scale: 175 } }];
}

function create(ctx) {
  var game = ctx.game;
  function read(name, query) {
    var reply = game.read(name, query);
    if (!reply.ok) throw Error(name + ": " + reply.error);
    return reply.value;
  }

  var started = false;
  var scoreOperation;
  return {
    update: function () {
      if (started) return;
      started = true;
      var api = game.describe();
      var types = api.value.prepareEvents.concat(api.value.decorationEvents);
      gameProbe.badSchemas = types.filter(function (type) {
        var schema = game.read("nativeEvent", { type: type });
        if (!schema.ok) return true;
        var fields = schema.value.runtimeProperties;
        return fields.indexOf("components") >= 0 || fields.indexOf("angleOffset") >= 0 ||
          fields.indexOf("eventTag") >= 0 || schema.value.properties.indexOf("floor") >= 0;
      });
      gameProbe.schemas = !gameProbe.badSchemas.length && api.value.limits.prepareRows === 1024 &&
        read("nativeEvent", { type: "Flash" }).runtimeProperties.indexOf("duration") >= 0;
      gameProbe.invalid = !game.native("Flash", { duration: "NaN" }).ok &&
        !game.native("Flash", { angleOffset: 10 }).ok &&
        !game.spawnDecoration("bad", "AddText", { components: "x" }).ok &&
        !game.read("floors", { count: 1025 }).ok && !game.set("floor.marginScale", {}, -1).ok;
      gameProbe.read = api.ok && api.value.apiVersion === 3 && api.value.callbacks.indexOf("onInput") !== -1 &&
        read("level").floorCount > 1 && read("players").length > 0 &&
        read("planets").length > 0 && Array.isArray(read("input").held) &&
        read("camera") != null && read("audio") != null && read("score") != null;

      var target = { floor: 1 };
      gameProbe.prepared = read("floor", target).marginScale === 1.75;
      gameProbe.set = game.set("floor.marginScale", target, 2).ok && read("floor", target).marginScale === 2;
      gameProbe.clear = game.clear("floor.marginScale", target).ok && read("floor", target).marginScale === 1.75;
      gameProbe.native = game.native("Flash", {}, 0).ok && !game.native("CallMethod", {}, 0).ok;
      gameProbe.hud = game.hud("probe", { text: "Game API probe" }).ok && game.hudDestroy("probe").ok;
      var text = game.spawnDecoration("text", "AddText", { decText: "API test", tag: "pev-probe" });
      gameProbe.decoration = false;
      if (text.ok) {
        var created = read("decorations", { tag: "pev-probe" });
        var changed = game.set("decoration.opacity", { id: text.value }, 0.5);
        var after = read("decorations", { tag: "pev-probe" });
        var removed = game.destroyDecoration("text");
        gameProbe.decoration = created.length === 1 && created[0].id === text.value &&
          changed.ok && after[0].opacity === 0.5 && removed.ok &&
          read("decorations", { tag: "pev-probe" }).length === 0;
        if (!gameProbe.decoration) gameProbe.decorationDetail = [created, changed, after, removed];
      } else {
        gameProbe.decorationDetail = text.error;
      }
      var command = game.command("addHit", { player: 0, margin: "TooEarly" });
      if (!command.ok) throw Error(command.error);
      scoreOperation = command.value;
    },
    onGameEvent: function (event) {
      if (event.type === "beat") gameProbe.beat = true;
      if (event.type === "score") gameProbe.score = gameProbe.score || event.data.margin === "XPerfect";
      if (event.type === "operation" && event.data.id === scoreOperation) gameProbe.operation = event.data.ok;
    },
    onInput: function (input) {
      if (input.state === "Up" && input.nativeAllowed && !input.auto) return false;
    },
    onScore: function () {
      gameProbe.readOnly = !game.command("pause").ok && !fx.flash({}).ok;
      return "XPerfect";
    },
    onJudgment: function (hit) {
      if (hit.errorSeconds === 0) return "PerfectPlus";
      return null;
    }
  };
}
