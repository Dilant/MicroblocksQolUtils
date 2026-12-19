using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private void UpdateMouse(OverlayLayout layout) {
        Vector2 mouse = MaterialTouch.Position;
        if (MaterialTouch.WheelDelta != 0 && layout.Body.Contains(mouse)) {
            float step = IsProfilerTab ? ProfilerScrollStep : 178f;
            rowScroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * step, MaxRowScroll(layout));
        }
        if (!MaterialTouch.WasMoved && !MaterialTouch.PressedLeftButton) return;

        if (skipClickAfterEditExit) {
            // The closing click only moves the highlight; it does not activate the row.
            if (layout.Rows.Contains(mouse)) {
                for (int index = 0; index < CurrentRows.Count; index++) {
                    if (!layout.Row(index, rowScroll.Offset).Contains(mouse)) continue;
                    selectedRow = index;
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
        if (IsProfilerTab) {
            if (MaterialTouch.PressedLeftButton) {
                if (ProfilerStartRect(layout).Contains(mouse)) StartProfilerSampling();
                else if (ProfilerSimpleModeRect(layout).Contains(mouse)) SetProfilerSimpleMode(true);
                else if (ProfilerProfessionalModeRect(layout).Contains(mouse)) SetProfilerSimpleMode(false);
            }
            return;
        }
        if (!layout.Rows.Contains(mouse)) return;
        for (int index = 0; index < CurrentRows.Count; index++) {
            MaterialRect rect = layout.Row(index, rowScroll.Offset);
            if (!rect.Contains(mouse)) continue;
            selectedRow = index;
            SettingRow row = CurrentRows[index];
            if (MaterialTouch.PressedLeftButton) ActivateMouse(row, rect, mouse);
            return;
        }
    }

    private void UpdateDropdown(OverlayLayout layout) {
        SettingRow? row = dropdownRow;
        if (row?.Options is null || row.Options.Count == 0 || !CurrentRows.Contains(row)) {
            CloseDropdown();
            return;
        }
        if (Input.Pause.Pressed) {
            CloseDropdown(playSound: false);
            BeginClose(CloseDestination.Game);
            return;
        }
        if (Input.MenuCancel.Pressed || Input.ESC.Pressed || MInput.Keyboard.Pressed(Keys.Escape)) {
            CloseDropdown();
            return;
        }
        if (Input.MenuUp.Pressed) {
            MoveDropdownHighlight(-1);
            return;
        }
        if (Input.MenuDown.Pressed) {
            MoveDropdownHighlight(1);
            return;
        }
        if (Input.MenuConfirm.Pressed
            || MInput.Keyboard.Pressed(Keys.Enter)
            || MInput.Keyboard.Pressed(Keys.Space)) {
            CommitDropdown();
            return;
        }

        MaterialRect menu = DropdownRect(layout, row);
        if (MaterialTouch.WheelDelta != 0 && menu.Contains(MaterialTouch.Position)) {
            int visibleCount = DropdownVisibleCount(row);
            int maximum = Math.Max(0, row.Options.Count - visibleCount);
            dropdownFirstVisible = Math.Clamp(
                dropdownFirstVisible - Math.Sign(MaterialTouch.WheelDelta), 0, maximum);
            dropdownHighlight = Math.Clamp(dropdownHighlight, dropdownFirstVisible,
                dropdownFirstVisible + visibleCount - 1);
        }
        if (MaterialTouch.WasMoved || MaterialTouch.PressedLeftButton) {
            int visibleCount = DropdownVisibleCount(row);
            for (int visibleIndex = 0; visibleIndex < visibleCount; visibleIndex++) {
                if (!DropdownItemRect(menu, visibleIndex).Contains(MaterialTouch.Position)) continue;
                dropdownHighlight = dropdownFirstVisible + visibleIndex;
                if (MaterialTouch.PressedLeftButton) CommitDropdown();
                return;
            }
        }
        if (MaterialTouch.PressedLeftButton) CloseDropdown();
    }

    private void OpenDropdown(SettingRow row) {
        if (row.Options is null || row.Options.Count == 0 || row.SelectOption is null) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        dropdownRow = row;
        dropdownHighlight = Math.Clamp(row.SelectedOption?.Invoke() ?? 0, 0, row.Options.Count - 1);
        dropdownFirstVisible = 0;
        EnsureDropdownHighlightVisible();
        Audio.Play("event:/ui/main/button_select");
    }

    private void MoveDropdownHighlight(int direction) {
        SettingRow? row = dropdownRow;
        if (row?.Options is null || row.Options.Count == 0) return;
        dropdownHighlight = (dropdownHighlight + Math.Sign(direction) + row.Options.Count) % row.Options.Count;
        EnsureDropdownHighlightVisible();
        Audio.Play("event:/ui/main/rollover_down");
    }

    private void EnsureDropdownHighlightVisible() {
        SettingRow? row = dropdownRow;
        if (row?.Options is null) return;
        int visibleCount = DropdownVisibleCount(row);
        if (dropdownHighlight < dropdownFirstVisible) dropdownFirstVisible = dropdownHighlight;
        else if (dropdownHighlight >= dropdownFirstVisible + visibleCount)
            dropdownFirstVisible = dropdownHighlight - visibleCount + 1;
        dropdownFirstVisible = Math.Clamp(dropdownFirstVisible, 0,
            Math.Max(0, row.Options.Count - visibleCount));
    }

    private void CommitDropdown() {
        SettingRow? row = dropdownRow;
        if (row?.Options is null || row.SelectOption is null || row.Options.Count == 0) {
            CloseDropdown();
            return;
        }
        row.SelectOption(Math.Clamp(dropdownHighlight, 0, row.Options.Count - 1));
        row.Pulse = 1f;
        dropdownRow = null;
        Audio.Play("event:/ui/main/button_toggle_on");
    }

    private void CloseDropdown(bool playSound = true) {
        if (dropdownRow is null) return;
        dropdownRow = null;
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void ActivateMouse(SettingRow row, MaterialRect rect, Vector2 mouse) {
        if (!row.Enabled() || row.Kind == SettingKind.Status) {
            if (!row.Enabled()) Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        if (row.Kind == SettingKind.Range) {
            if (RangeValueRect(rect).Contains(mouse)) {
                StartEdit(row);
                return;
            }
            draggedSlider = row;
            ApplySliderMouse(row, SliderRect(rect), mouse.X);
            Audio.Play("event:/ui/main/button_select");
            return;
        }
        if (row.Kind == SettingKind.Text) {
            StartEdit(row);
            return;
        }
        Activate(row);
    }

    private void UpdateSliderDrag(OverlayLayout layout) {
        SettingRow row = draggedSlider!;
        int index = CurrentRows.IndexOf(row);
        if (index < 0 || !MaterialTouch.CheckLeftButton) {
            draggedSlider = null;
            return;
        }
        MaterialRect rect = IsRecorderTab
            ? RecorderSettingRect(layout, index)
            : layout.Row(index, rowScroll.Offset);
        ApplySliderMouse(row, SliderRect(rect), MaterialTouch.Position.X);
        if (MaterialTouch.ReleasedLeftButton) draggedSlider = null;
    }

    private static void ApplySliderMouse(SettingRow row, MaterialRect track, float mouseX) {
        float normalized = Math.Clamp((mouseX - track.X) / Math.Max(1f, track.Width), 0f, 1f);
        row.SetNormalized?.Invoke(normalized);
        row.Pulse = 1f;
    }

    /// <summary>
    /// Runs one frame of the edit box; returns false only when a click outside ended the edit.
    /// </summary>
    private bool UpdateTextEdit(OverlayLayout layout) {
        if (MaterialTextInputFocus.Pressed(Keys.Escape) || Input.MenuCancel.Pressed) {
            CancelEdit();
            return true;
        }
        if (MaterialTextInputFocus.Pressed(Keys.Enter)) {
            CommitEdit();
            return true;
        }
        if (MaterialTouch.PressedLeftButton) {
            int index = CurrentRows.IndexOf(editingRow!);
            MaterialRect control = index < 0
                ? default
                : editingRow!.Kind == SettingKind.Range
                    ? RangeValueRect(IsRecorderTab
                        ? RecorderSettingRect(layout, index)
                        : layout.Row(index, rowScroll.Offset))
                    : WideControlRect(IsRecorderTab
                        ? RecorderSettingRect(layout, index)
                        : layout.Row(index, rowScroll.Offset));
            if (index >= 0 && control.Contains(MaterialTouch.Position)) return true;
            CommitEdit();
            return editingRow is not null;
        }
        return true;
    }

    private void StartEdit(SettingRow row) {
        if (row.EditValue is null || row.CommitEdit is null) return;
        editingRow = row;
        editBuffer = row.EditValue();
        imeText = "";
        editError = 0f;
        editBlink.Reset();
        SubscribeTextInput();
        MaterialTextInputFocus.Focus(this);
        Audio.Play("event:/ui/main/button_select");
    }

    private void CommitEdit() {
        SettingRow? row = editingRow;
        if (row?.CommitEdit is null) {
            CancelEdit();
            return;
        }
        if (!row.CommitEdit(editBuffer)) {
            editError = 1f;
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        row.Pulse = 1f;
        editingRow = null;
        editBuffer = "";
        imeText = "";
        ReleaseFocusedInput();
        Audio.Play("event:/ui/main/button_select");
    }

    private void CancelEdit() {
        editingRow = null;
        editBuffer = "";
        imeText = "";
        editError = 0f;
        ReleaseFocusedInput();
        Audio.Play("event:/ui/main/button_back");
    }

    private void OnTextInput(char character) {
        if (editingRow is null) return;
        if (character == '\b') {
            if (editBuffer.Length > 0) editBuffer = editBuffer[..^1];
        } else if (!char.IsControl(character) && editBuffer.Length < editingRow.MaxInputLength) {
            if (editingRow.NumericInput && !char.IsDigit(character)) return;
            editBuffer += character;
        } else {
            return;
        }
        imeText = "";
        editError = 0f;
        editBlink.Reset();
    }

    private void OnTextEditing(string? text, int start, int length) {
        _ = start;
        _ = length;
        if (editingRow is null) return;
        imeText = text ?? "";
        editBlink.Reset();
    }

    private void ActivateSelected() {
        if (CurrentRows.Count == 0) return;
        Activate(CurrentRows[Math.Clamp(selectedRow, 0, CurrentRows.Count - 1)]);
    }

    private void Activate(SettingRow row) {
        if (!row.Enabled()) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        switch (row.Kind) {
            case SettingKind.Toggle:
                row.Change?.Invoke(row.ToggleValue?.Invoke() == true ? -1 : 1);
                break;
            case SettingKind.Range:
            case SettingKind.Text:
                StartEdit(row);
                return;
            case SettingKind.Enum:
                OpenDropdown(row);
                return;
            case SettingKind.Action:
                row.Change?.Invoke(1);
                break;
            case SettingKind.Status:
                return;
        }
        row.Pulse = 1f;
        Audio.Play("event:/ui/main/button_toggle_on");
    }

    private void AdjustSelected(int direction) {
        if (CurrentRows.Count == 0) return;
        SettingRow row = CurrentRows[Math.Clamp(selectedRow, 0, CurrentRows.Count - 1)];
        if (!row.Enabled() || row.Change is null
            || row.Kind is SettingKind.Action or SettingKind.Status or SettingKind.Text) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        row.Change(direction);
        row.Pulse = 1f;
        Audio.Play("event:/ui/main/button_toggle_on");
    }

    private void UpdateInteractions(OverlayLayout layout) {
        List<MaterialInteractionTarget> targets = [];

        if (pendingRecordingDelete is not null) {
            MaterialRect modal = RecordingDeleteModalRect();
            targets.Add(new MaterialInteractionTarget("settings.delete.cancel",
                RecordingDeleteCancelRect(modal)));
            targets.Add(new MaterialInteractionTarget("settings.delete.confirm",
                RecordingDeleteConfirmRect(modal)));
            MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
            return;
        }

        if (dropdownRow is not null) {
            MaterialRect menu = DropdownRect(layout, dropdownRow);
            int count = DropdownVisibleCount(dropdownRow);
            for (int visibleIndex = 0; visibleIndex < count; visibleIndex++) {
                int optionIndex = dropdownFirstVisible + visibleIndex;
                targets.Add(new MaterialInteractionTarget(
                    $"settings.dropdown.{optionIndex}",
                    DropdownItemRect(menu, visibleIndex),
                    Focused: optionIndex == dropdownHighlight
                ));
            }
            MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
            return;
        }

        for (int index = 0; index < tabs.Count; index++) {
            targets.Add(new MaterialInteractionTarget(
                $"settings.tab.{index}",
                layout.Tab(index, tabs.Count),
                Focused: index == selectedTab
            ));
        }

        if (IsRecorderTab) {
            MaterialRect hero = RecorderHeroRect(layout);
            bool active = AutoRecorder.IsRecording || AutoRecorder.ManualMode;
            targets.Add(new MaterialInteractionTarget("settings.recorder.folder", RecorderButtonRect(hero, 0)));
            targets.Add(new MaterialInteractionTarget("settings.recorder.toggle", RecorderButtonRect(hero, 1)));
            targets.Add(new MaterialInteractionTarget("settings.recorder.discard", RecorderButtonRect(hero, 2),
                Enabled: active));
            foreach (RecorderSettingsSection section in Enum.GetValues<RecorderSettingsSection>())
                targets.Add(new MaterialInteractionTarget($"settings.recorder.section.{section}",
                    RecorderSectionTabRect(layout, section), Focused: recorderSettingsSection == section));
            if (IsRecorderLibrary) {
                targets.Add(new MaterialInteractionTarget("settings.recorder.library.deaths",
                    RecorderLibraryTabRect(layout, 0), Focused: recordingLibraryKind == RecordingLibraryKind.DeathReplay));
                targets.Add(new MaterialInteractionTarget("settings.recorder.library.full",
                    RecorderLibraryTabRect(layout, 1), Focused: recordingLibraryKind == RecordingLibraryKind.Full));
                targets.Add(new MaterialInteractionTarget("settings.recorder.library.auto",
                    RecorderLibraryTabRect(layout, 2), Focused: recordingLibraryKind == RecordingLibraryKind.Automatic));
            }

            for (int index = 0; index < CurrentRows.Count; index++) {
                MaterialRect rect = RecorderSettingRect(layout, index);
                if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
                targets.Add(new MaterialInteractionTarget($"settings.row.{selectedTab}.{index}", rect,
                    CurrentRows[index].Enabled(), recorderSelectedItem == index));
            }
            for (int index = 0; IsRecorderLibrary && index < recordingFiles.Count; index++) {
                RecordingLibraryEntry file = recordingFiles[index];
                bool enabled = !IsRecordingFinalizing(file);
                MaterialRect rect = RecorderFileRect(layout, index);
                if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
                string key = $"settings.recorder.file.{file.Path}";
                targets.Add(new MaterialInteractionTarget(key, rect, Enabled: enabled,
                    Focused: recorderSelectedItem == CurrentRows.Count + index));
                targets.Add(new MaterialInteractionTarget(key + ".open", RecorderFileOpenRect(rect), Enabled: enabled));
                targets.Add(new MaterialInteractionTarget(key + ".delete", RecorderFileDeleteRect(rect), Enabled: enabled));
            }
        } else if (IsProfilerTab) {
            targets.Add(new MaterialInteractionTarget("settings.profiler.start", ProfilerStartRect(layout),
                Enabled: !ManagedCpuSampler.IsBusy));
            bool simple = MicroblocksQolUtilsModule.Settings.ProfilerSimpleMode;
            targets.Add(new MaterialInteractionTarget("settings.profiler.simple", ProfilerSimpleModeRect(layout),
                Focused: simple));
            targets.Add(new MaterialInteractionTarget("settings.profiler.professional",
                ProfilerProfessionalModeRect(layout), Focused: !simple));
        } else {
            for (int index = 0; index < CurrentRows.Count; index++) {
                MaterialRect rect = layout.Row(index, rowScroll.Offset);
                if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
                targets.Add(new MaterialInteractionTarget($"settings.row.{selectedTab}.{index}", rect,
                    CurrentRows[index].Enabled(), index == selectedRow));
            }
        }

        if (!IsProfilerTab) {
            for (int index = 0; index < CurrentRows.Count; index++) {
                SettingRow row = CurrentRows[index];
                if (!row.Enabled()) continue;
                MaterialRect rect = IsRecorderTab ? RecorderSettingRect(layout, index) : layout.Row(index, rowScroll.Offset);
                if (rect.Y < layout.Rows.Y || rect.Bottom > layout.Rows.Bottom) continue;
                string key = $"settings.editor.{selectedTab}.{index}";
                if (row.Kind == SettingKind.Range)
                    targets.Add(new(key + ".slider", SliderRect(rect), TouchKind: "slider"));
                if (row.Kind is SettingKind.Range or SettingKind.Text && row.EditValue is not null && row.CommitEdit is not null) {
                    targets.Add(new(key + ".text", row.Kind == SettingKind.Range ? RangeValueRect(rect) : rect,
                        TouchKind: row.Kind == SettingKind.Range ? "number" : "text", TouchText: row.EditValue(),
                        TouchMaxLength: row.MaxInputLength, TouchTextChanged: value => {
                            StartEdit(row); editBuffer = value; CommitEdit();
                        }));
                }
            }
        }
        MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
    }

    private void UpdateRowAnimations(OverlayLayout layout) {
        Vector2 mouse = MaterialTouch.Position;
        for (int tabIndex = 0; tabIndex < tabs.Count; tabIndex++) {
            List<SettingRow> animatedRows = tabIndex == selectedTab ? CurrentRows : tabs[tabIndex].Rows;
            for (int index = 0; index < animatedRows.Count; index++) {
                SettingRow row = animatedRows[index];
                bool current = tabIndex == selectedTab;
                bool recorder = current && tabs[tabIndex].RecorderPage;
                bool selected = current && (recorder
                    ? recorderSelectedItem == index
                    : index == selectedRow);
                bool hovered = current && layout.Rows.Contains(mouse) && (recorder
                    ? RecorderSettingRect(layout, index).Contains(mouse)
                    : layout.Row(index, rowScroll.Offset).Contains(mouse));
                row.FocusAnimation = Calc.Approach(row.FocusAnimation, selected ? 1f : 0f,
                    Engine.RawDeltaTime * 8f);
                row.HoverAnimation = Calc.Approach(row.HoverAnimation, hovered ? 1f : 0f,
                    Engine.RawDeltaTime * 10f);
                if (row.ToggleValue is not null) {
                    row.ToggleAnimation = Calc.Approach(row.ToggleAnimation,
                        row.ToggleValue() ? 1f : 0f, Engine.RawDeltaTime * 10f);
                }
                if (row.Normalized is not null) {
                    row.SliderAnimation = Calc.Approach(row.SliderAnimation,
                        row.Normalized(), Engine.RawDeltaTime * 8f);
                }
                row.Pulse = Calc.Approach(row.Pulse, 0f, Engine.RawDeltaTime * 3.5f);
            }
        }
    }

    private void EnsureRowVisible() {
        OverlayLayout layout = OverlayLayout.Create(1f - Ease.CubeOut(ease));
        int band = selectedRow / Columns;
        float top = band * (RowHeight + RowGap);
        rowScroll.EnsureVisible(top, top + RowHeight, layout.Rows.Height, MaxRowScroll(layout));
    }

    private void OpenBindingConfig(bool controller) {
        if (bindingConfig is not null) return;

        void OnClose() {
            bindingConfig = null;
            Visible = true;
            inputDelay = 0.16f;
            MicroblocksQolUtilsModule.Instance.SaveSettings();
        }

        bindingConfig = controller
            ? new ModuleSettingsButtonConfigUI(MicroblocksQolUtilsModule.Instance) { OnClose = OnClose }
            : new ModuleSettingsKeyboardConfigUI(MicroblocksQolUtilsModule.Instance) { OnClose = OnClose };
        Visible = false;
        level.Add(bindingConfig);
        level.OnEndOfFrame += () => level.Entities.UpdateLists();
    }

    private void SubscribeTextInput() {
        if (textInputSubscribed) return;
        textInputSubscribed = true;
        TextInput.OnInput += OnTextInput;
        TextInputEXT.TextEditing += OnTextEditing;
    }

    private void ReleaseFocusedInput() {
        if (textInputSubscribed) {
            textInputSubscribed = false;
            TextInput.OnInput -= OnTextInput;
            TextInputEXT.TextEditing -= OnTextEditing;
        }
        MaterialTextInputFocus.Blur(this);
    }

    private MaterialRect DropdownControlRect(OverlayLayout layout, SettingRow row) {
        int index = CurrentRows.IndexOf(row);
        if (index < 0) return default;
        MaterialRect rowRect = IsRecorderTab
            ? RecorderSettingRect(layout, index)
            : layout.Row(index, rowScroll.Offset);
        return WideControlRect(rowRect);
    }

    private MaterialRect DropdownRect(OverlayLayout layout, SettingRow row) {
        MaterialRect control = DropdownControlRect(layout, row);
        float height = DropdownVisibleCount(row) * DropdownItemHeight + 12f;
        float y = control.Bottom + 6f;
        if (y + height > layout.Body.Bottom) y = control.Y - height - 6f;
        y = Math.Clamp(y, layout.Body.Y, Math.Max(layout.Body.Y, layout.Body.Bottom - height));
        return new MaterialRect(control.X, y, control.Width, height);
    }

    private static MaterialRect DropdownItemRect(MaterialRect menu, int visibleIndex) => new(
        menu.X + 6f,
        menu.Y + 6f + visibleIndex * DropdownItemHeight,
        menu.Width - 12f,
        DropdownItemHeight
    );

    private static int DropdownVisibleCount(SettingRow row) =>
        Math.Min(DropdownMaxVisibleItems, row.Options?.Count ?? 0);

    private static void SetTextInputRectangle(MaterialRect rect) {
        float xScale = Engine.ViewWidth / ScreenWidth;
        float yScale = Engine.ViewHeight / ScreenHeight;
        TextInputEXT.SetInputRectangle(new Rectangle(
            (int)(rect.X * xScale),
            (int)(rect.Y * yScale),
            Math.Max(1, (int)(rect.Width * xScale)),
            Math.Max(1, (int)(rect.Height * yScale))
        ));
    }
}
