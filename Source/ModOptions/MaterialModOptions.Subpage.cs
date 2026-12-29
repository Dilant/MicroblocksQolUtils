using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private MaterialScrollController ActiveRowScroll =>
        subpageStack.Count > 0 ? subpageStack[^1].Scroll : rowScroll;

    private List<RowEntry> ActiveRows() =>
        subpageStack.Count > 0 ? SubpageRows(subpageStack[^1]) : VisibleRows();

    private static List<RowEntry> SubpageRows(SubpageEntry entry) {
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        List<RowEntry> rows = ContainerRows(items, _ => items);
        if (string.IsNullOrWhiteSpace(entry.Search.Text)) return rows;
        return rows.Where(row => SubpageItemMatches(entry, row.Item)).ToList();
    }

    private static List<TextMenu.Item> ContainerItems(TextMenu.Item container) => container switch {
        TextMenuExt.SubMenu submenu => submenu.Items,
        TextMenuExt.OptionSubMenu optionSubMenu => optionSubMenu.CurrentMenu ?? [],
        _ => []
    };

    private static bool IsSubpageSelectable(TextMenu.Item item) => item.Visible && item.Hoverable;

    private static bool IsSubpageEntrySelectable(SubpageEntry entry, TextMenu.Item item) =>
        IsSubpageSelectable(item) && SubpageItemMatches(entry, item);

    private static bool HasSubpageVariants(SubpageEntry entry) =>
        entry.Container is TextMenuExt.OptionSubMenu optionSubMenu && optionSubMenu.Menus.Count > 0;

    private static TextMenu.Item? SelectedSubpageItem(SubpageEntry entry) {
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        return entry.Selection >= 0 && entry.Selection < items.Count
            ? items[entry.Selection]
            : null;
    }

    private static void SyncContainerSelection(SubpageEntry entry) {
        if (entry.Container is TextMenuExt.SubMenu submenu) submenu.Selection = entry.Selection;
        else if (entry.Container is TextMenuExt.OptionSubMenu optionSubMenu)
            optionSubMenu.Selection = entry.Selection;
    }

    private static void CollectCompositeItems(TextMenu.Item item, List<TextMenu.Item> result) {
        if (!IsCompositeMenu(item)) return;
        result.Add(item);
        if (item is TextMenuExt.SubMenu submenu) {
            foreach (TextMenu.Item child in submenu.Items) CollectCompositeItems(child, result);
        } else if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            foreach (Tuple<string, List<TextMenu.Item>> menu in optionSubMenu.Menus)
                foreach (TextMenu.Item child in menu.Item2) CollectCompositeItems(child, result);
        }
    }

    private static void ResetCompositeState(TextMenu.Item root) {
        List<TextMenu.Item> composites = [];
        CollectCompositeItems(root, composites);
        foreach (TextMenu.Item item in composites) {
            SetExpandedComposite(item, false);
            if (item is TextMenuExt.SubMenu submenu) submenu.ItemsVisible = false;
        }
    }

    private static void SuppressCompositeFocus(TextMenu.Item root) {
        List<TextMenu.Item> composites = [];
        CollectCompositeItems(root, composites);
        foreach (TextMenu.Item item in composites) SetExpandedComposite(item, false);
    }

    private static void StopCompositeTextInput(TextMenu.Item item) {
        if (item is TextMenuExt.TextBox { Typing: true } textBox) textBox.StopTyping();
        if (item is TextMenuExt.SubMenu submenu) {
            foreach (TextMenu.Item child in submenu.Items) StopCompositeTextInput(child);
        } else if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            foreach (Tuple<string, List<TextMenu.Item>> menu in optionSubMenu.Menus)
                foreach (TextMenu.Item child in menu.Item2) StopCompositeTextInput(child);
        }
    }

    private static int FindSelectableIndex(List<TextMenu.Item> items, int start,
        Func<TextMenu.Item, bool>? selectable = null) {
        if (items.Count == 0) return -1;
        selectable ??= IsSubpageSelectable;
        start = Math.Clamp(start, 0, items.Count - 1);
        for (int index = start; index < items.Count; index++) {
            if (selectable(items[index])) return index;
        }
        for (int index = 0; index < start; index++) {
            if (selectable(items[index])) return index;
        }
        return -1;
    }

    private static List<int> SubpageSelectionEntries(SubpageEntry entry) {
        List<int> entries = [];
        if (entry.Container is TextMenuExt.OptionSubMenu) entries.Add(-1);
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        for (int index = 0; index < items.Count; index++) {
            if (IsSubpageEntrySelectable(entry, items[index])) entries.Add(index);
        }
        return entries;
    }

    private static bool SubpageCanMove(SubpageEntry entry, int direction) {
        if (SubMenuEntersOnSelect(entry.Container)) return true;
        List<int> entries = SubpageSelectionEntries(entry);
        if (entries.Count == 0) return false;
        int position = entries.IndexOf(entry.Selection);
        if (position < 0) return true;
        if (entries.Count > 2) return true;
        int next = position + Math.Sign(direction);
        return next >= 0 && next < entries.Count;
    }

    private void OpenSubpage(TextMenu.Item item) {
        if (menu is null || item.Disabled || !IsCompositeMenu(item)) return;
        if (subpageStack.Count > 0 && ReferenceEquals(subpageStack[^1].Container, item)) return;
        CloseDropdown(playSound: false);
        ClearSubpageSearchFocus();
        ConsumeMenuButton(Input.Pause);
        if (item is TextMenuExt.SubMenu && IsExpandedComposite(item)) {
            AdoptExpandedSubpage(item);
            return;
        }
        ResetCompositeState(item);
        int initialSelection;
        if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            optionSubMenu.Selection = -1;
            initialSelection = -1;
        } else {
            initialSelection = FindSelectableIndex(ContainerItems(item), 0);
        }
        SubpageEntry entry = new(item) { Selection = initialSelection };
        SyncContainerSelection(entry);
        subpageStack.Add(entry);
        menu.Focused = false;
        if (item is TextMenuExt.SubMenu) Audio.Play("event:/ui/main/button_select");
        if (SelectedSubpageItem(entry) is { } selected) selected.OnEnter?.Invoke();
        item.OnPressed?.Invoke();
        AutoOpenExpandedSelection(entry);
    }

    private void AdoptExpandedSubpage(TextMenu.Item item) {
        if (menu is null || item.Disabled || !IsCompositeMenu(item)) return;
        if (subpageStack.Count > 0 && ReferenceEquals(subpageStack[^1].Container, item)) return;
        CloseDropdown(playSound: false);
        ClearSubpageSearchFocus();
        ConsumeMenuButton(Input.Pause);
        List<TextMenu.Item> items = ContainerItems(item);
        int initialSelection = -1;
        bool callEnter = true;
        if (item is TextMenuExt.SubMenu submenu) {
            if (submenu.Selection >= 0 && submenu.Selection < items.Count
                && IsSubpageSelectable(items[submenu.Selection])) {
                initialSelection = submenu.Selection;
                callEnter = false;
            } else {
                initialSelection = FindSelectableIndex(items, 0);
            }
        } else if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            if (optionSubMenu.Selection >= 0 && optionSubMenu.CurrentMenu is { } currentItems
                && optionSubMenu.Selection < currentItems.Count)
                currentItems[optionSubMenu.Selection].OnLeave?.Invoke();
            optionSubMenu.Selection = -1;
        }
        ResetCompositeState(item);
        SubpageEntry entry = new(item) { Selection = initialSelection };
        SyncContainerSelection(entry);
        subpageStack.Add(entry);
        menu.Focused = false;
        if (callEnter && SelectedSubpageItem(entry) is { } selected) selected.OnEnter?.Invoke();
        AutoOpenExpandedSelection(entry);
    }

    private void FinishSubpageOpenFrame() {
        if (menu is null) return;
        menu.Focused = false;
        UpdateSubpageMenu();
        ConsumeSubpageInput();
    }

    private void PopSubpage(bool playSound = true) {
        if (subpageStack.Count == 0) return;
        CloseDropdown(playSound: false);
        ClearSubpageSearchFocus();
        CancelSliderDrag();
        SubpageEntry entry = subpageStack[^1];
        LeaveSubpageEntry(entry);
        subpageStack.RemoveAt(subpageStack.Count - 1);
        ResetKeyboardSlider();
        if (menu is not null) menu.Focused = subpageStack.Count == 0 && searchTarget == SearchTarget.None;
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void CloseSubpage(bool playSound = true) {
        if (subpageStack.Count == 0) return;
        CloseDropdown(playSound: false);
        ClearSubpageSearchFocus();
        for (int index = subpageStack.Count - 1; index >= 0; index--)
            LeaveSubpageEntry(subpageStack[index]);
        subpageStack.Clear();
        ResetKeyboardSlider();
        draggedSlider = null;
        if (menu is not null) menu.Focused = searchTarget == SearchTarget.None;
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void ClearSubpageSearchFocus() {
        if (searchTarget == SearchTarget.Subpage) SetSearchTarget(SearchTarget.None);
    }

    private static void LeaveSubpageEntry(SubpageEntry entry) {
        StopCompositeTextInput(entry.Container);
        if (SelectedSubpageItem(entry) is { } selected) selected.OnLeave?.Invoke();
        ResetCompositeState(entry.Container);
        entry.Scroll.Reset();
    }

    private void SelectSubpageItem(SubpageEntry entry, int selection) {
        if (entry.Selection == selection) return;
        TextMenu.Item? previous = SelectedSubpageItem(entry);
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        TextMenu.Item? target = selection >= 0 && selection < items.Count ? items[selection] : null;
        previous?.OnLeave?.Invoke();
        entry.Selection = selection;
        SyncContainerSelection(entry);
        ResetKeyboardSlider();
        if (target is not null) {
            target.OnEnter?.Invoke();
            target.SelectWiggler?.Start();
            AutoOpenExpandedSelection(entry);
        } else if (entry.Container is TextMenuExt.OptionSubMenu optionSubMenu) {
            optionSubMenu.SelectWiggler?.Start();
        }
    }

    private void AutoOpenExpandedSelection(SubpageEntry entry) {
        if (SelectedSubpageItem(entry) is TextMenuExt.SubMenu submenu
            && IsExpandedComposite(submenu)) {
            OpenSubpage(submenu);
        }
    }

    private void NormalizeSubpageSelection(SubpageEntry entry) {
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        if (entry.Selection < 0) {
            if (entry.Container is TextMenuExt.OptionSubMenu) {
                entry.Selection = -1;
                SyncContainerSelection(entry);
                return;
            }
            int first = FindSelectableIndex(items, 0, item => IsSubpageEntrySelectable(entry, item));
            if (first >= 0) SelectSubpageItem(entry, first);
            return;
        }
        if (entry.Selection < items.Count && IsSubpageEntrySelectable(entry, items[entry.Selection]))
            return;
        int replacement = FindSelectableIndex(items, entry.Selection + 1,
            item => IsSubpageEntrySelectable(entry, item));
        SelectSubpageItem(entry, replacement);
    }

    private bool MoveSubpageSelection(SubpageEntry entry, int direction) {
        List<int> entries = SubpageSelectionEntries(entry);
        bool enterOnSelect = SubMenuEntersOnSelect(entry.Container);
        if (entries.Count == 0) return enterOnSelect && ExitEnterOnSelect(direction);
        int position = entries.IndexOf(entry.Selection);
        if (position < 0) position = 0;
        if (enterOnSelect && (direction < 0 ? position == 0 : position == entries.Count - 1))
            return ExitEnterOnSelect(direction);
        int next = position + Math.Sign(direction);
        if (entries.Count > 2) next = (next % entries.Count + entries.Count) % entries.Count;
        else next = Math.Clamp(next, 0, entries.Count - 1);
        if (next == position) return false;
        int selection = entries[next];
        if (entry.Selection == selection) return false;
        SelectSubpageItem(entry, selection);
        Audio.Play(direction > 0 ? "event:/ui/main/rollover_down" : "event:/ui/main/rollover_up");
        return true;
    }

    private bool ExitEnterOnSelect(int direction) {
        bool repeat = Input.MenuUp.Repeating || Input.MenuDown.Repeating;
        PopSubpage(playSound: !repeat);
        if (subpageStack.Count > 0) return MoveSubpageSelection(subpageStack[^1], direction);
        if (menu is null) return false;
        menu.MoveSelection(direction, wiggle: true);
        EnsureSelectionVisible(ModOptionsLayout.Create(1f - Ease.CubeOut(ease)));
        return true;
    }

    private void ChangeSubpageOptionVariant(SubpageEntry entry, int direction) {
        if (entry.Container is not TextMenuExt.OptionSubMenu optionSubMenu) return;
        int previousSelection = entry.Selection;
        int previousMenuIndex = optionSubMenu.MenuIndex;
        ChangeOptionSubMenu(optionSubMenu, direction);
        if (optionSubMenu.MenuIndex == previousMenuIndex) return;
        entry.Scroll.Reset();
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        entry.Selection = previousSelection >= 0 && optionSubMenu.Selection >= 0
            && optionSubMenu.Selection < items.Count
            ? optionSubMenu.Selection
            : -1;
        SyncContainerSelection(entry);
        optionSubMenu.OnPressed?.Invoke();
        AutoOpenExpandedSelection(entry);
    }

    private static void ChangeOptionSubMenu(TextMenuExt.OptionSubMenu optionSubMenu, int direction) {
        if (direction < 0) {
            if (optionSubMenu.MenuIndex <= 0) return;
            Audio.Play("event:/ui/main/button_toggle_off");
            optionSubMenu.MenuIndex--;
        } else {
            if (optionSubMenu.MenuIndex >= optionSubMenu.Menus.Count - 1) return;
            Audio.Play("event:/ui/main/button_toggle_on");
            optionSubMenu.MenuIndex++;
        }
        optionSubMenuLastDirField?.SetValue(optionSubMenu, direction < 0 ? -1 : 1);
        optionSubMenu.ValueWiggler?.Start();
        if (optionSubMenu.Selection >= 0) optionSubMenu.FirstSelection();
        optionSubMenu.OnValueChange?.Invoke(optionSubMenu.MenuIndex);
    }

    private List<SubpageFrameSnapshot>? CaptureSubpageFrames() {
        if (subpageStack.Count == 0 || tabs.Count == 0) return null;
        if (selectedTab < 0 || selectedTab >= tabs.Count) return null;
        List<SubpageFrameSnapshot> frames = [];
        IReadOnlyList<TextMenu.Item> parentItems = tabs[selectedTab].Items;
        foreach (SubpageEntry entry in subpageStack) {
            int containerIndex = IndexOf(parentItems, entry.Container);
            if (containerIndex < 0) return null;
            int? optionMenuIndex = entry.Container is TextMenuExt.OptionSubMenu optionSubMenu
                ? optionSubMenu.MenuIndex
                : null;
            string? containerLabel = TryGetLabel(entry.Container, out string containerLabelText)
                ? containerLabelText
                : null;
            frames.Add(new SubpageFrameSnapshot(
                containerIndex,
                containerLabel,
                optionMenuIndex,
                entry.Selection,
                entry.Scroll.Offset,
                entry.Search.Text));
            parentItems = ContainerItems(entry.Container);
        }
        return frames;
    }

    private void RestoreSubpageFrames(List<SubpageFrameSnapshot> frames) {
        if (frames.Count == 0 || tabs.Count == 0) return;
        int tabIndex = Math.Clamp(selectedTab, 0, tabs.Count - 1);
        List<TextMenu.Item> parentItems = tabs[tabIndex].Items;
        foreach (SubpageFrameSnapshot frame in frames) {
            TextMenu.Item? container = ResolveSubpageContainer(parentItems, frame);
            if (container is null) {
                CloseSubpage(playSound: false);
                return;
            }
            if (container is TextMenuExt.OptionSubMenu optionSubMenu
                && frame.OptionMenuIndex is int optionMenuIndex
                && optionMenuIndex >= 0 && optionMenuIndex < optionSubMenu.Menus.Count
                && optionSubMenu.MenuIndex != optionMenuIndex) {
                optionSubMenu.MenuIndex = optionMenuIndex;
                optionSubMenu.OnValueChange?.Invoke(optionMenuIndex);
                optionSubMenu.OnPressed?.Invoke();
            }
            List<TextMenu.Item> items = ContainerItems(container);
            SubpageEntry entry = new(container);
            if (frame.SearchText.Length > 0) entry.Search.SetText(frame.SearchText);
            entry.Selection = ValidateRestoredSelection(entry, items, frame.Selection);
            SyncContainerSelection(entry);
            ResetCompositeState(container);
            entry.Scroll.Restore(frame.ScrollOffset);
            subpageStack.Add(entry);
            parentItems = items;
        }
        if (menu is not null) menu.Focused = false;
        foreach (SubpageEntry entry in subpageStack) {
            if (SelectedSubpageItem(entry) is { } selected) selected.OnEnter?.Invoke();
        }
    }

    private static TextMenu.Item? ResolveSubpageContainer(IReadOnlyList<TextMenu.Item> parentItems,
        SubpageFrameSnapshot frame) {
        if (frame.ContainerIndex >= 0 && frame.ContainerIndex < parentItems.Count) {
            TextMenu.Item candidate = parentItems[frame.ContainerIndex];
            if (IsCompositeMenu(candidate)
                && (frame.ContainerLabel is null
                    || (TryGetLabel(candidate, out string label)
                        && string.Equals(label, frame.ContainerLabel, StringComparison.Ordinal))))
                return candidate;
        }
        if (frame.ContainerLabel is null) return null;
        int nearestIndex = -1;
        int bestDistance = int.MaxValue;
        for (int position = 0; position < parentItems.Count; position++) {
            TextMenu.Item candidate = parentItems[position];
            if (!IsCompositeMenu(candidate)) continue;
            if (!TryGetLabel(candidate, out string label)
                || !string.Equals(label, frame.ContainerLabel, StringComparison.Ordinal)) continue;
            int distance = Math.Abs(position - frame.ContainerIndex);
            if (distance < bestDistance
                || (distance == bestDistance && position > nearestIndex)) {
                bestDistance = distance;
                nearestIndex = position;
            }
        }
        return nearestIndex >= 0 ? parentItems[nearestIndex] : null;
    }

    private static int ValidateRestoredSelection(SubpageEntry entry, List<TextMenu.Item> items,
        int selection) {
        if (selection < 0 && entry.Container is TextMenuExt.OptionSubMenu) return -1;
        bool Selectable(TextMenu.Item item) =>
            IsSubpageSelectable(item) && SubpageItemMatches(entry, item);
        if (selection >= 0 && selection < items.Count && Selectable(items[selection]))
            return selection;
        return FindSelectableIndex(items, selection >= 0 ? selection + 1 : 0, Selectable);
    }

    private void SelectSubpageItemByItem(SubpageEntry entry, TextMenu.Item item) {
        List<TextMenu.Item> items = ContainerItems(entry.Container);
        int index = IndexOf(items, item);
        if (index >= 0 && IsSubpageEntrySelectable(entry, items[index]))
            SelectSubpageItem(entry, index);
    }

    private void UpdateSubpageMenu() {
        if (menu is null) return;
        menu.Focused = false;
        foreach (SubpageEntry entry in subpageStack) SuppressCompositeFocus(entry.Container);
        menu.Update();
    }

    private void EnsureSubpageSelectionVisible(ModOptionsLayout layout, SubpageEntry entry) {
        if (SelectedSubpageItem(entry) is not { } selected) return;
        float top = 0f;
        foreach (RowEntry row in SubpageRows(entry)) {
            float height = RowHeight(row, layout.Rows.Width);
            if (row.Item == selected) {
                entry.Scroll.EnsureVisible(top, top + height, layout.Rows.Height,
                    MaxRowScroll(layout));
                return;
            }
            top += height + RowGap;
        }
    }

    private IReadOnlyList<TextMenu.Item>? SubpageParentItems(int index) {
        if (index < 0 || index >= subpageStack.Count) return null;
        SubpageEntry entry = subpageStack[index];
        if (index == 0) {
            if (tabs.Count == 0 || selectedTab < 0 || selectedTab >= tabs.Count) return null;
            return SourceTabFor(entry.Container, tabs[selectedTab]).Items;
        }
        return ContainerItems(subpageStack[index - 1].Container);
    }

    private TextMenuExt.SubHeaderExt? SubpageEntryDescription(int index) {
        if (SubpageParentItems(index) is not { } parentItems) return null;
        return SelectDescription(parentItems, subpageStack[index].Container);
    }

    private string SubpagePathLabel() {
        List<string> labels = [];
        foreach (SubpageEntry entry in subpageStack) {
            string label = TryGetLabel(entry.Container, out string itemLabel)
                ? itemLabel
                : UiText.Get("microblocks_qol_modoptions_details", "详细设置");
            if (!string.IsNullOrWhiteSpace(label)) labels.Add(label);
        }
        if (labels.Count == 0 && tabs.Count > 0 && selectedTab >= 0 && selectedTab < tabs.Count)
            return tabs[selectedTab].Title;
        return string.Join(" › ", labels);
    }

    private string SubpageTouchKey() {
        if (subpageStack.Count == 0) return "";
        return string.Join(".", subpageStack.Select(entry => {
            string state = entry.Container is TextMenuExt.OptionSubMenu optionSubMenu
                ? $"m{optionSubMenu.MenuIndex}"
                : $"s{entry.Selection}";
            return $"{IdentityHash(entry.Container)}:{state}:q{entry.Search.Text}";
        }));
    }

    private static bool SubpageCancelPressed() =>
        Input.MenuCancel.Pressed
        || Input.ESC.Pressed
        || MInput.Keyboard.Pressed(Keys.Escape)
        || Input.Pause.Pressed;

    private static bool SubpageTextCancelPressed() =>
        Input.ESC.Pressed
        || MInput.Keyboard.Pressed(Keys.Escape)
        || (Input.MenuCancel.Pressed && !MInput.Keyboard.Check(Keys.Back));

    private static void ConsumeSubpageInput() {
        ConsumeMenuButton(Input.MenuLeft);
        ConsumeMenuButton(Input.MenuRight);
        ConsumeMenuButton(Input.MenuUp);
        ConsumeMenuButton(Input.MenuDown);
        ConsumeMenuButton(Input.MenuConfirm);
        ConsumeMenuButton(Input.MenuCancel);
        ConsumeMenuButton(Input.MenuJournal);
        ConsumeMenuButton(Input.ESC);
        ConsumeMenuButton(Input.Pause);
    }

    private static void ConsumeMenuButton(VirtualButton button) {
        if (button is null) return;
        button.ConsumePress();
        button.ConsumeBuffer();
    }

    private static string IdentityHash(object? value) =>
        value is null ? "" : RuntimeHelpers.GetHashCode(value).ToString();
}
