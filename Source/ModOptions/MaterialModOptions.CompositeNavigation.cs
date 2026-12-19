using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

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

    private static void StopCompositeTextInput(TextMenu.Item item) {
        if (item is TextMenuExt.TextBox { Typing: true } textBox) textBox.StopTyping();
        if (item is TextMenuExt.SubMenu submenu) {
            foreach (TextMenu.Item child in submenu.Items) StopCompositeTextInput(child);
        } else if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            foreach (Tuple<string, List<TextMenu.Item>> menu in optionSubMenu.Menus)
                foreach (TextMenu.Item child in menu.Item2) StopCompositeTextInput(child);
        }
    }

    private static bool IsPopupCompositeOpen(TextMenu.Item root) {
        TextMenu.Item container = root;
        while (true) {
            if (IsExpandedComposite(container)) return true;
            if (CompositeCurrent(container) is not { } current
                || !IsCompositeMenu(current)
                || !IsCompositeOpen(current)) return false;
            container = current;
        }
    }

    private static List<TextMenu.Item> CompositeFocusPath(TextMenu.Item root) {
        List<TextMenu.Item> path = [root];
        TextMenu.Item container = root;
        while (CompositeCurrent(container) is { } current
               && IsCompositeMenu(current)
               && IsCompositeOpen(current)) {
            path.Add(current);
            container = current;
        }
        return path;
    }

    private static TextMenu.Item ActiveComposite(TextMenu.Item root) => CompositeFocusPath(root)[^1];

    private static bool IsCompositeOpen(TextMenu.Item container) {
        if (IsExpandedComposite(container)) return true;
        if (container is TextMenuExt.SubMenu { ItemsVisible: false }) return false;
        return CompositeCurrent(container) is { } current
            && IsCompositeMenu(current)
            && IsCompositeOpen(current);
    }

    private static TextMenu.Item? CompositeCurrent(TextMenu.Item container) => container switch {
        TextMenuExt.SubMenu submenu => submenu.Current,
        TextMenuExt.OptionSubMenu optionSubMenu when optionSubMenu.CurrentMenu is not null
            => optionSubMenu.Current,
        _ => null
    };

    private static bool IsCompositeTyping(TextMenu.Item container) =>
        CompositeCurrent(container) is TextMenuExt.TextBox { Typing: true };

    private static bool CompositeConfirmPressed() =>
        Input.MenuConfirm.Pressed
        || MInput.Keyboard.Pressed(Keys.Enter)
        || MInput.Keyboard.Pressed(Keys.Space);

    private static bool CompositeCancelPressed() =>
        Input.MenuCancel.Pressed
        || Input.ESC.Pressed
        || MInput.Keyboard.Pressed(Keys.Escape)
        || Input.Pause.Pressed;

    private static bool CompositeTextCancelPressed() =>
        Input.ESC.Pressed
        || MInput.Keyboard.Pressed(Keys.Escape)
        || (Input.MenuCancel.Pressed && !MInput.Keyboard.Check(Keys.Back));

    private static void ConsumeCompositePopupInput() {
        ConsumeCompositeButton(Input.MenuLeft);
        ConsumeCompositeButton(Input.MenuRight);
        ConsumeCompositeButton(Input.MenuUp);
        ConsumeCompositeButton(Input.MenuDown);
        ConsumeCompositeButton(Input.MenuConfirm);
        ConsumeCompositeButton(Input.MenuCancel);
        ConsumeCompositeButton(Input.MenuJournal);
        ConsumeCompositeButton(Input.ESC);
        ConsumeCompositeButton(Input.Pause);
    }

    private static void ConsumeCompositeButton(VirtualButton button) {
        if (button is null) return;
        button.ConsumePress();
        button.ConsumeBuffer();
    }

    private static bool ShouldMoveComposite(TextMenu.Item container, int direction, bool repeating) {
        if (!repeating) return true;
        if (container is TextMenuExt.SubMenu submenu) {
            if (SubMenuEntersOnSelect(submenu)) return true;
            return direction > 0
                ? submenu.Selection != submenu.LastPossibleSelection
                : submenu.Selection != submenu.FirstPossibleSelection;
        }
        if (container is TextMenuExt.OptionSubMenu optionSubMenu) {
            List<int> entries = OptionSubMenuEntries(optionSubMenu);
            if (entries.Count == 0) return false;
            return direction > 0
                ? optionSubMenu.Selection != entries[^1]
                : optionSubMenu.Selection != entries[0];
        }
        return false;
    }

    private static bool SubMenuEntersOnSelect(TextMenuExt.SubMenu submenu) =>
        submenuEnterOnSelectField?.GetValue(submenu) is true;

    private static List<int> OptionSubMenuEntries(TextMenuExt.OptionSubMenu optionSubMenu) {
        List<int> entries = [];
        if (optionSubMenu.Hoverable) entries.Add(-1);
        if (optionSubMenu.CurrentMenu is { } items) {
            for (int index = 0; index < items.Count; index++) {
                if (items[index].Hoverable) entries.Add(index);
            }
        }
        return entries;
    }

    private static void MoveCompositeSelection(TextMenu.Item container, int direction) {
        if (container is TextMenuExt.SubMenu submenu) {
            if (!submenu.Items.Any(item => item.Hoverable)) return;
            submenu.MoveSelection(direction, wiggle: true);
        } else if (container is TextMenuExt.OptionSubMenu optionSubMenu) {
            MoveOptionSubMenuSelection(optionSubMenu, direction);
        }
    }

    private static void MoveOptionSubMenuSelection(TextMenuExt.OptionSubMenu optionSubMenu, int direction) {
        if (optionSubMenu.CurrentMenu is not { } items) return;
        List<int> entries = OptionSubMenuEntries(optionSubMenu);
        if (entries.Count == 0) return;
        int position = entries.IndexOf(optionSubMenu.Selection);
        if (position < 0) position = 0;
        int next = position + Math.Sign(direction);
        if (entries.Count > 2) next = (next % entries.Count + entries.Count) % entries.Count;
        else next = Math.Clamp(next, 0, entries.Count - 1);
        if (next == position) return;

        CompositeCurrent(optionSubMenu)?.OnLeave?.Invoke();
        int selection = entries[next];
        optionSubMenu.Selection = selection;
        if (selection >= 0) {
            TextMenu.Item target = items[selection];
            target.OnEnter?.Invoke();
            target.SelectWiggler?.Start();
        } else {
            optionSubMenu.SelectWiggler?.Start();
        }
        Audio.Play(direction > 0 ? "event:/ui/main/rollover_down" : "event:/ui/main/rollover_up");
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

    private static bool SetCompositeSelection(TextMenu.Item container, int index, bool animate) {
        if (container is TextMenuExt.OptionSubMenu optionSubMenu && index < 0) {
            if (optionSubMenu.Selection < 0) return false;
            CompositeCurrent(optionSubMenu)?.OnLeave?.Invoke();
            optionSubMenu.Selection = -1;
            if (animate) optionSubMenu.SelectWiggler?.Start();
            return true;
        }
        if (!TryGetCompositeList(container, out _, out _, out _, out List<TextMenu.Item> items)) return false;
        if (index < 0 || index >= items.Count) return false;
        TextMenu.Item target = items[index];
        if (!target.Hoverable) return false;
        TextMenu.Item? previous = CompositeCurrent(container);
        if (ReferenceEquals(previous, target)) return false;
        previous?.OnLeave?.Invoke();
        if (container is TextMenuExt.SubMenu submenu) submenu.Selection = index;
        else if (container is TextMenuExt.OptionSubMenu selectedOption) selectedOption.Selection = index;
        target.OnEnter?.Invoke();
        if (animate) target.SelectWiggler?.Start();
        return true;
    }

    private static bool TryGetCompositeList(TextMenu.Item container, out float titleHeight,
        out float spacing, out float indent, out List<TextMenu.Item> items) {
        if (container is TextMenuExt.SubMenu submenu) {
            titleHeight = submenu.TitleHeight;
            spacing = submenu.ItemSpacing;
            indent = submenu.ItemIndent;
            items = submenu.Items;
            return true;
        }
        if (container is TextMenuExt.OptionSubMenu optionSubMenu) {
            titleHeight = optionSubMenu.TitleHeight;
            spacing = optionSubMenu.ItemSpacing;
            indent = optionSubMenu.ItemIndent;
            items = optionSubMenu.CurrentMenu ?? [];
            return true;
        }
        titleHeight = 0f;
        spacing = 0f;
        indent = 0f;
        items = [];
        return false;
    }

    private void OpenCompositePopup(TextMenu.Item item) {
        if (menu is null || item.Disabled || !IsCompositeMenu(item)) return;
        CloseDropdown(playSound: false);
        // Enter is both Pause and our confirm key; consume its buffered press so the
        // popup does not read it as a cancel on the next frame.
        ConsumeCompositeButton(Input.Pause);
        if (compositePopupItem != item) CloseCompositePopup(playSound: false);
        bool expanded = IsExpandedComposite(item);
        if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            // The header is itself a selectable value; start focus there rather than
            // on the first child, including when the current menu has no items.
            if (expanded) CompositeCurrent(optionSubMenu)?.OnLeave?.Invoke();
            optionSubMenu.Selection = -1;
            optionSubMenu.Focused = true;
        } else if (!expanded) {
            item.ConfirmPressed();
        }
        if (!expanded) item.OnPressed?.Invoke();
        if (IsExpandedComposite(item)) AdoptCompositePopup(item);
    }

    private void AdoptCompositePopup(TextMenu.Item item) {
        compositePopupItem = item;
        popupDescriptionLayout = null;
        compositePopupScroll.Reset();
        if (menu is not null) menu.Focused = false;
        EnsureCompositePopupSelectionVisible(ModOptionsLayout.Create(0f), item);
    }

    private void CloseCompositePopup(bool playSound = true) {
        TextMenu.Item? root = compositePopupItem;
        if (root is null) return;
        List<TextMenu.Item> path = CompositeFocusPath(root);
        for (int index = path.Count - 1; index >= 0; index--) {
            SetExpandedComposite(path[index], true);
            CollapseCompositeItem(path[index], invokeLeave: true);
        }
        if (root is TextMenuExt.SubMenu submenu && menu is not null)
            menu.AutoScroll = submenu.AutoScroll;
        ReleaseCompositePopup();
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void CloseActiveCompositeLevel(bool playSound = true) {
        TextMenu.Item? root = compositePopupItem;
        if (root is null) return;
        List<TextMenu.Item> path = CompositeFocusPath(root);
        if (path.Count > 1) {
            CollapseCompositeItem(path[^1], invokeLeave: true);
            SetExpandedComposite(path[^2], true);
            if (playSound && !Input.MenuUp.Repeating && !Input.MenuDown.Repeating)
                Audio.Play("event:/ui/main/button_back");
            return;
        }
        CloseCompositePopup(playSound);
    }

    private static void CollapseCompositeItem(TextMenu.Item item, bool invokeLeave) {
        if (item is TextMenuExt.SubMenu submenu) {
            if (invokeLeave && submenu.Focused) CompositeCurrent(submenu)?.OnLeave?.Invoke();
            submenu.Focused = false;
            submenu.ItemsVisible = false;
        } else if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            if (invokeLeave && optionSubMenu.Focused) CompositeCurrent(optionSubMenu)?.OnLeave?.Invoke();
            optionSubMenu.Focused = false;
        }
    }

    private void ReleaseCompositePopup() {
        if (compositePopupItem is { } root) StopCompositeTextInput(root);
        compositePopupItem = null;
        popupDescriptionLayout = null;
        compositePopupScroll.Reset();
        if (menu is not null) menu.Focused = searchTarget == SearchTarget.None;
    }

    private void EnsureCompositePopupSelectionVisible(ModOptionsLayout layout, TextMenu.Item root) {
        TextMenu.Item active = ActiveComposite(root);
        if (!IsExpandedComposite(active) || CompositeCurrent(active) is not { } current) return;
        MaterialRect? target = null;
        foreach (CompositePlacement placement in CompositePlacements(layout, root)) {
            if (!ReferenceEquals(placement.Container, active)
                || !ReferenceEquals(placement.Item, current)) continue;
            target = placement.Rect;
            break;
        }
        if (target is not { } rect) return;
        MaterialRect body = CompositePopupBody(layout);
        float top = rect.Y - body.Y + compositePopupScroll.Offset;
        compositePopupScroll.EnsureVisible(top - 14f, top + rect.Height + 14f, body.Height,
            MaxCompositePopupScroll(layout));
    }
}
