namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private static string FormatDuration(double seconds) {
        TimeSpan duration = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private static string FormatBytes(long bytes) {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024d && unit < units.Length - 1) {
            value /= 1024d;
            unit++;
        }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.#} {units[unit]}";
    }

    /// <summary>Dialog text when the key exists, otherwise the built-in fallback.</summary>
    private static string Localized(string key, string fallback) =>
        Dialog.Has(key) ? Dialog.Clean(key) : fallback;

    private static string FormatEnum<T>(T value) where T : struct, Enum => value switch {
        MiniMapShape.Circle => "圆形",
        MiniMapShape.Square => "方形",
        MiniMapAvatarShape.Circle => "圆形",
        MiniMapAvatarShape.Square => "方形",
        MiniMapNameMode.None => "不显示",
        MiniMapNameMode.WatchedOnly => "仅关心的人",
        MiniMapNameMode.Everyone => "所有人",
        RecorderSettingsSection.Automatic => "自动录制",
        RecorderSettingsSection.DeathReplay => "死亡回放",
        RecorderSettingsSection.Quality => "画质声音",
        RecorderSettingsSection.Storage => "存储清理",
        RecorderSettingsSection.Controls => "快捷键",
        RecorderSettingsSection.Library => "录像库",
        AutoRecordingMode.Off => "关闭",
        AutoRecordingMode.Chapter => "完整流程",
        AutoRecordingMode.Golden => "金草莓挑战",
        GoldenRecordingEnd.BerryCollected => "金草莓结算",
        GoldenRecordingEnd.ChapterComplete => "整关完成",
        GoldenRecordingDeath.Discard => "丢弃录制",
        GoldenRecordingDeath.Continue => "不停止录制",
        GoldenRecordingDeath.Save => "保存录像",
        RecordingPolicy.EveryRoom => "完整流程",
        RecordingPolicy.GoldenRunsOnly => "仅金草莓",
        // Localised: both locale files carry the option names, and the Chinese
        // literal stays as the fallback when a language does not.
        BgmRecordingMode.CaptureGameMix => Localized("modoptions_microblocksqolutils_bgmmode_live",
            "保留游戏现场"),
        BgmRecordingMode.SfxOnlyWithPostMix => Localized("modoptions_microblocksqolutils_bgmmode_seamless",
            "自动无缝拼接"),
        CollisionBoxDisplayMode.Hidden => "不显示碰撞箱",
        CollisionBoxDisplayMode.Visible => "显示碰撞箱",
        CollisionBoxDisplayMode.Only => "只显示碰撞箱",
        _ => value.ToString()
    };

    private static string Trim(string value, int maxCharacters) => value.Length <= maxCharacters
        ? value
        : value[..Math.Max(1, maxCharacters - 1)] + "…";

    private static string TrimFromLeft(string value, int maxCharacters) => value.Length <= maxCharacters
        ? value
        : "…" + value[^Math.Max(1, maxCharacters - 1)..];
}
