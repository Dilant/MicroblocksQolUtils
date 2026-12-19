using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private void RenderNavigation(OverlayLayout layout, MaterialPalette palette) {
        MaterialSplitPageChrome.RenderNavigationSurface(layout.Navigation, palette, ease);
        MaterialUiKit.Text("功能分类",
            new Vector2(layout.NavigationItems.X + 8f,
                layout.Navigation.Y + OverlayLayout.NavigationHeaderHeight / 2f),
            new Vector2(0f, 0.5f), MaterialTextRole.Label, palette.Primary, ease,
            scaleOverride: 0.26f);

        for (int index = 0; index < tabs.Count; index++) {
            string key = $"settings.tab.{index}";
            MaterialRect tab = layout.Tab(index, tabs.Count);
            bool selected = index == selectedTab;
            SettingsTab settingsTab = tabs[index];
            MaterialSplitPageChrome.RenderSimpleTab(motion, key, tab, settingsTab.Icon,
                settingsTab.Title, selected, palette.Primary, palette, ease);
        }
    }

    private static void RenderContentHeading(string title, string icon, OverlayLayout layout,
        MaterialPalette palette, float alpha) {
        MaterialSplitPageChrome.RenderContentHeading(layout.ContentHeader, icon, title,
            layout.ContentHeader.Width - 56f, palette.Primary, palette, alpha);
    }

    private void RenderContent(OverlayLayout layout, MaterialPalette palette) {
        MaterialSplitPageChrome.RenderContentSurface(layout.Body, palette, ease);
        if (IsRecorderTab) {
            RenderRecorderPage(layout, palette);
            return;
        }
        if (IsProfilerTab) {
            RenderProfilerContent(layout, palette);
            return;
        }
        SettingsTab tab = tabs[selectedTab];
        RenderContentHeading(tab.Title, tab.Icon, layout, palette, ease * contentEase);
        RenderRows(layout, palette);

        float maximum = MaxRowScroll(layout);
        if (maximum <= 0f) return;
        float ratio = layout.Rows.Height / (layout.Rows.Height + maximum);
        float thumbHeight = Math.Max(52f, layout.Rows.Height * ratio);
        float travel = layout.Rows.Height - thumbHeight;
        float y = layout.Rows.Y + (maximum <= 0f ? 0f : rowScroll.Offset / maximum * travel);
        MaterialUi.RoundedRect(layout.Rows.Right + 8f, layout.Rows.Y, 5f, layout.Rows.Height, 2.5f,
            palette.Outline * (0.18f * ease));
        MaterialUi.RoundedRect(layout.Rows.Right + 8f, y, 5f, thumbHeight, 2.5f,
            palette.Primary * (0.68f * ease));
    }

    private void RenderRows(OverlayLayout layout, MaterialPalette palette) {
        List<SettingRow> rows = CurrentRows;
        rowViewport.Render(layout.Rows, () => {
            for (int index = 0; index < rows.Count; index++) {
                SettingRow row = rows[index];
                MaterialRect rect = layout.Row(index, rowScroll.Offset)
                    .Offset(0f, (1f - contentEase) * 14f);
                if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
                RenderRow(row, rect, palette, ease * contentEase, $"settings.row.{selectedTab}.{index}");
            }
        });
    }

    private void RenderRow(SettingRow row, MaterialRect rect, MaterialPalette palette, float alpha, string key) {
        bool enabled = row.Enabled();
        bool highlighted = row.HighlightWhenOn && row.ToggleValue?.Invoke() == true;
        float emphasis = Math.Max(row.Pulse * 0.42f,
            Math.Max(motion.Emphasis(key), Math.Max(row.FocusAnimation, row.HoverAnimation * 0.72f)));
        Color fill = highlighted
            ? Color.Lerp(palette.Primary * 0.18f, palette.Primary * 0.34f, Math.Max(emphasis, 0.35f))
            : Color.Lerp(palette.SurfaceHigh * 0.66f, palette.SurfaceHighest, emphasis);
        if (emphasis > 0.02f) {
            MaterialUi.RoundedRect(rect.X, rect.Y + 3f, rect.Width, rect.Height, 23f,
                Color.Black * (0.08f * alpha * emphasis));
        }
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 23f,
            fill * (alpha * (enabled ? 1f : 0.48f)));
        motion.RenderStateLayer(key, rect, 23f, palette.Primary, alpha * (enabled ? 1f : 0.45f));
        if (emphasis > 0.01f) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 23f,
                1f + emphasis, palette.Primary * (alpha * emphasis));
        }
        if (highlighted) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 23f,
                2f, palette.Primary * (0.92f * alpha));
        }

        Color labelColor = highlighted
            ? palette.Primary
            : enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.55f;
        bool centeredLabel = row.Kind is SettingKind.Toggle or SettingKind.Action;
        Vector2 labelPosition = centeredLabel
            ? new Vector2(rect.X + 18f, rect.Center.Y)
            : new Vector2(rect.X + 18f, rect.Y + 12f);
        MaterialUiKit.Text(row.Label, labelPosition,
            centeredLabel ? new Vector2(0f, 0.5f) : Vector2.Zero,
            MaterialTextRole.Label, labelColor, alpha, scaleOverride: 0.31f);

        switch (row.Kind) {
            case SettingKind.Toggle:
                RenderToggle(row, rect, palette, alpha, enabled);
                break;
            case SettingKind.Range:
                RenderRange(row, rect, palette, alpha, enabled);
                break;
            case SettingKind.Enum:
                RenderEnum(row, rect, palette, alpha, enabled);
                break;
            case SettingKind.Text:
                RenderTextField(row, rect, palette, alpha, enabled);
                break;
            case SettingKind.Action:
                RenderAction(row, rect, palette, alpha, enabled);
                break;
            case SettingKind.Status:
                RenderStatus(row, rect, palette, alpha);
                break;
        }
    }

    private static void RenderToggle(SettingRow row, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialRect control = ToggleRect(rect);
        float state = row.ToggleAnimation;
        Color track = Color.Lerp(palette.Outline * 0.45f, palette.Primary, state);
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, control.Height / 2f,
            track * (alpha * (enabled ? 1f : 0.45f)));
        float knobX = MathHelper.Lerp(control.X + 14f, control.Right - 14f, state);
        MaterialUi.Circle(new Vector2(knobX, control.Center.Y), 10f,
            Color.Lerp(palette.OnSurfaceVariant, palette.OnPrimary, state) * alpha);
        MaterialUiKit.Text(row.ToggleValue?.Invoke() == true ? "开" : "关",
            new Vector2(control.X - 14f, control.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Caption, palette.OnSurfaceVariant, alpha, scaleOverride: 0.27f);
    }

    private void RenderRange(SettingRow row, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialRect track = SliderRect(rect);
        float state = row.SliderAnimation;
        MaterialUi.RoundedRect(track.X, track.Y, track.Width, track.Height, track.Height / 2f,
            palette.Outline * (0.32f * alpha));
        float fillWidth = Math.Max(track.Height, track.Width * state);
        MaterialUi.RoundedRect(track.X, track.Y, fillWidth, track.Height, track.Height / 2f,
            palette.Primary * (alpha * (enabled ? 1f : 0.45f)));
        MaterialUi.Circle(new Vector2(track.X + track.Width * state, track.Center.Y), 10f,
            palette.Primary * (alpha * (enabled ? 1f : 0.45f)));
        MaterialRect valueRect = RangeValueRect(rect);
        bool editing = editingRow == row;
        Color outline = editError > 0f && editing ? Color.OrangeRed : editing ? palette.Primary : palette.Outline;
        MaterialUi.RoundedRect(valueRect.X, valueRect.Y, valueRect.Width, valueRect.Height, 15f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(valueRect.X, valueRect.Y, valueRect.Width, valueRect.Height, 15f,
            editing ? 2f : 1f, outline * (alpha * (editing ? 1f : 0.48f)));
        string shown = editing ? editBuffer + imeText : row.Value();
        string visible = Trim(shown, 13);
        // Draw by advance so trailing spaces keep their width,
        // and the caret stays right after the last character.
        SystemTtfFont.DrawAdvance(visible, valueRect.Center, new Vector2(0.5f), 0.26f,
            (enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f) * alpha,
            UiFontWeight.Bold);
        if (editing) {
            if (editBlink.Visible) {
                float caretX = Math.Min(valueRect.Right - 8f,
                    valueRect.Center.X + SystemTtfFont.MeasureAdvance(visible, 0.26f,
                        UiFontWeight.Bold) / 2f + 2f);
                MaterialUi.Line(new Vector2(caretX, valueRect.Y + 7f),
                    new Vector2(caretX, valueRect.Bottom - 7f), 2f, palette.Primary * alpha);
            }
            // The IME candidate window must not flicker with the caret.
            MaterialTextInputFocus.SetTextInputRectangle(valueRect);
        }
    }

    private void RenderEnum(SettingRow row, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialRect control = WideControlRect(rect);
        bool open = dropdownRow == row;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.72f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f,
            open ? 2f : 1f, (open ? palette.Primary : palette.Outline) * (alpha * (open ? 1f : 0.48f)));
        MaterialUiKit.Text(Trim(row.Value(), 34), new Vector2(control.X + 14f, control.Center.Y),
            new Vector2(0f, 0.5f), MaterialTextRole.Label,
            enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f, alpha, scaleOverride: 0.28f);
        MaterialUiKit.Text(open ? "▲" : "▼", new Vector2(control.Right - 16f, control.Center.Y),
            new Vector2(1f, 0.5f), MaterialTextRole.Label, palette.OnSurfaceVariant, alpha,
            scaleOverride: 0.20f);
    }

    private void RenderDropdown(OverlayLayout layout, MaterialPalette palette) {
        SettingRow? row = dropdownRow;
        if (row?.Options is null || row.Options.Count == 0) return;
        MaterialRect menu = DropdownRect(layout, row);
        float alpha = ease * contentEase;
        MaterialUi.RoundedRect(menu.X, menu.Y + 5f, menu.Width, menu.Height, 18f,
            Color.Black * (0.24f * alpha));
        MaterialUi.RoundedRect(menu.X, menu.Y, menu.Width, menu.Height, 18f,
            palette.SurfaceHighest * alpha);
        MaterialUi.RoundedOutline(menu.X, menu.Y, menu.Width, menu.Height, 18f, 1f,
            palette.Outline * (0.58f * alpha));

        int visibleCount = DropdownVisibleCount(row);
        int selected = row.SelectedOption?.Invoke() ?? -1;
        for (int visibleIndex = 0; visibleIndex < visibleCount; visibleIndex++) {
            int optionIndex = dropdownFirstVisible + visibleIndex;
            string key = $"settings.dropdown.{optionIndex}";
            MaterialRect item = DropdownItemRect(menu, visibleIndex);
            bool highlighted = optionIndex == dropdownHighlight;
            bool current = optionIndex == selected;
            if (highlighted) {
                MaterialUi.RoundedRect(item.X, item.Y, item.Width, item.Height, 13f,
                    palette.Primary * (0.88f * alpha));
            }
            motion.RenderStateLayer(key, item, 13f,
                highlighted ? palette.OnPrimary : palette.Primary, alpha);
            MaterialUiKit.Text(Trim(row.Options[optionIndex], 38),
                new Vector2(item.X + 14f, item.Center.Y), new Vector2(0f, 0.5f),
                MaterialTextRole.Label,
                highlighted ? palette.OnPrimary : palette.OnSurface,
                alpha, scaleOverride: 0.27f);
            if (current) {
                MaterialUiKit.Text("✓", new Vector2(item.Right - 14f, item.Center.Y),
                    new Vector2(1f, 0.5f), MaterialTextRole.Label,
                    highlighted ? palette.OnPrimary : palette.Primary,
                    alpha, scaleOverride: 0.25f);
            }
        }

        if (row.Options.Count > visibleCount) {
            float trackHeight = menu.Height - 16f;
            float thumbHeight = Math.Max(28f, trackHeight * visibleCount / row.Options.Count);
            float maximum = row.Options.Count - visibleCount;
            float thumbY = menu.Y + 8f + (trackHeight - thumbHeight) * dropdownFirstVisible / maximum;
            MaterialUi.RoundedRect(menu.Right - 5f, menu.Y + 8f, 3f, trackHeight, 1.5f,
                palette.Outline * (0.28f * alpha));
            MaterialUi.RoundedRect(menu.Right - 5f, thumbY, 3f, thumbHeight, 1.5f,
                palette.Primary * (0.82f * alpha));
        }
    }

    private void RenderTextField(SettingRow row, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialRect control = WideControlRect(rect);
        bool editing = editingRow == row;
        Color outline = editError > 0f && editing ? Color.OrangeRed : editing ? palette.Primary : palette.Outline;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 15f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 15f,
            editing ? 2f : 1f, outline * (alpha * (editing ? 1f : 0.48f)));
        string shown = editing ? editBuffer + imeText : row.Value();
        string placeholder = row.Placeholder ?? "点击输入";
        string text = shown.Length == 0 ? placeholder : shown;
        Color color = shown.Length == 0 ? palette.OnSurfaceVariant * 0.55f : palette.OnSurface;
        // Draw by advance so leading spaces keep their width.
        SystemTtfFont.DrawAdvance(TrimFromLeft(text, 46),
            new Vector2(control.X + 14f, control.Center.Y), new Vector2(0f, 0.5f), 0.27f,
            (enabled ? color : color * 0.45f) * alpha, UiFontWeight.Regular);
        if (editing && editBlink.Visible) {
            string visible = TrimFromLeft(shown, 46);
            float caretX = Math.Min(control.Right - 12f,
                control.X + 14f + SystemTtfFont.MeasureAdvance(visible, 0.27f) + 2f);
            MaterialUi.Line(new Vector2(caretX, control.Y + 7f),
                new Vector2(caretX, control.Bottom - 7f), 2f, palette.Primary * alpha);
        }
        if (editing) MaterialTextInputFocus.SetTextInputRectangle(control);
    }

    private static void RenderAction(SettingRow row, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialRect control = ActionControlRect(row, rect);
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            (enabled ? palette.Primary : palette.Outline) * (alpha * (enabled ? 0.88f : 0.25f)));
        MaterialUiKit.Text(row.Value(), control.Center, new Vector2(0.5f),
            MaterialTextRole.Label, enabled ? palette.OnPrimary : palette.OnSurfaceVariant * 0.55f,
            alpha, scaleOverride: 0.28f);
    }

    private static void RenderStatus(SettingRow row, MaterialRect rect, MaterialPalette palette, float alpha) {
        MaterialUiKit.Text(Trim(row.Value(), 42), new Vector2(rect.X + 18f, rect.Bottom - 31f),
            Vector2.Zero, MaterialTextRole.Body, palette.Primary, alpha, scaleOverride: 0.30f);
    }

    private void RenderRecordingDeleteModal(MaterialPalette palette) {
        RecordingLibraryEntry? pending = pendingRecordingDelete;
        if (pending is null) return;
        MaterialRect modal = RecordingDeleteModalRect();
        Draw.Rect(0f, 0f, ScreenWidth, ScreenHeight, Color.Black * (0.58f * ease));
        MaterialUiKit.Surface(modal, 32f, palette, ease);
        MaterialUiKit.Text("删除这段录像？", new Vector2(modal.Center.X, modal.Y + 42f),
            new Vector2(0.5f, 0f), MaterialTextRole.Title, palette.OnSurface, ease, scaleOverride: 0.46f);
        MaterialUiKit.Text(Trim(pending.Value.FileName, 52), new Vector2(modal.Center.X, modal.Y + 103f),
            new Vector2(0.5f, 0f), MaterialTextRole.Body, palette.OnSurfaceVariant, ease,
            scaleOverride: 0.29f);
        MaterialUiKit.Text(pending.Value.Pending
                ? "未导出的录制源会从磁盘永久删除，此操作无法撤销。"
                : "文件会从磁盘永久删除，此操作无法撤销。",
            new Vector2(modal.Center.X, modal.Y + 145f),
            new Vector2(0.5f, 0f), MaterialTextRole.Caption, new Color(255, 183, 190), ease,
            scaleOverride: 0.27f);
        RenderRecorderButton(RecordingDeleteCancelRect(modal), "取消", true, palette, ease,
            "settings.delete.cancel");
        RenderRecorderButton(RecordingDeleteConfirmRect(modal), "永久删除", true, palette, ease,
            "settings.delete.confirm", danger: true);
    }

    private static MaterialRect ToggleRect(MaterialRect row) => new(
        row.Right - 78f, row.Center.Y - 14f, 58f, 28f);

    private static MaterialRect SliderRect(MaterialRect row) => new(row.X + 20f, row.Y + 61f,
        Math.Max(40f, row.Width - 154f), 7f);

    private static MaterialRect RangeValueRect(MaterialRect row) => new(row.Right - 118f, row.Y + 46f, 98f, 34f);

    private static MaterialRect WideControlRect(MaterialRect row) => new(row.X + 18f, row.Y + 45f,
        row.Width - 36f, 35f);

    private static MaterialRect ActionControlRect(SettingRow row, MaterialRect rect) {
        float textWidth = SystemTtfFont.MeasureVisible(row.Value(), 0.28f, UiFontWeight.Bold).X;
        float width = Math.Clamp(textWidth + 38f, 98f, 250f);
        return new MaterialRect(rect.Right - width - 18f, rect.Center.Y - 19f, width, 38f);
    }
}
