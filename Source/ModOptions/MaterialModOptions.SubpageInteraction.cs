using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private void UpdateSubpage(ModOptionsLayout layout) {
        if (menu is null || subpageStack.Count == 0) return;
        SubpageEntry entry = subpageStack[^1];
        if (!IsCompositeMenu(entry.Container)) {
            CloseSubpage(playSound: false);
            return;
        }
        NormalizeSubpageSelection(entry);
        if (subpageStack.Count == 0) return;
        if (!ReferenceEquals(subpageStack[^1], entry)) {
            UpdateSubpageMenu();
            ConsumeSubpageInput();
            return;
        }
        ModOptionsLayout contentLayout = SubpageContentLayout(layout, out var description,
            out var descriptionLines, out float descriptionHeight, out bool descriptionTruncated);
        MaterialRect? descriptionDetails = descriptionTruncated && descriptionLines is not null
            ? SubpageDescriptionDetailsRect(layout, descriptionLines, descriptionHeight)
            : null;
        if (dropdownItem is not null) {
            CancelSliderDrag();
            UpdateDropdown(contentLayout);
            UpdateSubpageMenu();
            ConsumeSubpageInput();
            return;
        }
        if (UpdateSubpageSearchInput(contentLayout)) {
            if (subpageStack.Count == 0) {
                ConsumeSubpageInput();
                return;
            }
            if (!ReferenceEquals(subpageStack[^1], entry)) {
                UpdateSubpageMenu();
                ConsumeSubpageInput();
                return;
            }
            EnsureSubpageSelectionVisible(contentLayout, entry);
            UpdateSubpageMenu();
            ConsumeSubpageInput();
            return;
        }
        TextMenu.Item? current = SelectedSubpageItem(entry);
        bool typing = current is TextMenuExt.TextBox { Typing: true };
        if (!typing) UpdateSubpageKeyboard(contentLayout, entry, description, descriptionDetails);
        if (subpageStack.Count == 0) {
            ConsumeSubpageInput();
            return;
        }
        if (!ReferenceEquals(subpageStack[^1], entry)) {
            UpdateSubpageMenu();
            ConsumeSubpageInput();
            return;
        }
        UpdateSubpageMouse(contentLayout, entry, description, descriptionDetails);
        if (subpageStack.Count == 0) {
            ConsumeSubpageInput();
            return;
        }
        if (!ReferenceEquals(subpageStack[^1], entry)) {
            UpdateSubpageMenu();
            ConsumeSubpageInput();
            return;
        }
        UpdateSubpageMenu();
        if (subpageStack.Count == 0) {
            ConsumeSubpageInput();
            return;
        }
        entry = subpageStack[^1];
        current = SelectedSubpageItem(entry);
        if (typing && SubpageTextCancelPressed()
            && current is TextMenuExt.TextBox { Typing: true } textBox) {
            textBox.StopTyping();
        }
        NormalizeSubpageSelection(entry);
        EnsureSubpageSelectionVisible(contentLayout, entry);
        ConsumeSubpageInput();
    }

    private bool UpdateSubpageSearchInput(ModOptionsLayout layout) {
        if (subpageStack.Count == 0) return false;
        SubpageEntry entry = subpageStack[^1];
        MaterialRect rect = layout.SubpageSearch(HasSubpageVariants(entry));
        Vector2 mouse = MaterialTouch.Position;
        if (MaterialTouch.PressedLeftButton && rect.Contains(mouse)) {
            StopCompositeTextInput(entry.Container);
            FocusSearch(SearchTarget.Subpage, rect, mouse);
            return true;
        }
        if (searchTarget != SearchTarget.Subpage) {
            if (MInput.Keyboard.Check(Keys.LeftControl, Keys.RightControl)
                && MInput.Keyboard.Pressed(Keys.F)) {
                StopCompositeTextInput(entry.Container);
                SetSearchTarget(SearchTarget.Subpage);
                return true;
            }
            return false;
        }
        if (Input.MenuCancel.Pressed || MaterialTextInputFocus.Pressed(Keys.Escape)) {
            SetSearchTarget(SearchTarget.None);
            return true;
        }
        if (MaterialTextInputFocus.Pressed(Keys.Enter)) {
            SetSearchTarget(SearchTarget.None);
            return true;
        }
        if (MaterialTouch.PressedLeftButton && !rect.Contains(mouse)) {
            SetSearchTarget(SearchTarget.None);
            return false;
        }
        TextEditBuffer buffer = entry.Search;
        if (TextEditShortcuts.Handle(buffer)) {
            imeText = "";
            SearchChanged();
            return true;
        }
        UpdateSearchCaret(buffer);
        return true;
    }

    private void UpdateSubpageKeyboard(ModOptionsLayout layout, SubpageEntry entry,
        TextMenuExt.SubHeaderExt? description, MaterialRect? descriptionDetails) {
        bool confirm = RowConfirmPressed();
        if (!confirm && SubpageCancelPressed()) {
            PopSubpage();
            return;
        }
        if (Input.MenuDown.Pressed) {
            if (!Input.MenuDown.Repeating || SubpageCanMove(entry, 1))
                MoveSubpageSelection(entry, 1);
        } else if (Input.MenuUp.Pressed) {
            if (!Input.MenuUp.Repeating || SubpageCanMove(entry, -1))
                MoveSubpageSelection(entry, -1);
        }
        if (subpageStack.Count == 0 || !ReferenceEquals(subpageStack[^1], entry)) return;

        TextMenu.Item? current = SelectedSubpageItem(entry);
        if (entry.Selection == -1 && entry.Container is TextMenuExt.OptionSubMenu optionSubMenu) {
            if (Input.MenuLeft.Pressed) ChangeSubpageOptionVariant(entry, -1);
            if (Input.MenuRight.Pressed) ChangeSubpageOptionVariant(entry, 1);
            if (confirm) {
                MoveSubpageSelection(entry, 1);
                optionSubMenu.OnPressed?.Invoke();
            }
            bool handled = HandleRowSecondaryAction(optionSubMenu, layout);
            if (!handled && Input.MenuJournal.Pressed && description is { } parentDescription
                && descriptionDetails is not null) {
                OpenDescriptionOverlay(optionSubMenu, parentDescription);
            }
            return;
        }
        if (current is null) return;
        HandleRowLeftRightKeyboard(current);
        if (subpageStack.Count == 0 || !ReferenceEquals(subpageStack[^1], entry)) return;
        if (confirm) ActivateRowKeyboard(current, RowGamepadConfirm());
        HandleRowSecondaryAction(current, layout);
    }

    private void UpdateSubpageMouse(ModOptionsLayout layout, SubpageEntry entry,
        TextMenuExt.SubHeaderExt? description, MaterialRect? descriptionDetails) {
        Vector2 mouse = MaterialTouch.Position;
        if (draggedSlider is not null) {
            UpdateSliderDrag(layout, mouse);
            return;
        }
        if (SelectedSubpageItem(entry) is TextMenuExt.TextBox { Typing: true } textBox) {
            if (!MaterialTouch.PressedLeftButton) return;
            textBox.StopTyping();
        }
        if (MaterialTouch.WheelDelta != 0 && layout.Rows.Contains(mouse)) {
            entry.Scroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * 220f, MaxRowScroll(layout));
            return;
        }
        if (!MaterialTouch.WasMoved && !MaterialTouch.PressedLeftButton) return;
        if (skipClickAfterInlineExit) {
            if (RowAt(mouse, layout) is { } hovered)
                SelectSubpageItemByItem(entry, hovered.Item);
            return;
        }
        if (MaterialTouch.PressedLeftButton) {
            if (description is { } parentDescription && descriptionDetails is { } parentDetails
                && parentDetails.Contains(mouse)) {
                OpenDescriptionOverlay(entry.Container, parentDescription);
                motion.Pulse(DescriptionDetailsKey(entry.Container), mouse);
                return;
            }
            if (layout.SubpageBack.Contains(mouse)) {
                PopSubpage();
                return;
            }
            if (entry.Container is TextMenuExt.OptionSubMenu option && option.Menus.Count > 0) {
                if (layout.SubpageVariantArrow(left: true).Contains(mouse)) {
                    ChangeSubpageOptionVariant(entry, -1);
                    return;
                }
                if (layout.SubpageVariantArrow(left: false).Contains(mouse)) {
                    ChangeSubpageOptionVariant(entry, 1);
                    return;
                }
                if (layout.SubpageVariant.Contains(mouse)) {
                    if (entry.Selection != -1) SelectSubpageItem(entry, -1);
                    return;
                }
            }
            int tabIndex = TabIndexAt(mouse, layout);
            if (tabIndex >= 0) {
                MaterialRect tabRect = layout.Tab(FilteredTabIndices().IndexOf(tabIndex),
                    tabScroll.Offset);
                if (tabs[tabIndex].Pinnable && TabPinRect(tabRect).Contains(mouse)) return;
                if (tabIndex == selectedTab) CloseSubpage();
                else SelectTab(tabIndex);
                return;
            }
        }
        RowPlacement? placement = RowAt(mouse, layout);
        if (placement is null) return;
        if (!placement.Value.Item.Hoverable) {
            TryOpenDescriptionDetails(placement.Value, mouse);
            return;
        }
        SelectSubpageItemByItem(entry, placement.Value.Item);
        if (!ReferenceEquals(subpageStack[^1], entry)) return;
        if (!MaterialTouch.PressedLeftButton) return;
        ActivateRowMouse(placement.Value.Item, placement.Value, mouse, handleFavorite: false);
    }
}
