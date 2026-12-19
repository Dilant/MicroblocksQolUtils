using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class HighSpeedEffects {
    // Diagnostics for the qol_wakestat command: dumps the wake pipeline state to
    // the log so scroll-related issues can be located from log.txt alone.
    internal static void DumpWakeStats() {
        Level? level = Engine.Scene as Level;
        if (level is null) {
            Logger.Log(LogLevel.Info, "MicroblocksQolUtils", "wakestat: no level");
            return;
        }
        Player? player = level.Tracker.GetEntity<Player>();
        PlayerFx? fx = player is null ? null : Fx.GetOrCreateValue(player);
        Logger.Log(LogLevel.Info, "MicroblocksQolUtils",
            $"wakestat: camera={level.Camera.Position} player={(player is null ? "none" : player.Center.ToString())} "
            + $"heat={(fx is null ? 0f : fx.Heat):0.00} speed={(player is null ? 0f : player.Speed.Length()):0} "
            + $"segments={fx?.Count ?? 0}/{TrailSamples} activity={fieldActivity:0.00}");
    }
}
