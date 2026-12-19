using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private void RenderRecorderPage(OverlayLayout layout, MaterialPalette palette) {
        float alpha = ease * contentEase;
        RenderContentHeading("录制中心", "videocam", layout, palette, alpha);
        string summary = recordingNoticeTimer > 0f
            ? recordingNotice
            : IsRecorderLibrary && recordingFiles.Count > 0
                ? $"{RecordingLibraryTitle} {recordingFiles.Count} 个  ·  {FormatBytes(recordingFiles.Sum(file => file.SizeBytes))}"
                : "";
        if (summary.Length > 0) {
            MaterialUiKit.Text(Trim(summary, 48), new Vector2(layout.ContentHeader.Right, layout.ContentHeader.Y + 8f),
                new Vector2(1f, 0f), MaterialTextRole.Caption,
                recordingNoticeTimer > 0f ? palette.Primary : palette.OnSurfaceVariant,
                alpha, scaleOverride: 0.28f);
        }

        RenderRecorderHero(RecorderHeroRect(layout), palette, alpha);
        foreach (RecorderSettingsSection section in Enum.GetValues<RecorderSettingsSection>()) {
            MaterialRect tab = RecorderSectionTabRect(layout, section);
            RenderRecordingLibraryTab(tab, FormatEnum(section), recorderSettingsSection == section,
                palette, alpha, $"settings.recorder.section.{section}");
            if (recorderSelectedItem < 0 && recorderSettingsSection == section)
                MaterialUi.RoundedOutline(tab.X, tab.Y, tab.Width, tab.Height, 18f, 2f, palette.OnSurface * alpha);
        }
        MaterialRect viewport = RecorderViewport(layout);
        rowViewport.Render(viewport, () => {
            if (IsRecorderLibrary) RenderRecordingLibrary(layout, palette, alpha);
            else RenderRecorderSettings(layout, palette, alpha);
        });

        float maximum = MaxRowScroll(layout);
        if (maximum <= 0f) return;
        float ratio = viewport.Height / (viewport.Height + maximum);
        float thumbHeight = Math.Max(52f, viewport.Height * ratio);
        float travel = viewport.Height - thumbHeight;
        float y = viewport.Y + rowScroll.Offset / maximum * travel;
        MaterialUi.RoundedRect(layout.Rows.Right + 8f, viewport.Y, 5f, viewport.Height, 2.5f,
            palette.Outline * (0.18f * ease));
        MaterialUi.RoundedRect(layout.Rows.Right + 8f, y, 5f, thumbHeight, 2.5f,
            palette.Primary * (0.68f * ease));
    }

    private void RenderRecorderHero(MaterialRect hero, MaterialPalette palette, float alpha) {
        MaterialUi.RoundedRect(hero.X, hero.Y + 4f, hero.Width, hero.Height, 28f, Color.Black * (0.12f * alpha));
        MaterialUi.RoundedRect(hero.X, hero.Y, hero.Width, hero.Height, 28f, palette.SurfaceHighest * alpha);
        MaterialUi.RoundedOutline(hero.X, hero.Y, hero.Width, hero.Height, 28f, 1f,
            palette.Primary * (0.30f * alpha));

        bool active = AutoRecorder.IsRecording || AutoRecorder.ManualMode;
        Color statusColor = AutoRecorder.IsRecording ? new Color(244, 91, 105) : palette.Primary;
        MaterialUi.Circle(new Vector2(hero.X + 34f, hero.Y + 39f), 8f, statusColor * alpha);
        MaterialUiKit.Text(RecordingStatus(), new Vector2(hero.X + 54f, hero.Y + 25f), Vector2.Zero,
            MaterialTextRole.Section, palette.OnSurface, alpha, scaleOverride: 0.39f);
        string duration = AutoRecorder.IsRecording ? FormatDuration(AutoRecorder.DisplaySeconds) : "00:00";
        MaterialUiKit.Text(duration, new Vector2(hero.X + 54f, hero.Y + 65f), Vector2.Zero,
            MaterialTextRole.Display, active ? palette.Primary : palette.OnSurfaceVariant,
            alpha, scaleOverride: 0.52f);
        string? detail = AutoRecorder.IsRecording
            ? AutoRecorder.ContinuingAfterGoldenDeath ? "已死亡 · 保留全过程，继续到通关"
                : $"保存至：{(AutoRecorder.ManualMode ? "full" : "auto")}/<区域>"
            : AutoRecorder.AutoRecordingSuppressed ? "本次已停止 · 不会自动重开" : null;
        if (detail is not null) {
            MaterialUiKit.Text(Trim(detail, 48), new Vector2(hero.X + 190f, hero.Y + 75f), Vector2.Zero,
                MaterialTextRole.Caption, palette.OnSurfaceVariant, alpha, scaleOverride: 0.26f);
        }

        RenderRecorderButton(RecorderButtonRect(hero, 0), "打开文件夹", true, palette, alpha,
            "settings.recorder.folder");
        RenderRecorderButton(RecorderButtonRect(hero, 1),
            active ? "停止并保存" : "开始手动录制", true, palette, alpha,
            "settings.recorder.toggle", primary: true);
        RenderRecorderButton(RecorderButtonRect(hero, 2), "丢弃", active, palette, alpha,
            "settings.recorder.discard", danger: active);
    }

    private void RenderRecorderButton(MaterialRect rect, string text, bool enabled,
        MaterialPalette palette, float alpha, string key, bool primary = false, bool danger = false) {
        float emphasis = motion.Emphasis(key);
        Color dangerColor = new(205, 78, 92);
        Color fill = danger
            ? dangerColor
            : primary
                ? palette.Primary
                : palette.Surface;
        float fillAlpha = enabled ? MathHelper.Lerp(primary || danger ? 0.88f : 0.76f, 1f, emphasis) : 0.24f;
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 17f, fill * (alpha * fillAlpha));
        motion.RenderStateLayer(key, rect, 17f, primary || danger ? palette.OnPrimary : palette.Primary, alpha);
        if (!primary && !danger) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 17f, 1f,
                palette.Outline * (alpha * MathHelper.Lerp(0.45f, 0.90f, emphasis)));
        }
        Color textColor = enabled
            ? primary || danger ? palette.OnPrimary : palette.OnSurface
            : palette.OnSurfaceVariant * 0.50f;
        MaterialUiKit.Text(text, rect.Center, new Vector2(0.5f),
            MaterialTextRole.Label, textColor, alpha, scaleOverride: 0.28f);
    }

    private void RenderRecordingLibrary(OverlayLayout layout, MaterialPalette palette, float alpha) {
        float headerY = RecorderLibraryHeaderY(layout);
        MaterialUiKit.Text("录像库", new Vector2(layout.Rows.X + 4f, headerY), Vector2.Zero,
            MaterialTextRole.Section, palette.OnSurface, alpha, scaleOverride: 0.36f);

        RenderRecordingLibraryTab(
            RecorderLibraryTabRect(layout, 0),
            AutoRecorder.PendingDeathReplayCount > 0
                ? $"最近死亡  {deathReplayCount}  ·  待保存 {AutoRecorder.PendingDeathReplayCount}"
                : $"最近死亡  {deathReplayCount}",
            recordingLibraryKind == RecordingLibraryKind.DeathReplay,
            palette,
            alpha,
            "settings.recorder.library.deaths"
        );
        RenderRecordingLibraryTab(
            RecorderLibraryTabRect(layout, 1),
            $"手动录像  {fullRecordingCount}",
            recordingLibraryKind == RecordingLibraryKind.Full,
            palette,
            alpha,
            "settings.recorder.library.full"
        );
        RenderRecordingLibraryTab(RecorderLibraryTabRect(layout, 2), $"自动录像  {autoRecordingCount}",
            recordingLibraryKind == RecordingLibraryKind.Automatic, palette, alpha,
            "settings.recorder.library.auto");

        if (recordingFiles.Count == 0) {
            MaterialRect empty = RecorderEmptyRect(layout);
            MaterialUi.RoundedRect(empty.X, empty.Y, empty.Width, empty.Height, 22f,
                palette.SurfaceHigh * (0.64f * alpha));
            if (recorderSelectedItem == CurrentRows.Count) {
                MaterialUi.RoundedOutline(empty.X, empty.Y, empty.Width, empty.Height, 22f, 2f,
                    palette.Primary * (0.68f * alpha));
            }
            string emptyTitle = $"暂无{RecordingLibraryTitle}";
            MaterialUiKit.Text(emptyTitle, empty.Center,
                new Vector2(0.5f), MaterialTextRole.Section, palette.OnSurfaceVariant, alpha,
                scaleOverride: 0.34f);
            return;
        }

        for (int index = 0; IsRecorderLibrary && index < recordingFiles.Count; index++) {
            MaterialRect rect = RecorderFileRect(layout, index);
            if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
            RenderRecordingFile(recordingFiles[index], rect,
                recorderSelectedItem == CurrentRows.Count + index, palette, alpha);
        }
    }

    private void RenderRecordingFile(RecordingLibraryEntry file, MaterialRect rect, bool selected,
        MaterialPalette palette, float alpha) {
        bool finalizing = AutoRecorder.TryGetFinalizationProgress(file.Path, out double progress, out _);
        string key = $"settings.recorder.file.{file.Path}";
        float emphasis = Math.Max(selected ? 1f : 0f, motion.Emphasis(key));
        Color surface = finalizing
            ? Color.Lerp(palette.SurfaceHigh, palette.Primary, 0.10f)
            : palette.SurfaceHigh * 0.72f;
        Color fill = Color.Lerp(surface, palette.SurfaceHighest, emphasis);
        MaterialUi.RoundedRect(rect.X, rect.Y + 2f, rect.Width, rect.Height, 24f,
            Color.Black * (0.08f * alpha));
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 24f, fill * alpha);
        motion.RenderStateLayer(key, rect, 24f, palette.Primary, alpha);
        if (emphasis > 0.01f) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 24f,
                1f + emphasis, palette.Primary * (alpha * MathHelper.Lerp(0.28f, 0.78f, emphasis)));
        }

        MaterialRect icon = new(rect.X + 20f, rect.Y + (finalizing ? 18f : 28f), 48f, 48f);
        MaterialUi.RoundedRect(icon.X, icon.Y, icon.Width, icon.Height, 16f,
            palette.Primary * ((finalizing ? 0.18f : 0.10f) * alpha));
        MaterialIcon.Draw(file.Kind == RecordingLibraryKind.DeathReplay ? "replay" : "movie",
            icon.Center, 27f, palette.Primary, alpha);

        float textX = rect.X + 84f;
        float titleY = rect.Y + (finalizing ? 20f : 29f);
        MaterialRect status = new(rect.Right - 218f, rect.Y + 16f, 198f, 38f);
        float textRight = (finalizing ? status.X : RecorderFileOpenRect(rect).X) - 20f;
        float textWidth = Math.Max(0f, textRight - textX);
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(file.FileName, textWidth, 0.30f, UiFontWeight.Bold),
            new Vector2(textX, titleY), Vector2.Zero, MaterialTextRole.Label,
            palette.OnSurface, alpha, scaleOverride: 0.30f);
        string pendingLabel = file.Pending
            ? file.Recovered ? "崩溃恢复 · 待导出" : "待导出"
            : "";
        string metadata = finalizing
            ? $"{file.ModifiedAt:yyyy-MM-dd HH:mm}  ·  {file.RelativeDirectory}"
            : file.Pending
                ? $"{file.ModifiedAt:yyyy-MM-dd HH:mm}  ·  {FormatBytes(file.SizeBytes)}  ·  {pendingLabel}"
                : $"{file.ModifiedAt:yyyy-MM-dd HH:mm}  ·  {FormatBytes(file.SizeBytes)}  ·  {file.RelativeDirectory}";
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(metadata, textWidth, 0.24f),
            new Vector2(textX, titleY + 30f), Vector2.Zero, MaterialTextRole.Caption,
            palette.OnSurfaceVariant, alpha, scaleOverride: 0.24f);

        if (finalizing) {
            RenderRecordingGeneration(status, new MaterialRect(textX, rect.Bottom - 22f,
                rect.Right - 20f - textX, 6f), progress, palette, alpha);
        } else {
            RenderFileAction(RecorderFileOpenRect(rect), file.Pending ? "导出" : "播放",
                false, palette, alpha, key + ".open");
            RenderFileAction(RecorderFileDeleteRect(rect), "删除", true, palette, alpha, key + ".delete");
        }
    }

    private static void RenderRecordingGeneration(MaterialRect status, MaterialRect track,
        double value, MaterialPalette palette, float alpha) {
        float progress = (float)Math.Clamp(value, 0d, 1d);
        string label = progress <= 0f ? "准备生成" : progress >= 0.99f ? "即将完成" : "正在生成";
        MaterialUi.RoundedRect(status.X, status.Y, status.Width, status.Height, status.Height / 2f,
            palette.Primary * (0.16f * alpha));
        MaterialUiKit.Text(label, new Vector2(status.X + 16f, status.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, palette.Primary, alpha, scaleOverride: 0.26f);
        // Reserve 100% for a finished file, even when the native encoder rounds up early.
        string percentage = $"{Math.Min(99, (int)Math.Floor(progress * 100d))}%";
        MaterialUiKit.Text(percentage, new Vector2(status.Right - 16f, status.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Label, palette.Primary, alpha, scaleOverride: 0.29f);

        float filled = track.Width * progress;
        // The gap and end stop follow Material's determinate linear progress treatment.
        float remainingX = track.X + Math.Max(0f, filled > 0f ? filled + 5f : 0f);
        if (remainingX < track.Right) {
            MaterialUi.RoundedRect(remainingX, track.Y, track.Right - remainingX, track.Height,
                track.Height / 2f, palette.Primary * (0.16f * alpha));
        }
        if (filled > 0f) {
            MaterialUi.RoundedRect(track.X, track.Y, filled, track.Height, track.Height / 2f,
                palette.Primary * alpha);
        }
        MaterialUi.Circle(new Vector2(track.Right - 2f, track.Y + track.Height / 2f), 2f,
            palette.Primary * alpha);
    }

    private void RenderRecordingLibraryTab(
        MaterialRect rect,
        string text,
        bool selected,
        MaterialPalette palette,
        float alpha,
        string key
    ) {
        float emphasis = motion.Emphasis(key);
        Color fill = selected ? palette.Primary : Color.Lerp(palette.SurfaceHigh, palette.SurfaceHighest, emphasis);
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 18f,
            fill * (alpha * (selected ? 0.90f : MathHelper.Lerp(0.66f, 0.92f, emphasis))));
        motion.RenderStateLayer(key, rect, 18f, selected ? palette.OnPrimary : palette.Primary, alpha);
        if (!selected) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 18f, 1f,
                palette.Outline * (alpha * 0.48f));
        }
        MaterialUiKit.Text(text, rect.Center, new Vector2(0.5f), MaterialTextRole.Label,
            selected ? palette.OnPrimary : palette.OnSurfaceVariant, alpha, scaleOverride: 0.28f);
    }

    private void RenderFileAction(MaterialRect rect, string text, bool danger,
        MaterialPalette palette, float alpha, string key) {
        float emphasis = motion.Emphasis(key);
        Color dangerColor = new(205, 78, 92);
        Color fill = danger ? dangerColor : palette.Primary;
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 15f,
            fill * (alpha * MathHelper.Lerp(0.30f, 0.92f, emphasis)));
        motion.RenderStateLayer(key, rect, 15f, palette.OnPrimary, alpha);
        MaterialUiKit.Text(text, rect.Center, new Vector2(0.5f),
            MaterialTextRole.Label, emphasis > 0.35f ? palette.OnPrimary : danger ? new Color(255, 205, 210) : palette.Primary,
            alpha, scaleOverride: 0.25f);
    }

    private void RenderRecorderSettings(OverlayLayout layout, MaterialPalette palette, float alpha) {
        for (int index = 0; index < CurrentRows.Count; index++) {
            MaterialRect rect = RecorderSettingRect(layout, index);
            if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
            RenderRow(CurrentRows[index], rect, palette, alpha, $"settings.row.{selectedTab}.{index}");
        }
    }

    private void UpdateRecorderPage(OverlayLayout layout) {
        if (MaterialTouch.WheelDelta != 0 && layout.Body.Contains(MaterialTouch.Position)) {
            rowScroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * 178f, MaxRowScroll(layout));
        }

        if (MInput.Keyboard.Pressed(Keys.F)) OpenRecordingFolder();
        if (MInput.Keyboard.Pressed(Keys.R)) ToggleManualRecording();
        if (MInput.Keyboard.Pressed(Keys.X) && RecorderActive) DiscardManualRecording();

        if (MInput.Keyboard.Pressed(Keys.Q) || MInput.Keyboard.Pressed(Keys.E)) {
            SelectRecorderSection((int)recorderSettingsSection + (MInput.Keyboard.Pressed(Keys.Q) ? -1 : 1));
            return;
        }
        if (Input.MenuUp.Pressed) SelectRecorderItem(recorderSelectedItem - 1, layout);
        else if (Input.MenuDown.Pressed) SelectRecorderItem(recorderSelectedItem + 1, layout);
        else if (Input.MenuLeft.Pressed || Input.MenuRight.Pressed) {
            SettingRow? row = SelectedRecorderSetting();
            int direction = Input.MenuLeft.Pressed ? -1 : 1;
            if (recorderSelectedItem < 0) SelectRecorderSection((int)recorderSettingsSection + direction);
            else if (row is not null) AdjustRecorderSetting(row, direction);
            else if (IsRecorderLibrary) SelectRecordingLibraryKind(direction, layout);
        } else if (Input.MenuConfirm.Pressed
            || MInput.Keyboard.Pressed(Keys.Enter)
            || MInput.Keyboard.Pressed(Keys.Space)) {
            ActivateRecorderSelection();
        }
        if (MInput.Keyboard.Pressed(Keys.Delete)) RequestSelectedRecordingDelete();

        UpdateRecorderMouse(layout);
    }

    private void UpdateRecorderMouse(OverlayLayout layout) {
        Vector2 mouse = MaterialTouch.Position;
        if (!MaterialTouch.WasMoved && !MaterialTouch.PressedLeftButton) return;

        if (skipClickAfterEditExit) {
            if (layout.Rows.Contains(mouse)) {
                for (int index = 0; index < CurrentRows.Count; index++) {
                    if (!RecorderSettingRect(layout, index).Contains(mouse)) continue;
                    recorderSelectedItem = index;
                    return;
                }
            }
            return;
        }

        for (int index = 0; index < tabs.Count; index++) {
            if (!layout.Tab(index, tabs.Count).Contains(mouse)) continue;
            if (MaterialTouch.PressedLeftButton) SelectTab(index);
            return;
        }
        if (!layout.Rows.Contains(mouse)) return;

        MaterialRect hero = RecorderHeroRect(layout);
        if (MaterialTouch.PressedLeftButton) {
            if (RecorderButtonRect(hero, 0).Contains(mouse)) {
                OpenRecordingFolder();
                return;
            }
            if (RecorderButtonRect(hero, 1).Contains(mouse)) {
                ToggleManualRecording();
                return;
            }
            if (RecorderButtonRect(hero, 2).Contains(mouse)) {
                if (RecorderActive) DiscardManualRecording();
                else Audio.Play("event:/ui/main/button_invalid");
                return;
            }
        }

        foreach (RecorderSettingsSection section in Enum.GetValues<RecorderSettingsSection>()) {
            if (!RecorderSectionTabRect(layout, section).Contains(mouse)) continue;
            if (MaterialTouch.PressedLeftButton) SelectRecorderSection((int)section);
            return;
        }
        if (!RecorderViewport(layout).Contains(mouse)) return;

        for (int index = 0; IsRecorderLibrary && index < 3; index++) {
            if (!RecorderLibraryTabRect(layout, index).Contains(mouse)) continue;
            if (MaterialTouch.PressedLeftButton)
                SelectRecordingLibraryKind((RecordingLibraryKind)index, layout);
            return;
        }

        for (int index = 0; index < CurrentRows.Count; index++) {
            MaterialRect rect = RecorderSettingRect(layout, index);
            if (!rect.Contains(mouse)) continue;
            recorderSelectedItem = index;
            if (MaterialTouch.PressedLeftButton) ActivateMouse(CurrentRows[index], rect, mouse);
            return;
        }

        for (int index = 0; IsRecorderLibrary && index < recordingFiles.Count; index++) {
            MaterialRect rect = RecorderFileRect(layout, index);
            if (!rect.Contains(mouse)) continue;
            recorderSelectedItem = CurrentRows.Count + index;
            if (!MaterialTouch.PressedLeftButton) return;
            if (IsRecordingFinalizing(recordingFiles[index])) {
                Audio.Play("event:/ui/main/button_invalid");
                return;
            }
            if (RecorderFileDeleteRect(rect).Contains(mouse)) {
                pendingRecordingDelete = recordingFiles[index];
                Audio.Play("event:/ui/main/button_select");
            } else {
                ActivateRecordingFile(recordingFiles[index]);
            }
            return;
        }
    }

    private void UpdateRecordingDeleteModal() {
        if (MInput.Keyboard.Pressed(Keys.Escape) || Input.MenuCancel.Pressed) {
            pendingRecordingDelete = null;
            Audio.Play("event:/ui/main/button_back");
            return;
        }
        if (MInput.Keyboard.Pressed(Keys.Enter) || Input.MenuConfirm.Pressed) {
            ConfirmRecordingDelete();
            return;
        }
        if (!MaterialTouch.PressedLeftButton) return;
        MaterialRect modal = RecordingDeleteModalRect();
        if (RecordingDeleteCancelRect(modal).Contains(MaterialTouch.Position)) {
            pendingRecordingDelete = null;
            Audio.Play("event:/ui/main/button_back");
        } else if (RecordingDeleteConfirmRect(modal).Contains(MaterialTouch.Position)) {
            ConfirmRecordingDelete();
        }
    }

    private void ActivateRecorderSelection() {
        if (recorderSelectedItem < 0) {
            SelectRecorderItem(0, OverlayLayout.Create(1f - Ease.CubeOut(ease)));
            return;
        }
        SettingRow? row = SelectedRecorderSetting();
        if (row is not null) {
            Activate(row);
            return;
        }
        if (!IsRecorderLibrary) return;
        int fileIndex = recorderSelectedItem - CurrentRows.Count;
        if (fileIndex < 0 || fileIndex >= recordingFiles.Count) return;
        if (IsRecordingFinalizing(recordingFiles[fileIndex])) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        ActivateRecordingFile(recordingFiles[fileIndex]);
    }

    private void AdjustRecorderSetting(SettingRow row, int direction) {
        if (!row.Enabled() || row.Change is null
            || row.Kind is SettingKind.Action or SettingKind.Status or SettingKind.Text) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        row.Change(direction);
        row.Pulse = 1f;
        Audio.Play("event:/ui/main/button_toggle_on");
    }

    private SettingRow? SelectedRecorderSetting() {
        int index = recorderSelectedItem;
        return index >= 0 && index < CurrentRows.Count ? CurrentRows[index] : null;
    }

    private void RequestSelectedRecordingDelete() {
        if (!IsRecorderLibrary || recorderSelectedItem < 0) return;
        int fileIndex = recorderSelectedItem - CurrentRows.Count;
        if (fileIndex < 0 || fileIndex >= recordingFiles.Count) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        if (IsRecordingFinalizing(recordingFiles[fileIndex])) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        pendingRecordingDelete = recordingFiles[fileIndex];
        Audio.Play("event:/ui/main/button_select");
    }

    private void ConfirmRecordingDelete() {
        RecordingLibraryEntry? pending = pendingRecordingDelete;
        pendingRecordingDelete = null;
        if (pending is null) return;
        string error;
        bool deleted = pending.Value.Pending
            ? RecordingLibrary.DeletePending(pending.Value.Source, out error)
            : RecordingLibrary.DeleteRecording(pending.Value.Path, out error);
        if (deleted) {
            ShowRecordingNotice($"已删除 {pending.Value.FileName}");
            RefreshRecordingFiles();
            Audio.Play("event:/ui/main/button_toggle_off");
        } else {
            ShowRecordingNotice($"删除失败：{error}");
            Audio.Play("event:/ui/main/button_invalid");
        }
    }

    private void OpenRecordingFolder() {
        if (RecordingLibrary.OpenFolder(out string error)) {
            ShowRecordingNotice("已打开录制文件夹");
            Audio.Play("event:/ui/main/button_select");
        } else {
            ShowRecordingNotice($"无法打开文件夹：{error}");
            Audio.Play("event:/ui/main/button_invalid");
        }
    }

    private void ActivateRecordingFile(RecordingLibraryEntry file) {
        if (file.Pending) {
            if (AutoRecorder.ExportPending(file.Source, out string exportError)) {
                ShowRecordingNotice($"已开始导出 {file.FileName}");
                RefreshRecordingFiles();
                Audio.Play("event:/ui/main/button_select");
            } else {
                ShowRecordingNotice($"无法导出：{exportError}");
                Audio.Play("event:/ui/main/button_invalid");
            }
            return;
        }
        if (RecordingLibrary.OpenRecording(file.Path, out string error)) {
            ShowRecordingNotice($"正在打开 {file.FileName}");
            Audio.Play("event:/ui/main/button_select");
        } else {
            ShowRecordingNotice($"无法打开录像：{error}");
            RefreshRecordingFiles();
            Audio.Play("event:/ui/main/button_invalid");
        }
    }

    private void ToggleManualRecording() {
        bool wasActive = RecorderActive;
        if (wasActive) AutoRecorder.StopManual(level, save: true);
        else AutoRecorder.StartManual();
        ShowRecordingNotice(wasActive ? "已停止，正在保存录像" : "已开启手动录制");
        Audio.Play("event:/ui/main/button_toggle_on");
    }

    private void DiscardManualRecording() {
        AutoRecorder.StopManual(level, save: false);
        ShowRecordingNotice("已丢弃当前录制片段");
        Audio.Play("event:/ui/main/button_toggle_off");
    }

    private void SelectRecorderItem(int index, OverlayLayout layout) {
        int count = IsRecorderLibrary ? Math.Max(1, recordingFiles.Count) : CurrentRows.Count;
        recorderSelectedItem = Math.Clamp(index, -1, Math.Max(-1, count - 1));
        EnsureRecorderItemVisible(layout);
        Audio.Play("event:/ui/main/rollover_down");
    }

    private void SelectRecordingLibraryKind(int direction, OverlayLayout layout) {
        SelectRecordingLibraryKind(
            (RecordingLibraryKind)(((int)recordingLibraryKind + Math.Sign(direction) + 3) % 3),
            layout
        );
    }

    private void SelectRecordingLibraryKind(RecordingLibraryKind kind, OverlayLayout layout) {
        if (recordingLibraryKind == kind) return;
        bool fileSelected = recorderSelectedItem >= CurrentRows.Count;
        recordingLibraryKind = kind;
        RefreshRecordingFiles();
        if (fileSelected) recorderSelectedItem = CurrentRows.Count;
        rowScroll.EnsureVisible(
            0f,
            98f + RecorderFileHeight,
            RecorderViewport(layout).Height,
            MaxRowScroll(layout)
        );
        contentEase = 0f;
        Audio.Play("event:/ui/main/rollover_down");
    }

    private static bool IsRecordingFinalizing(RecordingLibraryEntry file) =>
        AutoRecorder.TryGetFinalizationProgress(file.Path, out _, out _);

    private void RefreshRecordingFiles() {
        string selectedPath = IsRecorderLibrary && recorderSelectedItem >= 0 && recorderSelectedItem < recordingFiles.Count
            ? recordingFiles[recorderSelectedItem].Path : "";
        IReadOnlyList<RecordingLibraryEntry> allRecordings = RecordingLibrary.Scan();
        autoRecordingCount = allRecordings.Count(file => file.Kind == RecordingLibraryKind.Automatic);
        fullRecordingCount = allRecordings.Count(file => file.Kind == RecordingLibraryKind.Full);
        deathReplayCount = allRecordings.Count(file => file.Kind == RecordingLibraryKind.DeathReplay);
        recordingFiles.Clear();
        recordingFiles.AddRange(allRecordings.Where(file => file.Kind == recordingLibraryKind));
        if (IsRecorderLibrary && recorderSelectedItem >= 0) {
            int matching = recordingFiles.FindIndex(file => string.Equals(file.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
            recorderSelectedItem = matching >= 0 ? matching : Math.Clamp(recorderSelectedItem, 0, Math.Max(0, recordingFiles.Count - 1));
        }
        recordingRefreshTimer = 1f;
    }

    private void SelectRecorderSection(int index) {
        int count = Enum.GetValues<RecorderSettingsSection>().Length;
        recorderSettingsSection = (RecorderSettingsSection)((index % count + count) % count);
        recorderSelectedItem = -1;
        draggedSlider = null;
        dropdownRow = null;
        rowScroll.Reset();
        if (IsRecorderLibrary) RefreshRecordingFiles();
        Audio.Play("event:/ui/main/rollover_down");
    }

    private void ShowRecordingNotice(string notice) {
        recordingNotice = notice;
        recordingNoticeTimer = 4f;
    }

    private void EnsureRecorderItemVisible(OverlayLayout layout) {
        if (recorderSelectedItem < 0) return;
        MaterialRect rect;
        if (recorderSelectedItem < CurrentRows.Count) {
            rect = RecorderSettingRect(layout, recorderSelectedItem);
        } else {
            int fileIndex = recorderSelectedItem - CurrentRows.Count;
            if (recordingFiles.Count == 0 && fileIndex == 0) rect = RecorderEmptyRect(layout);
            else {
                if (fileIndex < 0 || fileIndex >= recordingFiles.Count) return;
                rect = RecorderFileRect(layout, fileIndex);
            }
        }
        MaterialRect viewport = RecorderViewport(layout);
        float top = rect.Y - viewport.Y + rowScroll.Offset;
        rowScroll.EnsureVisible(top, top + rect.Height, viewport.Height, MaxRowScroll(layout));
    }

    private MaterialRect RecorderHeroRect(OverlayLayout layout) => new(
        layout.Rows.X,
        layout.Rows.Y,
        layout.Rows.Width,
        RecorderHeroHeight
    );

    private static MaterialRect RecorderViewport(OverlayLayout layout) => new(
        layout.Rows.X, layout.Rows.Y + RecorderHeroHeight + 82f,
        layout.Rows.Width, Math.Max(1f, layout.Rows.Height - RecorderHeroHeight - 82f));

    private static MaterialRect RecorderSectionTabRect(OverlayLayout layout, RecorderSettingsSection section) {
        const float gap = 8f;
        int count = Enum.GetValues<RecorderSettingsSection>().Length;
        float width = (layout.Rows.Width - gap * (count - 1)) / count;
        return new MaterialRect(layout.Rows.X + (int)section * (width + gap),
            layout.Rows.Y + RecorderHeroHeight + 16f, width, 46f);
    }

    private float RecorderSettingsStartY(OverlayLayout layout) => RecorderViewport(layout).Y - rowScroll.Offset;

    private MaterialRect RecorderSettingRect(OverlayLayout layout, int index) {
        const float columnGap = 12f;
        int column = index % Columns;
        int band = index / Columns;
        float width = (layout.Rows.Width - columnGap) / Columns;
        return new MaterialRect(
            layout.Rows.X + column * (width + columnGap),
            RecorderSettingsStartY(layout) + band * (RecorderSettingHeight + RowGap),
            width,
            RecorderSettingHeight
        );
    }

    private float RecorderSettingsHeight {
        get {
            int bands = (CurrentRows.Count + Columns - 1) / Columns;
            return bands == 0 ? 0f : bands * RecorderSettingHeight + (bands - 1) * RowGap;
        }
    }

    private float RecorderLibraryHeaderY(OverlayLayout layout) =>
        RecorderViewport(layout).Y - rowScroll.Offset;

    private MaterialRect RecorderLibraryTabRect(OverlayLayout layout, int index) {
        const float gap = 12f;
        float width = (layout.Rows.Width - gap * 2f) / 3f;
        return new MaterialRect(
            layout.Rows.X + index * (width + gap),
            RecorderLibraryHeaderY(layout) + 42f,
            width,
            44f
        );
    }

    private float RecorderFilesStartY(OverlayLayout layout) => RecorderLibraryHeaderY(layout) + 98f;

    private MaterialRect RecorderEmptyRect(OverlayLayout layout) => new(
        layout.Rows.X,
        RecorderFilesStartY(layout),
        layout.Rows.Width,
        104f
    );

    private MaterialRect RecorderFileRect(OverlayLayout layout, int index) => new(
        layout.Rows.X,
        RecorderFilesStartY(layout) + index * (RecorderFileHeight + 10f),
        layout.Rows.Width,
        RecorderFileHeight
    );

    private float RecorderHistoryHeight => recordingFiles.Count == 0
        ? 104f
        : recordingFiles.Count * RecorderFileHeight + Math.Max(0, recordingFiles.Count - 1) * 10f;

    private float RecorderContentHeight(OverlayLayout layout) {
        return IsRecorderLibrary ? 98f + RecorderHistoryHeight + 8f : RecorderSettingsHeight + 8f;
    }

    private string RecordingLibraryTitle => recordingLibraryKind switch {
        RecordingLibraryKind.DeathReplay => "死亡回放",
        RecordingLibraryKind.Automatic => "自动录像",
        _ => "手动录像"
    };

    private static MaterialRect RecorderButtonRect(MaterialRect hero, int index) {
        const float gap = 10f;
        float[] widths = [164f, 196f, 112f];
        float total = widths.Sum() + gap * (widths.Length - 1);
        float x = hero.Right - total - 20f;
        for (int current = 0; current < index; current++) x += widths[current] + gap;
        return new MaterialRect(x, hero.Y + 92f, widths[Math.Clamp(index, 0, widths.Length - 1)], 42f);
    }

    private static MaterialRect RecorderFileOpenRect(MaterialRect row) =>
        new(row.Right - 214f, row.Center.Y - 19f, 92f, 38f);

    private static MaterialRect RecorderFileDeleteRect(MaterialRect row) =>
        new(row.Right - 110f, row.Center.Y - 19f, 92f, 38f);

    private static MaterialRect RecordingDeleteModalRect() => new(610f, 380f, 700f, 320f);

    private static MaterialRect RecordingDeleteCancelRect(MaterialRect modal) =>
        new(modal.X + 46f, modal.Bottom - 76f, 284f, 46f);

    private static MaterialRect RecordingDeleteConfirmRect(MaterialRect modal) =>
        new(modal.Right - 330f, modal.Bottom - 76f, 284f, 46f);
}
