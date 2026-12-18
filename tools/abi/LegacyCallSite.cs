using System;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;

// Compiled only against the original 2.0.0 distribution. Called on Unity Mono with 2.1.x.
public static class LegacyCallSite
{
    public static void Invoke(IGameBridge game)
    {
        var snapshot = new PlayStatsSnapshot(1, 2, 0.5f, 4, 7, 42, 100, 100, 0, 0, false, 1f);
        var rewind = new RewindContext(1, false);
        using (var hit = game.Signals.Subscribe(GameSignalKind.Hit, delegate { }))
        using (var all = game.Signals.SubscribeAll(delegate { }))
        {
            if (snapshot.Score != 42 || game.PlayState.GetStats().Score != 0 || rewind.TargetFloor != 1 ||
                hit == null || all == null) throw new InvalidOperationException("v2.0 call site failed");
        }
    }
}
