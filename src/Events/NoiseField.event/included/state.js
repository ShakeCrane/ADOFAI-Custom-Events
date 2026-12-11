// Event policy lives here. Core only combines tag-scoped phase overrides.
function create(ctx, params) {
  var tag = String(params.tag || "").trim();
  var action = String(params.action || "Active");
  var warning = Math.min(30, Number(params.warningDuration));
  if (!isFinite(warning) || warning < 0) warning = 0.5;
  var applied = null;

  return {
    update: function (t) {
      if (!tag || !(t >= 0)) return;
      var phase = action === "WarnThenActive" ? (t < warning ? "Ready" : "Active") : action;
      if (phase === applied) return;
      var result = fx.tagValue({ tag: tag, key: "phase", value: phase });
      if (result.ok) applied = phase;
    }
  };
}
