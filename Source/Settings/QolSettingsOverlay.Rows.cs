namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private List<SettingsTab> BuildTabs() {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        return [
            new SettingsTab("HUD", "dashboard", [
                Toggle("启用 QOL 工具", () => settings.Enabled, value => settings.Enabled = value),
                Toggle("HUD 信息卡阴影、背景与边框", () => settings.HudMaterialSurfaces,
                    value => settings.HudMaterialSurfaces = value),
                Toggle("显示帧率", () => settings.ShowFps, value => settings.ShowFps = value),
                Toggle("显示 CPU 帧耗时", () => settings.ShowFrameTime, value => settings.ShowFrameTime = value),
                Toggle("物理与渲染帧率", () => settings.ShowPhysicalAndRenderFps,
                    value => settings.ShowPhysicalAndRenderFps = value),
                Toggle("显示帧率分析", () => settings.EnableFrameProfiler,
                    value => settings.EnableFrameProfiler = value),
                Range("卡顿采样阈值", () => settings.FrameSpikeThresholdMs,
                    value => settings.FrameSpikeThresholdMs = value, 20, 250, 5, value => $"{value} ms"),
                Toggle("显示还剩多少面", () => settings.ShowRoomsRemaining, value => settings.ShowRoomsRemaining = value),
                Toggle("显示地图人数", () => settings.ShowMapPlayerCount, value => settings.ShowMapPlayerCount = value),
                Toggle("显示当前时间", () => settings.ShowClock, value => settings.ShowClock = value)
            ]),
            new SettingsTab("高速特效", "bolt", [
                Toggle("启用高速特效", () => settings.HighSpeedEffects, value => settings.HighSpeedEffects = value),
                Range("速度阈值", () => settings.HighSpeedThreshold, value => settings.HighSpeedThreshold = value,
                    200, 2000, 50, value => $"{value}"),
                Range("特效强度", () => settings.HighSpeedEffectIntensity,
                    value => settings.HighSpeedEffectIntensity = value, 25, 200, 5, value => $"{value}%"),
                Toggle("拖尾光带", () => settings.HighSpeedTrail, value => settings.HighSpeedTrail = value),
                Toggle("空间尾波", () => settings.HighSpeedWarp, value => settings.HighSpeedWarp = value),
                Toggle("尾迹色差", () => settings.HighSpeedAberration, value => settings.HighSpeedAberration = value),
                Toggle("尾迹模糊", () => settings.HighSpeedBlur, value => settings.HighSpeedBlur = value),
                Toggle("高速粒子", () => settings.HighSpeedParticles, value => settings.HighSpeedParticles = value)
            ]),
            new SettingsTab("Profiler", "speed", [], ProfilerPage: true),
            new SettingsTab("小地图", "map", [
                Toggle("启用小地图", () => settings.MiniMapEnabled, value => settings.MiniMapEnabled = value),
                EnumRow("裁剪形状", () => settings.MiniMapShape, value => settings.MiniMapShape = value),
                Range("地图尺寸", () => settings.MiniMapSize, value => settings.MiniMapSize = value,
                    96, 384, 16, value => $"{value} px"),
                Range("缩放档位", () => settings.MiniMapZoom, value => settings.MiniMapZoom = value,
                    0, 12, 1, value => value == 0 ? "当前房间" : value.ToString()),
                Action("键盘快捷键", "使用 Everest 设置", () => OpenBindingConfig(controller: false)),
                Action("手柄按键", "使用 Everest 设置", () => OpenBindingConfig(controller: true)),
                Toggle("显示背景", () => settings.MiniMapBackground, value => settings.MiniMapBackground = value),
                Range("背景不透明度", () => settings.MiniMapBackgroundOpacity,
                    value => settings.MiniMapBackgroundOpacity = value, 0, 10, 1, value => $"{value * 10}%"),
                Toggle("显示地图边框", () => settings.MiniMapBorder, value => settings.MiniMapBorder = value),
                Toggle("显示房间背景", () => settings.MiniMapRoomBackgrounds,
                    value => settings.MiniMapRoomBackgrounds = value),
                Range("房间背景不透明度", () => settings.MiniMapRoomBackgroundOpacity,
                    value => settings.MiniMapRoomBackgroundOpacity = value, 0, 10, 1, value => $"{value * 10}%"),
                Toggle("显示房间边缘线", () => settings.MiniMapRoomBounds, value => settings.MiniMapRoomBounds = value),
                Toggle("高亮正路房间", () => settings.MiniMapHighlightRoute,
                    value => settings.MiniMapHighlightRoute = value),
                Toggle("标注收集品", () => settings.MiniMapCollectibles,
                    value => settings.MiniMapCollectibles = value),
                Toggle("边框显示附近房间草莓", () => settings.MiniMapShowNearbyRoomStrawberries,
                    value => settings.MiniMapShowNearbyRoomStrawberries = value),
                Toggle("自适应地图颜色", () => settings.MiniMapAdaptiveColors,
                    value => settings.MiniMapAdaptiveColors = value),
                Toggle("显示 MiaoNet 玩家", () => settings.ShowMiaoNetPlayers,
                    value => settings.ShowMiaoNetPlayers = value),
                Toggle("边框显示越界玩家", () => settings.MiniMapShowOffscreenPlayers,
                    value => settings.MiniMapShowOffscreenPlayers = value),
                EnumRow("头像裁剪形状", () => settings.MiniMapAvatarShape,
                    value => settings.MiniMapAvatarShape = value),
                EnumRow("玩家名字", () => settings.MiniMapNames, value => settings.MiniMapNames = value)
            ]),
            new SettingsTab("录制", "videocam", BuildRecorderRows(settings), RecorderPage: true),
            new SettingsTab("界面与系统", "settings", [
                Toggle("亚克力模糊背景", () => settings.MaterialAcrylicBackground,
                    value => settings.MaterialAcrylicBackground = value),
                Range("模糊强度", () => settings.MaterialAcrylicBlurStrength,
                    value => settings.MaterialAcrylicBlurStrength = value, 1, 12, 1, value => value.ToString()),
                Choice("界面字体", UiFontCatalog.InstalledFamilies, () => settings.FontFamily, value => {
                    settings.FontFamily = value;
                    settings.FontFile = "";
                }),
                Range("字体缩放", () => settings.FontScalePercent, value => settings.FontScalePercent = value,
                    80, 160, 5, value => $"{value}%"),
                Toggle("取代原版选关页", () => settings.ReplaceChapterSelect,
                    value => settings.ReplaceChapterSelect = value),
                Toggle("取代 Everest 模组设置页", () => settings.ReplaceEverestModOptions,
                    value => settings.ReplaceEverestModOptions = value),
                Toggle("选关页显示 Collab 地图", () => settings.ChapterSelectShowCollabMaps,
                    value => settings.ChapterSelectShowCollabMaps = value),
                ..WindowsSystemRows(settings),
                Toggle("完全移除场景过渡", () => settings.RemoveRoomTransitions,
                    value => settings.RemoveRoomTransitions = value),
                Toggle("完全移除死亡动画", () => settings.RemoveDeathAnimation,
                    value => settings.RemoveDeathAnimation = value),
                EnumRow("碰撞箱", () => settings.CollisionBoxes, value => settings.CollisionBoxes = value),
                Toggle("关心玩家过面通知", () => settings.WatchedPlayerNotifications,
                    value => settings.WatchedPlayerNotifications = value)
            ])
        ];
    }

    private List<SettingRow> BuildRecorderRows(QolSettings settings) {
        List<SettingRow> rows = [];
        void Group(RecorderSettingsSection section, params SettingRow[] items) {
            foreach (SettingRow row in items) {
                Func<bool>? condition = row.IsVisible;
                row.IsVisible = () => recorderSettingsSection == section && (condition?.Invoke() ?? true);
                rows.Add(row);
            }
        }
        SettingRow Golden(SettingRow row) {
            row.IsVisible = () => settings.AutomaticRecording == AutoRecordingMode.Golden;
            return row;
        }
        Group(RecorderSettingsSection.Automatic,
            EnumRow("自动录制", () => settings.AutomaticRecording, value => settings.AutomaticRecording = value),
            Golden(EnumRow("成功时录到", () => settings.GoldenRecordingEnd, value => settings.GoldenRecordingEnd = value)),
            Golden(EnumRow("死亡后", () => settings.GoldenRecordingDeath, value => settings.GoldenRecordingDeath = value)));
        Group(RecorderSettingsSection.DeathReplay,
            Toggle("保存死亡回放", () => settings.DeathReplayEnabled, value => settings.DeathReplayEnabled = value),
            Range("死亡回放时长", () => settings.DeathReplayBufferSeconds, value => settings.DeathReplayBufferSeconds = value,
                10, 60, 5, value => $"最近 {value} 秒"));
        Group(RecorderSettingsSection.Quality,
            Toggle("启用录像剪辑（关闭保留完整原片）", () => settings.RecordingEditingEnabled,
                value => settings.RecordingEditingEnabled = value),
            Toggle("保留暂停画面", () => settings.RecordingKeepPausedFrames, value => settings.RecordingKeepPausedFrames = value),
            Toggle("保留死亡前的失败尝试", () => settings.RecordingKeepFailedAttempts, value => settings.RecordingKeepFailedAttempts = value),
            Toggle("切面自动存档（保持视频连续）", () => settings.RecordingAutoSaveOnTransition,
                value => settings.RecordingAutoSaveOnTransition = value),
            EnumRow(UiText.Get("modoptions_microblocksqolutils_bgmmode", "BGM 拼接"),
                () => settings.BgmMode, value => settings.BgmMode = value),
            Toggle("剪辑冻结帧", () => settings.RecordingRemoveFreezeFrames, value => settings.RecordingRemoveFreezeFrames = value, highlightWhenOn: true),
            Range("录制帧率", () => settings.RecordingFrameRate, value => settings.RecordingFrameRate = value,
                30, 120, 30, value => $"{value} FPS"),
            Range("录制码率", () => settings.RecordingBitrateKbps, value => settings.RecordingBitrateKbps = value,
                2000, 50000, 1000, value => $"{value / 1000f:0.#} Mbps"),
            Text("编码器", () => settings.RecordingEncoder, value => settings.RecordingEncoder = value, "auto / nvenc / qsv / amf…", 48));
        Group(RecorderSettingsSection.Storage,
            Range("最多保留手动录像", () => settings.RecordingRetentionCount, value => settings.RecordingRetentionCount = value,
                0, 500, 10, value => value == 0 ? "不限" : $"{value} 个"),
            Range("最多保留自动录像", () => settings.AutoRecordingRetentionCount, value => settings.AutoRecordingRetentionCount = value,
                0, 500, 10, value => value == 0 ? "不限" : $"{value} 个"),
            Range("最多保留死亡回放", () => settings.DeathReplayRetentionCount, value => settings.DeathReplayRetentionCount = value,
                0, 200, 5, value => value == 0 ? "不限" : $"{value} 个"),
            Range(UiText.Get("modoptions_microblocksqolutils_pendingretention", "最多保留未导出录像"),
                () => settings.PendingRecordingRetentionCount,
                value => settings.PendingRecordingRetentionCount = value,
                0, 500, 5, value => value == 0 ? "不限" : $"{value} 个"),
            Action("立即清理旧录像", "清理", AutoRecorder.CleanupRecordings,
                () => AutoRecorder.HasRetentionLimits(settings) && !AutoRecorder.IsCleaning),
            Text("输出根目录", () => settings.RecordingDirectory, value => settings.RecordingDirectory = value, "留空使用默认目录", 240));
        Group(RecorderSettingsSection.Controls,
            Action("键盘快捷键", "使用 Everest 设置", () => OpenBindingConfig(controller: false)),
            Action("手柄按键", "使用 Everest 设置", () => OpenBindingConfig(controller: true)),
            Toggle("显示录制红点", () => settings.ShowRecordingIndicator, value => settings.ShowRecordingIndicator = value),
            Toggle("显示录制时长", () => settings.ShowRecordingDuration, value => settings.ShowRecordingDuration = value));
        return rows;
    }

    private static IEnumerable<SettingRow> WindowsSystemRows(QolSettings settings) {
        if (!OperatingSystem.IsWindows()) yield break;

        yield return Toggle("输入框中文、游戏内英文输入法", () => settings.AutoSwitchInputLanguage,
            value => settings.AutoSwitchInputLanguage = value);
    }

    private static SettingRow Toggle(string label, Func<bool> get, Action<bool> set,
        bool highlightWhenOn = false) => new(
        label,
        SettingKind.Toggle,
        () => get() ? "开" : "关",
        direction => set(direction > 0),
        toggleValue: get,
        highlightWhenOn: highlightWhenOn
    );

    private static SettingRow Range(
        string label,
        Func<int> get,
        Action<int> set,
        int min,
        int max,
        int step,
        Func<int, string> format
    ) => new(
        label,
        SettingKind.Range,
        () => format(get()),
        direction => set(Math.Clamp(get() + Math.Sign(direction) * step, min, max)),
        normalized: () => (get() - min) / (float)Math.Max(1, max - min),
        setNormalized: normalized => {
            int raw = min + (int)MathF.Round((max - min) * normalized / step) * step;
            set(Math.Clamp(raw, min, max));
        },
        editValue: () => get().ToString(),
        commitEdit: text => {
            if (!int.TryParse(text, out int value) || value < min || value > max) return false;
            int snapped = min + (int)MathF.Round((value - min) / (float)step) * step;
            set(Math.Clamp(snapped, min, max));
            return true;
        },
        numericInput: true,
        maxInputLength: 10
    );

    private static SettingRow EnumRow<T>(string label, Func<T> get, Action<T> set) where T : struct, Enum {
        T[] values = Enum.GetValues<T>();
        return new SettingRow(label, SettingKind.Enum, () => FormatEnum(get()), direction => {
            int index = Array.IndexOf(values, get());
            index = (index + Math.Sign(direction) + values.Length) % values.Length;
            set(values[index]);
        }, options: values.Select(value => FormatEnum(value)).ToArray(),
            selectedOption: () => Array.IndexOf(values, get()),
            selectOption: index => set(values[Math.Clamp(index, 0, values.Length - 1)]));
    }

    private static SettingRow Text(
        string label,
        Func<string> get,
        Action<string> set,
        string placeholder,
        int maxLength
    ) => new(
        label,
        SettingKind.Text,
        get,
        editValue: get,
        commitEdit: value => {
            set(value.Trim());
            return true;
        },
        placeholder: placeholder,
        maxInputLength: maxLength
    );

    private static SettingRow Choice(
        string label,
        IReadOnlyList<string> values,
        Func<string> get,
        Action<string> set
    ) {
        string[] options = values.ToArray();

        int SelectedIndex() {
            int index = -1;
            for (int candidate = 0; candidate < options.Length; candidate++) {
                if (!string.Equals(options[candidate], get(), StringComparison.OrdinalIgnoreCase)) continue;
                index = candidate;
                break;
            }
            return index;
        }

        return new SettingRow(label, SettingKind.Enum, get, direction => {
            if (options.Length == 0) return;
            int index = (SelectedIndex() + Math.Sign(direction) + options.Length) % options.Length;
            set(options[index]);
        }, options: options, selectedOption: SelectedIndex,
            selectOption: index => set(options[Math.Clamp(index, 0, options.Length - 1)]));
    }

    private static SettingRow Action(string label, string buttonText, System.Action action,
        Func<bool>? enabled = null) => new(
        label,
        SettingKind.Action,
        () => buttonText,
        _ => action(),
        isEnabled: enabled
    );

    private static SettingRow Status(string label, Func<string> value) => new(
        label,
        SettingKind.Status,
        value
    );

    private static string RecordingStatus() {
        if (AutoRecorder.IsRecording) {
            if (AutoRecorder.ManualMode) return "手动录制中";
            return "自动录制中";
        }
        if (AutoRecorder.IsFinalizing) return "正在生成视频";
        if (AutoRecorder.ManualMode) return "已开启，等待游戏画面";
        return AutoRecorder.AutoRecordingSuppressed ? "本次录制已停止" : "空闲";
    }

    private void StartProfilerSampling() {
        if (!ManagedCpuSampler.Start(10d)) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        Audio.Play("event:/ui/main/button_select");
        BeginClose(CloseDestination.Game);
    }
}
