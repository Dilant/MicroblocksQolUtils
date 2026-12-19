using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private void UpdateCompositePopup(ModOptionsLayout layout) {
        TextMenu.Item? root = compositePopupItem;
        if (menu is null || root is null || !root.Visible || !IsCompositeMenu(root)
            || !IsPopupCompositeOpen(root)) {
            ReleaseCompositePopup();
            return;
        }

        MaterialRect popup = CompositePopupRect(layout);
        MaterialRect body = CompositePopupBody(layout);
        MaterialRect close = CompositePopupCloseRect(layout);
        Vector2 mouse = MaterialTouch.Position;
        if (MaterialTouch.WheelDelta != 0 && body.Contains(mouse)) {
            compositePopupScroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * 220f,
                MaxCompositePopupScroll(layout));
        }
        if (MaterialTouch.PressedLeftButton && (close.Contains(mouse) || !popup.Contains(mouse))) {
            CloseCompositePopup();
            ConsumeCompositePopupInput();
            return;
        }

        TextMenu.Item active = ActiveComposite(root);
        if (!IsCompositeTyping(active)) {
            UpdateCompositeKeyboard(active);
            if (compositePopupItem is null) {
                ConsumeCompositePopupInput();
                return;
            }
            active = ActiveComposite(root);
        }

        UpdateCompositeMouse(layout, root, active, body, mouse);
        if (compositePopupItem is null) {
            ConsumeCompositePopupInput();
            return;
        }

        UpdateMenuWithoutCompositeInput();
        if (menu is null) {
            ConsumeCompositePopupInput();
            return;
        }

        active = ActiveComposite(root);
        if (!IsPopupCompositeOpen(root)) {
            ReleaseCompositePopup();
            ConsumeCompositePopupInput();
            return;
        }
        if (CompositeTextCancelPressed()
            && CompositeCurrent(active) is TextMenuExt.TextBox { Typing: true } textBox) {
            textBox.StopTyping();
        }
        EnsureCompositePopupSelectionVisible(layout, root);
        ConsumeCompositePopupInput();
    }

    private void UpdateCompositeKeyboard(TextMenu.Item active) {
        bool confirm = CompositeConfirmPressed();
        if (!confirm && CompositeCancelPressed()) {
            CloseActiveCompositeLevel();
            return;
        }
        if (Input.MenuDown.Pressed && ShouldMoveComposite(active, 1, Input.MenuDown.Repeating))
            MoveCompositeSelection(active, 1);
        else if (Input.MenuUp.Pressed && ShouldMoveComposite(active, -1, Input.MenuUp.Repeating))
            MoveCompositeSelection(active, -1);

        TextMenu.Item? current = CompositeCurrent(active);
        if (current is null && active is TextMenuExt.OptionSubMenu optionSubMenu) {
            if (Input.MenuLeft.Pressed) ChangeOptionSubMenu(optionSubMenu, -1);
            if (Input.MenuRight.Pressed) ChangeOptionSubMenu(optionSubMenu, 1);
            if (confirm) ConfirmCompositeItem(optionSubMenu);
            if (Input.MenuJournal.Pressed && optionSubMenu.OnAltPressed is not null)
                optionSubMenu.OnAltPressed();
            return;
        }
        if (current is null) return;
        if (Input.MenuLeft.Pressed) current.LeftPressed();
        if (Input.MenuRight.Pressed) current.RightPressed();
        if (confirm) {
            ConfirmCompositeItem(current);
        }
        if (Input.MenuJournal.Pressed && current.OnAltPressed is not null) current.OnAltPressed();
    }

    private void UpdateCompositeMouse(ModOptionsLayout layout, TextMenu.Item root, TextMenu.Item active,
        MaterialRect body, Vector2 mouse) {
        if ((!MaterialTouch.WasMoved && !MaterialTouch.PressedLeftButton)
            || MaterialTouch.WheelDelta != 0) return;
        if (CompositeCurrent(active) is TextMenuExt.TextBox { Typing: true } textBox) {
            if (!MaterialTouch.PressedLeftButton) return;
            textBox.StopTyping();
        }
        if (!body.Contains(mouse)) return;
        CompositePlacement? hit = null;
        foreach (CompositePlacement placement in CompositePlacements(layout, root)) {
            if (!placement.Rect.Contains(mouse)) continue;
            if (ReferenceEquals(placement.Container, active)) {
                hit = placement;
                break;
            }
            hit ??= placement;
        }
        if (hit is not { } target) return;
        if (!ReferenceEquals(target.Container, active)) {
            FocusCompositeContainer(root, target.Container);
            if (!ReferenceEquals(target.Container, ActiveComposite(root))) return;
        }
        SetCompositeSelection(target.Container, target.Index, animate: true);
        if (!MaterialTouch.PressedLeftButton) return;
        ActivateCompositeItem(target.Item, target.Rect, mouse);
    }

    private void ActivateCompositeItem(TextMenu.Item item, MaterialRect row, Vector2 mouse) {
        if (item.Disabled) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        if (TryGetOption(item, out OptionSnapshot option)) {
            if (option.Kind == OptionKind.Switch) ConfirmCompositeItem(item);
            else AdjustCompositeControl(item, row, mouse);
            return;
        }
        if (TryGetIntSlider(item, out _)) {
            AdjustCompositeControl(item, row, mouse);
            return;
        }
        if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
            if (TryGetCompositeRightControl(item, row, mouse, out bool left)) {
                ChangeOptionSubMenu(optionSubMenu, left ? -1 : 1);
            } else {
                ConfirmCompositeItem(item);
            }
            return;
        }
        ConfirmCompositeItem(item);
    }

    private static void ConfirmCompositeItem(TextMenu.Item item) {
        item.ConfirmPressed();
        item.OnPressed?.Invoke();
    }

    private static void AdjustCompositeControl(TextMenu.Item item, MaterialRect row, Vector2 mouse) {
        if (!TryGetCompositeRightControl(item, row, mouse, out bool left)) return;
        if (left) item.LeftPressed();
        else item.RightPressed();
    }

    private static bool TryGetCompositeRightControl(TextMenu.Item item, MaterialRect row, Vector2 mouse,
        out bool left) {
        float rightWidth = Math.Max(item.RightWidth(), 60f);
        float controlLeft = row.Right - rightWidth;
        left = mouse.X < (controlLeft + row.Right) * 0.5f;
        return mouse.X >= controlLeft && mouse.X <= row.Right;
    }

    private List<CompositePlacement> CompositePlacements(ModOptionsLayout layout, TextMenu.Item root) {
        List<CompositePlacement> placements = [];
        if (menu is null) return placements;
        MaterialRect body = CompositePopupBody(layout);
        float renderWidth = Math.Min(menu.Width,
            Math.Max(320f, body.Width - CompositePopupHorizontalPadding * 2f));
        float left = body.X + Math.Max(18f, (body.Width - renderWidth) / 2f);
        float rootHeight = root.Height();
        float itemHeight = Math.Max(ActiveFont.LineHeight, rootHeight);
        float top = body.Y - compositePopupScroll.Offset + (itemHeight - rootHeight) * 0.5f;
        AppendCompositePlacements(root, left, top, renderWidth, placements);
        return placements;
    }

    private static void AppendCompositePlacements(TextMenu.Item container, float left, float top,
        float renderWidth, List<CompositePlacement> placements) {
        if (!TryGetCompositeList(container, out float titleHeight, out float spacing, out float indent,
                out List<TextMenu.Item> items)) return;
        if (container is TextMenuExt.OptionSubMenu headerOption && headerOption.Hoverable) {
            placements.Add(new CompositePlacement(container, container, -1,
                new MaterialRect(left, top, renderWidth, titleHeight)));
        }
        float x = left + indent;
        float y = top + titleHeight + spacing;
        float startY = y;
        float visibleLimit = container is TextMenuExt.OptionSubMenu optionSubMenu
            ? optionSubMenu.MenuHeight
            : float.PositiveInfinity;
        for (int index = 0; index < items.Count; index++) {
            TextMenu.Item child = items[index];
            if (!child.Visible) continue;
            float height = child.Height();
            if (y + height * 0.5f - startY >= visibleLimit) {
                y += height + spacing;
                continue;
            }
            if (child.Hoverable) {
                float clickHeight = IsCompositeMenu(child) ? CompositeTitleHeight(child) : height;
                placements.Add(new CompositePlacement(container, child, index,
                    new MaterialRect(x, y, renderWidth, clickHeight)));
            }
            if (child is TextMenuExt.OptionSubMenu
                || (child is TextMenuExt.SubMenu submenu && submenu.ItemsVisible)) {
                AppendCompositePlacements(child, x, y, renderWidth, placements);
            }
            y += height + spacing;
        }
    }

    private static float CompositeTitleHeight(TextMenu.Item item) => item switch {
        TextMenuExt.SubMenu submenu => submenu.TitleHeight,
        TextMenuExt.OptionSubMenu optionSubMenu => optionSubMenu.TitleHeight,
        _ => item.Height()
    };

    private static void FocusCompositeContainer(TextMenu.Item root, TextMenu.Item target) {
        List<TextMenu.Item> targetPath = [];
        if (!FindCompositePath(root, target, targetPath)) return;
        List<TextMenu.Item> all = [];
        CollectCompositeItems(root, all);
        foreach (TextMenu.Item item in all) {
            if (!targetPath.Any(pathItem => ReferenceEquals(pathItem, item)))
                CollapseCompositeItem(item, invokeLeave: true);
        }
        for (int index = 0; index < targetPath.Count; index++) {
            TextMenu.Item item = targetPath[index];
            if (index < targetPath.Count - 1) SetCompositeCurrent(item, targetPath[index + 1]);
            if (index == targetPath.Count - 1) break;
            SetExpandedComposite(item, false);
            if (item is TextMenuExt.SubMenu submenu) submenu.ItemsVisible = true;
        }
        SetExpandedComposite(target, true);
    }

    private static void SetCompositeCurrent(TextMenu.Item container, TextMenu.Item item) {
        if (!TryGetCompositeList(container, out _, out _, out _, out List<TextMenu.Item> items)) return;
        int index = items.IndexOf(item);
        if (index < 0) return;
        TextMenu.Item? previous = CompositeCurrent(container);
        if (ReferenceEquals(previous, item)) return;
        previous?.OnLeave?.Invoke();
        if (container is TextMenuExt.SubMenu submenu) submenu.Selection = index;
        else if (container is TextMenuExt.OptionSubMenu optionSubMenu) optionSubMenu.Selection = index;
    }

    private static bool FindCompositePath(TextMenu.Item current, TextMenu.Item target,
        List<TextMenu.Item> path) {
        if (!IsCompositeMenu(current)) return false;
        path.Add(current);
        if (ReferenceEquals(current, target)) return true;
        if (TryGetCompositeList(current, out _, out _, out _, out List<TextMenu.Item> items)) {
            foreach (TextMenu.Item child in items) {
                if (IsCompositeMenu(child) && FindCompositePath(child, target, path)) return true;
            }
        }
        path.RemoveAt(path.Count - 1);
        return false;
    }

    private void UpdateMenuWithoutCompositeInput() {
        if (menu is null || compositePopupItem is null) return;
        menu.Focused = false;
        List<TextMenu.Item> composites = [];
        CollectCompositeItems(compositePopupItem, composites);
        List<(TextMenu.Item Item, bool Focused)> saved = [];
        foreach (TextMenu.Item item in composites) {
            saved.Add((item, IsExpandedComposite(item)));
            SetExpandedComposite(item, false);
        }
        try {
            menu.Update();
        } finally {
            foreach ((TextMenu.Item item, bool focused) in saved)
                SetExpandedComposite(item, focused);
            popupDescriptionLayout = null;
        }
    }

    private string CompositeTouchKey() {
        if (compositePopupItem is not { } root) return "";
        List<TextMenu.Item> path = CompositeFocusPath(root);
        return string.Join(".", path.Select(IdentityHash));
    }

    private static string CompositePlacementKey(CompositePlacement placement) =>
        $"mod-options.popup.{RuntimeHelpers.GetHashCode(placement.Container)}.{RuntimeHelpers.GetHashCode(placement.Item)}.{placement.Index}";

    private static string IdentityHash(object? value) =>
        value is null ? "" : RuntimeHelpers.GetHashCode(value).ToString();
}
