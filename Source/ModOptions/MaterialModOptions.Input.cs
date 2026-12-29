using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    /// <summary>A tap moves one step; holding ramps; dragging stays pixel-linear.</summary>
    private bool HandleRangeKeyboard(TextMenu.Item? item) {
        if (item is null) {
            ResetKeyboardSlider();
            return false;
        }
        bool left = Input.MenuLeft.Check || MInput.Keyboard.Check(Keys.A);
        bool right = Input.MenuRight.Check || MInput.Keyboard.Check(Keys.D);
        int direction = left == right ? 0 : left ? -1 : 1;
        if (direction == 0) {
            ResetKeyboardSlider();
            return false;
        }

        bool isRange = TryGetOption(item, out OptionSnapshot option)
            && option.Kind == OptionKind.Range;
        IntSliderSnapshot slider = default;
        bool isIntSlider = !isRange && TryGetIntSlider(item, out slider);
        if (!isRange && !isIntSlider) {
            ResetKeyboardSlider();
            return false;
        }

        bool atLimit = isRange
            ? direction < 0 ? option.Index <= 0 : option.Index >= option.Options.Count - 1
            : direction < 0 ? slider.Value <= slider.Minimum : slider.Value >= slider.Maximum;
        if (atLimit) {
            ResetKeyboardSlider();
            return false;
        }

        if (direction != keyboardSliderDirection) {
            // The first tap is always exactly one minimum step; repeated events are ignored
            // below because the hold timer owns the acceleration.
            keyboardSliderDirection = direction;
            keyboardSliderHold = 0f;
            keyboardSliderAccumulator = 0f;
            bool tapped = isRange
                ? SetOptionIndex(item, option.Index + direction)
                : SetIntSliderValue(item, slider, slider.Value + direction);
            if (tapped) sliderAudioCooldown = SliderAudioInterval;
            return true;
        }

        float previousHold = keyboardSliderHold;
        keyboardSliderHold += Engine.RawDeltaTime;
        const float delay = 0.2f;
        if (keyboardSliderHold <= delay) return true;

        int span = isRange ? Math.Max(1, option.Options.Count - 1)
            : Math.Max(1, slider.Maximum - slider.Minimum);
        float spanScale = Math.Clamp(MathF.Log10(span) / 4f, 0f, 1f);
        float ramp = 0.45f + 1.4f * spanScale;
        float maxRate = Math.Clamp(span / 2.5f, 15f, 800f);
        float startFraction = Math.Clamp((1f - spanScale) * 0.35f, 0f, 0.35f);
        float progress = Math.Clamp((keyboardSliderHold - delay) / ramp, 0f, 1f);
        progress *= progress;
        float rate = maxRate * (startFraction + (1f - startFraction) * progress);
        keyboardSliderAccumulator += rate * Engine.RawDeltaTime;
        if (previousHold <= delay) keyboardSliderAccumulator += 1f;
        int steps = (int)keyboardSliderAccumulator;
        if (steps <= 0) return true;
        keyboardSliderAccumulator -= steps;

        bool playSound = sliderAudioCooldown <= 0f;
        bool changed = isRange
            ? SetOptionIndex(item, option.Index + direction * steps, playSound)
            : SetIntSliderValue(item, slider, slider.Value + direction * steps, playSound);
        if (changed && playSound) sliderAudioCooldown = SliderAudioInterval;
        return true;
    }

    private void ResetKeyboardSlider() {
        keyboardSliderDirection = 0;
        keyboardSliderHold = 0f;
        keyboardSliderAccumulator = 0f;
    }

    private static bool RowConfirmPressed() =>
        Input.MenuConfirm.Pressed
        || MInput.Keyboard.Pressed(Keys.Enter)
        || MInput.Keyboard.Pressed(Keys.Space);

    private static bool RowGamepadConfirm() =>
        Input.MenuConfirm.Pressed
        && !MInput.Keyboard.Pressed(Keys.Enter)
        && !MInput.Keyboard.Pressed(Keys.Space);

    private bool HandleRowLeftRightKeyboard(TextMenu.Item? item) {
        if (item is null) {
            ResetKeyboardSlider();
            return false;
        }
        bool rangeHandled = HandleRangeKeyboard(item);
        if (!rangeHandled && !IsCompositeMenu(item)
            && (Input.MenuLeft.Pressed || Input.MenuRight.Pressed)) {
            if (Input.MenuLeft.Pressed) item.LeftPressed();
            if (Input.MenuRight.Pressed) item.RightPressed();
            return true;
        }
        return rangeHandled;
    }

    private void ActivateRowKeyboard(TextMenu.Item item, bool allowGameKeyboard) {
        if (item.Disabled) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        if (TryGetOption(item, out OptionSnapshot option)) {
            if (option.Kind == OptionKind.Switch) {
                SetOptionIndex(item, option.Index == 0 ? 1 : 0);
            } else if (option.Kind == OptionKind.Dropdown) {
                OpenDropdown(item, option);
            } else {
                ActivateItem(item);
            }
            return;
        }
        if (IsCompositeMenu(item)) {
            OpenSubpage(item);
            return;
        }
        if (TryGetStringSetting(item, out StringSettingEntry? setting)) {
            ArmStringSettingExit(setting!);
            OpenStringEditor(setting!, allowGameKeyboard);
            return;
        }
        ActivateItem(item);
    }

    private bool HandleRowSecondaryAction(TextMenu.Item? item, ModOptionsLayout layout) {
        if (item is null || !Input.MenuJournal.Pressed) return false;
        if (item.OnAltPressed is not null) {
            item.OnAltPressed();
            ConsumeMenuButton(Input.MenuJournal);
            return true;
        }
        if (TryGetDescriptionDetails(item, layout, out TextMenuExt.SubHeaderExt? description, out _)) {
            OpenDescriptionOverlay(item, description!);
            return true;
        }
        return false;
    }

    private static bool SetIntSliderValue(TextMenu.Item item, IntSliderSnapshot slider, int value,
        bool playSound = true) {
        if (item is not TextMenuExt.IntSlider intSlider) return false;
        value = Math.Clamp(value, slider.Minimum, slider.Maximum);
        if (value == intSlider.Index) return false;
        int previous = intSlider.Index;
        intSlider.PreviousIndex = previous;
        intSlider.Index = value;
        intSlider.OnValueChange?.Invoke(value);
        intSlider.ValueWiggler?.Start();
        if (playSound) {
            Audio.Play(value > previous
                ? "event:/ui/main/button_toggle_on"
                : "event:/ui/main/button_toggle_off");
        }
        return true;
    }

    private void UpdateMouse(ModOptionsLayout layout) {
        if (menu is null) return;
        Vector2 mouse = MaterialTouch.Position;
        if (draggedSlider is not null) {
            UpdateSliderDrag(layout, mouse);
            return;
        }
        bool scrolled = false;
        if (MaterialTouch.WheelDelta != 0) {
            float direction = -Math.Sign(MaterialTouch.WheelDelta);
            if (layout.Navigation.Contains(mouse)) {
                tabScroll.Scroll(direction * 180f, MaxTabScroll(layout));
                scrolled = true;
            } else if (layout.Rows.Contains(mouse)) {
                rowScroll.Scroll(direction * 220f, MaxRowScroll(layout));
                scrolled = true;
            }
        }

        // Do not retarget selection on a wheel-driven mouse-move frame.
        if (scrolled) return;
        if (!MaterialTouch.WasMoved && !MaterialTouch.PressedLeftButton) return;
        if (skipClickAfterInlineExit) {
            // The closing click only moves the highlight; it does not activate the row.
            if (RowAt(mouse, layout) is { } hovered) SelectItem(hovered.Item);
            return;
        }
        int tabIndex = TabIndexAt(mouse, layout);
        if (tabIndex >= 0) {
            ModTab tab = tabs[tabIndex];
            MaterialRect tabRect = layout.Tab(FilteredTabIndices().IndexOf(tabIndex), tabScroll.Offset);
            if (MaterialTouch.PressedLeftButton && tab.Pinnable && TabPinRect(tabRect).Contains(mouse)) {
                ToggleTabPin(tab);
            } else if (MaterialTouch.PressedLeftButton && tabIndex != selectedTab) {
                SelectTab(tabIndex);
            }
            return;
        }

        RowPlacement? placement = RowAt(mouse, layout);
        if (placement is null) return;
        if (!placement.Value.Item.Hoverable) {
            TryOpenDescriptionDetails(placement.Value, mouse);
            return;
        }
        SelectItem(placement.Value.Item);
        if (!MaterialTouch.PressedLeftButton) return;
        ActivateRowMouse(placement.Value.Item, placement.Value, mouse, handleFavorite: true);
    }

    private bool TryOpenDescriptionDetails(RowPlacement placement, Vector2 mouse) {
        if (!MaterialTouch.PressedLeftButton) return false;
        if (!TryGetDescriptionDetails(placement, placement.Rect.Width,
                out TextMenuExt.SubHeaderExt? description, out MaterialRect detailsRect)
            || !detailsRect.Contains(mouse)) return false;
        OpenDescriptionOverlay(placement.Item, description!);
        motion.Pulse(DescriptionDetailsKey(placement.Item), mouse);
        return true;
    }

    private void ActivateRowMouse(TextMenu.Item item, RowPlacement placement, Vector2 mouse,
        bool handleFavorite) {
        if (TryOpenDescriptionDetails(placement, mouse)) return;
        if (handleFavorite && CanFavorite(item)
            && FavoriteRect(PrimaryRect(placement)).Contains(mouse)) {
            ToggleFavorite(item);
            motion.Pulse(FavoriteKey(item), mouse);
            return;
        }
        if (item.Disabled) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        MaterialRect rect = placement.Rect;
        if (TryGetOption(item, out OptionSnapshot option)) {
            if (option.Kind == OptionKind.Switch) {
                SetOptionIndex(item, option.Index == 0 ? 1 : 0);
            } else if (option.Kind == OptionKind.Dropdown) {
                OpenDropdown(item, option);
            } else if (OptionControlRect(rect).Contains(mouse)) {
                draggedSlider = item;
                // A discrete press always ticks; only the drag that follows is throttled.
                if (SetOptionFromMouse(item, option, SliderControlRect(rect), mouse.X))
                    sliderAudioCooldown = SliderAudioInterval;
            }
        } else if (TryGetIntSlider(item, out IntSliderSnapshot slider)) {
            if (OptionControlRect(rect).Contains(mouse)) {
                draggedSlider = item;
                if (SetIntSliderFromMouse(item, slider, SliderControlRect(rect), mouse.X))
                    sliderAudioCooldown = SliderAudioInterval;
            }
        } else if (IsCompositeMenu(item)) {
            OpenSubpage(item);
        } else if (TryGetStringSetting(item, out StringSettingEntry? setting)) {
            // Touch uses the published "text" target; desktop mouse edits in place.
            if (!MaterialTouch.Connected) {
                ArmStringSettingExit(setting!);
                OpenStringEditor(setting!, allowGameKeyboard: false);
            }
        } else {
            ActivateItem(item);
        }
        motion.Pulse(ItemKey(item), mouse);
    }

    private void UpdateSliderDrag(ModOptionsLayout layout, Vector2 mouse) {
        if (!MaterialTouch.CheckLeftButton) {
            draggedSlider = null;
            return;
        }
        if (draggedSlider is not { } dragged) return;
        if (!TryGetRowPlacement(layout, dragged, out RowPlacement placement)) {
            draggedSlider = null;
            return;
        }
        if (TryGetOption(dragged, out OptionSnapshot option)
            && option.Kind == OptionKind.Range) {
            bool playSound = sliderAudioCooldown <= 0f;
            if (SetOptionFromMouse(dragged, option, SliderControlRect(placement.Rect), mouse.X,
                    playSound) && playSound) sliderAudioCooldown = SliderAudioInterval;
        } else if (TryGetIntSlider(dragged, out IntSliderSnapshot slider)) {
            bool playSound = sliderAudioCooldown <= 0f;
            if (SetIntSliderFromMouse(dragged, slider, SliderControlRect(placement.Rect), mouse.X,
                    playSound) && playSound) sliderAudioCooldown = SliderAudioInterval;
        }
    }

    private void CancelSliderDrag() => draggedSlider = null;

    private bool TryGetRowPlacement(ModOptionsLayout layout, TextMenu.Item item,
        out RowPlacement placement) {
        float y = layout.Rows.Y - ActiveRowScroll.Offset;
        foreach (RowEntry row in ActiveRows()) {
            float height = RowHeight(row, layout.Rows.Width);
            if (row.Item == item) {
                placement = new RowPlacement(row.Item, row.Description,
                    new MaterialRect(layout.Rows.X, y, layout.Rows.Width, height));
                return true;
            }
            y += height + RowGap;
        }
        placement = default;
        return false;
    }

    private static void ActivateItem(TextMenu.Item item) {
        item.ConfirmPressed();
        item.OnPressed?.Invoke();
    }

    private void UpdateDropdown(ModOptionsLayout layout) {
        TextMenu.Item? item = dropdownItem;
        if (item is null || !item.Visible || !TryGetOption(item, out OptionSnapshot option)
            || option.Kind != OptionKind.Dropdown) {
            CloseDropdown(playSound: false);
            return;
        }
        if (Input.Pause.Pressed && pauseLevel is not null) {
            CloseDropdown(playSound: false);
            BeginClose(CloseDestination.Game);
            return;
        }
        if (Input.MenuCancel.Pressed || Input.ESC.Pressed || MInput.Keyboard.Pressed(Keys.Escape)) {
            CloseDropdown();
            return;
        }
        if (Input.MenuUp.Pressed) {
            MoveDropdown(-1, option.Options.Count);
            return;
        }
        if (Input.MenuDown.Pressed) {
            MoveDropdown(1, option.Options.Count);
            return;
        }
        if (Input.MenuConfirm.Pressed
            || MInput.Keyboard.Pressed(Keys.Enter)
            || MInput.Keyboard.Pressed(Keys.Space)) {
            CommitDropdown(option);
            return;
        }

        MaterialRect dropdown = DropdownRect(layout, item, option.Options.Count);
        int visibleCount = DropdownVisibleCount(option.Options.Count);
        if (MaterialTouch.WheelDelta != 0 && dropdown.Contains(MaterialTouch.Position)) {
            dropdownFirstVisible = Math.Clamp(
                dropdownFirstVisible - Math.Sign(MaterialTouch.WheelDelta),
                0,
                Math.Max(0, option.Options.Count - visibleCount)
            );
            dropdownHighlight = Math.Clamp(dropdownHighlight, dropdownFirstVisible,
                dropdownFirstVisible + visibleCount - 1);
        }
        if (MaterialTouch.WasMoved || MaterialTouch.PressedLeftButton) {
            for (int visibleIndex = 0; visibleIndex < visibleCount; visibleIndex++) {
                MaterialRect row = DropdownItemRect(dropdown, visibleIndex);
                if (!row.Contains(MaterialTouch.Position)) continue;
                dropdownHighlight = dropdownFirstVisible + visibleIndex;
                if (MaterialTouch.PressedLeftButton) CommitDropdown(option);
                return;
            }
        }
        if (MaterialTouch.PressedLeftButton) CloseDropdown();
    }

    private void OpenDropdown(TextMenu.Item item, OptionSnapshot option) {
        dropdownItem = item;
        dropdownHighlight = Math.Clamp(option.Index, 0, option.Options.Count - 1);
        dropdownFirstVisible = 0;
        EnsureDropdownHighlightVisible(option.Options.Count);
        Audio.Play("event:/ui/main/button_select");
    }

    private void MoveDropdown(int direction, int optionCount) {
        dropdownHighlight = (dropdownHighlight + Math.Sign(direction) + optionCount) % optionCount;
        EnsureDropdownHighlightVisible(optionCount);
        Audio.Play(direction < 0 ? "event:/ui/main/rollover_up" : "event:/ui/main/rollover_down");
    }

    private void EnsureDropdownHighlightVisible(int optionCount) {
        int visibleCount = DropdownVisibleCount(optionCount);
        if (dropdownHighlight < dropdownFirstVisible) dropdownFirstVisible = dropdownHighlight;
        else if (dropdownHighlight >= dropdownFirstVisible + visibleCount)
            dropdownFirstVisible = dropdownHighlight - visibleCount + 1;
        dropdownFirstVisible = Math.Clamp(dropdownFirstVisible, 0,
            Math.Max(0, optionCount - visibleCount));
    }

    private void CommitDropdown(OptionSnapshot option) {
        TextMenu.Item? item = dropdownItem;
        if (item is null) return;
        SetOptionIndex(item, Math.Clamp(dropdownHighlight, 0, option.Options.Count - 1));
        dropdownItem = null;
    }

    private void CloseDropdown(bool playSound = true) {
        if (dropdownItem is null) return;
        dropdownItem = null;
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void RefreshExternalOverlays() {
        externalOverlays.Clear();
        externalMenuOpen = false;
        if (!Visible || Scene is not { } scene) return;
        foreach (Entity entity in scene.Entities) {
            if (entity is TextMenu && !ReferenceEquals(entity, menu) && entity.Visible) {
                externalMenuOpen = true;
                if (entity.Depth >= Depth) entity.Depth = Depth - 1;
            }
            if (!entity.Visible || !entity.TagCheck(Tags.HUD) || entity.Depth >= Depth) continue;
            externalOverlays.Add(entity);
        }
    }

    bool IMaterialAcrylicOverlay.HasOverlaysForAcrylic => externalOverlays.Count > 0;

    void IMaterialAcrylicOverlay.HideOverlaysForAcrylicCapture() {
        hiddenOverlays.Clear();
        foreach (Entity entity in externalOverlays) {
            hiddenOverlays.Add((entity, entity.Visible));
            entity.Visible = false;
        }
    }

    void IMaterialAcrylicOverlay.RestoreOverlaysAfterAcrylicCapture() {
        foreach ((Entity entity, bool visible) in hiddenOverlays) entity.Visible = visible;
        hiddenOverlays.Clear();
    }

    void IMaterialAcrylicOverlay.RenderOverlaysAboveAcrylic() {
        foreach (Entity entity in externalOverlays) {
            if (!entity.Visible) continue;
            try {
                entity.Render();
            } catch (Exception exception) {
                Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialAcrylic");
            }
        }
    }

    private void SelectItem(TextMenu.Item item) {
        if (menu is null || menu.Current == item) return;
        menu.Current?.OnLeave?.Invoke();
        menu.Current = item;
        item.OnEnter?.Invoke();
        item.SelectWiggler?.Start();
    }

    private void EnsureSelectionVisible(ModOptionsLayout layout) {
        if (menu is null || menu.Selection < 0) return;
        float top = 0f;
        foreach (RowEntry row in VisibleRows()) {
            if (row.Item == menu.Current) {
                float height = RowHeight(row, layout.Rows.Width);
                rowScroll.EnsureVisible(top, top + height, layout.Rows.Height, MaxRowScroll(layout));
                return;
            }
            top += RowHeight(row, layout.Rows.Width) + RowGap;
        }
    }

    private void EnsureTabVisible(ModOptionsLayout layout) {
        List<int> visible = FilteredTabIndices();
        int position = visible.IndexOf(selectedTab);
        if (position < 0) return;
        float top = position * (TabHeight + TabGap);
        tabScroll.EnsureVisible(top, top + TabHeight, layout.NavigationItems.Height, MaxTabScroll(layout));
    }

    private void UpdateInteractions(ModOptionsLayout layout) {
        if (externalMenuOpen) {
            // Do not leave hidden setting rows alive as touch targets under the external menu.
            MaterialTouch.Suppress(this, motion, TouchContext);
            return;
        }
        if (textEntry is not null) {
            MaterialTouch.Publish(this, textEntry.InteractionTargets(), TouchContext + ":text-entry");
            motion.Update([]);
            return;
        }
        if (descriptionOverlay is not null) {
            List<MaterialInteractionTarget> descriptionTargets = [
                new MaterialInteractionTarget("mod-options.description.close",
                    layout.DescriptionOverlayClose),
                new MaterialInteractionTarget("mod-options.description.body",
                    layout.DescriptionOverlayBody)
            ];
            MaterialTouch.Publish(this, descriptionTargets, TouchContext + ":description-overlay");
            motion.Update(descriptionTargets);
            return;
        }
        if (subpageStack.Count > 0) {
            if (dropdownItem is not null) {
                MaterialTouch.Publish(this, [], TouchContext);
                motion.Update([]);
                return;
            }
            SubpageEntry entry = subpageStack[^1];
            ModOptionsLayout contentLayout = SubpageContentLayout(layout, out _,
                out List<string>? descriptionLines, out float descriptionHeight,
                out bool descriptionTruncated);
            List<MaterialInteractionTarget> subpageTargets = [];
            AppendTabInteractions(subpageTargets, layout, includePins: false);
            subpageTargets.Add(new MaterialInteractionTarget("mod-options.subpage.back", layout.SubpageBack));
            if (descriptionTruncated && descriptionLines is not null) {
                subpageTargets.Add(new MaterialInteractionTarget(
                    DescriptionDetailsKey(entry.Container),
                    SubpageDescriptionDetailsRect(layout, descriptionLines, descriptionHeight)));
            }
            MaterialRect searchRect = layout.SubpageSearch(HasSubpageVariants(entry));
            subpageTargets.Add(new MaterialInteractionTarget("mod-options.subpage.search", searchRect,
                Focused: searchTarget == SearchTarget.Subpage, TouchKind: "text",
                TouchText: entry.Search.Text, TouchMaxLength: SearchTextLimit,
                TouchTextChanged: value => TouchSearch(SearchTarget.Subpage, value)));
            if (entry.Container is TextMenuExt.OptionSubMenu option && option.Menus.Count > 0) {
                subpageTargets.Add(new MaterialInteractionTarget("mod-options.subpage.variant",
                    layout.SubpageVariant, Enabled: false, Focused: entry.Selection == -1));
                subpageTargets.Add(new MaterialInteractionTarget("mod-options.subpage.variant.left",
                    layout.SubpageVariantArrow(left: true)));
                subpageTargets.Add(new MaterialInteractionTarget("mod-options.subpage.variant.right",
                    layout.SubpageVariantArrow(left: false)));
            }
            AppendRowInteractions(subpageTargets, contentLayout, SelectedSubpageItem(entry),
                includeFavorites: false);
            MaterialTouch.Publish(this, subpageTargets, TouchContext);
            motion.Update(subpageTargets);
            return;
        }
        if (dropdownItem is not null) {
            MaterialTouch.Publish(this, [], TouchContext);
            motion.Update([]);
            return;
        }
        List<MaterialInteractionTarget> targets = [
            new MaterialInteractionTarget("mod-options.search.tabs", layout.TabSearch,
                Focused: searchTarget == SearchTarget.Tabs, TouchKind: "text", TouchText: tabSearch.Text,
                TouchMaxLength: SearchTextLimit, TouchTextChanged: value => TouchSearch(SearchTarget.Tabs, value)),
            new MaterialInteractionTarget("mod-options.search.settings", layout.SettingSearch,
                Focused: searchTarget == SearchTarget.Settings, TouchKind: "text", TouchText: settingSearch.Text,
                TouchMaxLength: SearchTextLimit, TouchTextChanged: value => TouchSearch(SearchTarget.Settings, value))
        ];
        AppendTabInteractions(targets, layout, includePins: true);
        AppendRowInteractions(targets, layout, menu?.Current, includeFavorites: true);
        MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
    }

    private void AppendTabInteractions(List<MaterialInteractionTarget> targets, ModOptionsLayout layout,
        bool includePins) {
        if (tabs.Count == 0) return;
        List<int> visibleTabs = FilteredTabIndices();
        for (int position = 0; position < visibleTabs.Count; position++) {
            int index = visibleTabs[position];
            MaterialRect rect = layout.Tab(position, tabScroll.Offset);
            if (rect.Bottom < layout.NavigationItems.Y || rect.Y > layout.NavigationItems.Bottom) continue;
            targets.Add(new MaterialInteractionTarget($"mod-options.tab.{tabs[index].Id}", rect,
                Focused: index == selectedTab));
            if (includePins && tabs[index].Pinnable) {
                targets.Add(new MaterialInteractionTarget(TabPinKey(tabs[index]), TabPinRect(rect),
                    Focused: IsPinned(tabs[index])));
            }
        }
    }

    private void AppendRowInteractions(List<MaterialInteractionTarget> targets, ModOptionsLayout layout,
        TextMenu.Item? selected, bool includeFavorites) {
        if (menu is null || tabs.Count == 0) return;
        foreach (RowPlacement placement in RowPlacements(layout)) {
            if (placement.Rect.Bottom < layout.Rows.Y || placement.Rect.Y > layout.Rows.Bottom) continue;
            bool hoverable = placement.Item.Hoverable;
            if (hoverable) {
                targets.Add(new MaterialInteractionTarget(ItemKey(placement.Item), placement.Rect,
                    Focused: selected == placement.Item));
            }
            if (TryGetDescriptionDetails(placement, layout.Rows.Width, out _, out MaterialRect detailsRect)) {
                targets.Add(new MaterialInteractionTarget(DescriptionDetailsKey(placement.Item),
                    detailsRect));
            }
            if (!hoverable) continue;
            if (TryGetStringSetting(placement.Item, out StringSettingEntry? stringSetting)) {
                // Only touch input uses the "text" target.
                targets.Add(new MaterialInteractionTarget(ItemKey(placement.Item) + ".text",
                    TextControlRect(PrimaryRect(placement)), TouchKind: "text",
                    TouchText: stringSetting!.Value(),
                    TouchMaxLength: stringSetting.MaxLength,
                    TouchTextChanged: value => {
                        ArmStringSettingExit(stringSetting);
                        if (CommitStringSetting(stringSetting, value))
                            NotifyStringEditorExit(stringSetting, true);
                    }));
            }
            if (TryGetOption(placement.Item, out OptionSnapshot touchOption)
                && touchOption.Kind == OptionKind.Range) {
                // Only real ranges get a slider gesture; an enum is also a TextMenu.Slider
                // in Everest, but it is rendered as a dropdown.
                targets.Add(new MaterialInteractionTarget(ItemKey(placement.Item) + ".touch-slider",
                    SliderControlRect(PrimaryRect(placement)), TouchKind: "slider"));
            }
            if (includeFavorites && CanFavorite(placement.Item)) {
                targets.Add(new MaterialInteractionTarget(FavoriteKey(placement.Item),
                    FavoriteRect(PrimaryRect(placement)), Focused: IsFavorite(placement.Item)));
            }
        }
    }
}
