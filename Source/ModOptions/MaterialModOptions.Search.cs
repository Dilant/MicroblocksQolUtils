using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private bool UpdateSearchInput(ModOptionsLayout layout) {
        Vector2 mouse = MaterialTouch.Position;
        if (MaterialTouch.PressedLeftButton) {
            if (layout.TabSearch.Contains(mouse)) {
                FocusSearch(SearchTarget.Tabs, layout.TabSearch, mouse);
                return true;
            }
            if (layout.SettingSearch.Contains(mouse)) {
                FocusSearch(SearchTarget.Settings, layout.SettingSearch, mouse);
                return true;
            }
        }
        if (MInput.Keyboard.Check(Keys.LeftControl, Keys.RightControl)
            && MInput.Keyboard.Pressed(Keys.F)) {
            SetSearchTarget(MInput.Keyboard.Check(Keys.LeftShift, Keys.RightShift)
                ? SearchTarget.Tabs
                : SearchTarget.Settings);
            return true;
        }
        if (searchTarget == SearchTarget.None) return false;
        if (Input.MenuCancel.Pressed || MaterialTextInputFocus.Pressed(Keys.Escape)) {
            SetSearchTarget(SearchTarget.None);
            return true;
        }
        if (MaterialTextInputFocus.Pressed(Keys.Enter)) {
            SetSearchTarget(SearchTarget.None);
            return true;
        }
        if (MaterialTouch.PressedLeftButton
            && !layout.TabSearch.Contains(mouse)
            && !layout.SettingSearch.Contains(mouse)) {
            SetSearchTarget(SearchTarget.None);
            return false;
        }
        TextEditBuffer buffer = SearchBuffer(searchTarget);
        if (TextEditShortcuts.Handle(buffer)) {
            imeText = "";
            SearchChanged();
            return true;
        }
        UpdateSearchCaret(buffer);
        return true;
    }

    /// <summary>Focuses a search box and places the caret at the click.</summary>
    private void FocusSearch(SearchTarget target, MaterialRect rect, Vector2 mouse) {
        SetSearchTarget(target);
        TextEditBuffer buffer = SearchBuffer(target);
        TextEditGeometry.TextWindow window = TextEditGeometry.Window(buffer, rect.Width - 74f,
            0.28f, UiFontWeight.Regular);
        buffer.SetCursor(TextEditGeometry.IndexFromX(buffer, mouse.X - (rect.X + 54f), window,
            0.28f, UiFontWeight.Regular), MaterialTextInputFocus.ShiftDown);
        searchBlink.Reset();
        Audio.Play("event:/ui/main/button_select");
    }

    private TextEditBuffer SearchBuffer(SearchTarget target) =>
        target == SearchTarget.Tabs ? tabSearch : settingSearch;

    private void UpdateSearchCaret(TextEditBuffer buffer) {
        bool shift = MaterialTextInputFocus.ShiftDown;
        // Left/right repeat while held; Home/End/Delete are single-shot.
        bool left = searchLeftRepeat.Update(MaterialTextInputFocus.Down(Keys.Left),
            Engine.RawDeltaTime);
        bool right = searchRightRepeat.Update(MaterialTextInputFocus.Down(Keys.Right),
            Engine.RawDeltaTime);
        if (left) buffer.MoveLeft(shift);
        else if (right) buffer.MoveRight(shift);
        else if (MaterialTextInputFocus.Pressed(Keys.Home)) buffer.MoveHome(shift);
        else if (MaterialTextInputFocus.Pressed(Keys.End)) buffer.MoveEnd(shift);
        else if (MaterialTextInputFocus.Pressed(Keys.Delete)) buffer.Delete();
        else return;
        searchBlink.Reset();
    }

    private void SetSearchTarget(SearchTarget target) {
        if (searchTarget == target) return;
        bool wasFocused = searchTarget != SearchTarget.None;
        bool isFocused = target != SearchTarget.None;
        searchTarget = target;
        imeText = "";
        searchLeftRepeat.Reset();
        searchRightRepeat.Reset();
        if (wasFocused && !isFocused) {
            tabSearch.CollapseSelection();
            settingSearch.CollapseSelection();
        }
        if (!wasFocused && isFocused) {
            searchBlink.Reset();
            TextInput.OnInput += OnTextInput;
            TextInputEXT.TextEditing += OnTextEditing;
            MaterialTextInputFocus.Focus(this);
        } else if (wasFocused && !isFocused) {
            TextInput.OnInput -= OnTextInput;
            TextInputEXT.TextEditing -= OnTextEditing;
            MaterialTextInputFocus.Blur(this);
        }
    }

    private void OnTextInput(char character) {
        if (searchTarget == SearchTarget.None) return;
        TextEditBuffer buffer = SearchBuffer(searchTarget);
        bool changed = character == '\b'
            ? buffer.Backspace()
            : !char.IsControl(character) && buffer.Insert(character);
        if (!changed) return;
        imeText = "";
        searchBlink.Reset();
        SearchChanged();
    }

    private void OnTextEditing(string? text, int start, int length) {
        _ = start;
        _ = length;
        if (searchTarget == SearchTarget.None) return;
        imeText = text ?? "";
        searchBlink.Reset();
    }

    private void SearchChanged() {
        CloseDropdown(playSound: false);
        if (searchTarget == SearchTarget.Tabs) {
            tabScroll.Reset();
            List<int> visible = FilteredTabIndices();
            if (visible.Count > 0 && !visible.Contains(selectedTab)) selectedTab = visible[0];
        } else {
            rowScroll.Reset();
        }
        ApplyTabVisibility();
        EnsureTabVisible(ModOptionsLayout.Create(0f));
        EnsureSelectionVisible(ModOptionsLayout.Create(0f));
    }

    private List<int> FilteredTabIndices() {
        List<int> result = [];
        string search = tabSearch.Text.Trim();
        for (int index = 0; index < tabs.Count; index++) {
            ModTab tab = tabs[index];
            if (search.Length == 0
                || tab.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || tab.Version.Contains(search, StringComparison.CurrentCultureIgnoreCase)) {
                result.Add(index);
            }
        }
        return result;
    }

    private bool MatchesSettingSearch(ModTab tab, TextMenu.Item item) {
        string search = settingSearch.Text.Trim();
        if (search.Length == 0 || item is TextMenuExt.EaseInSubHeaderExt) return true;
        if (TryGetSearchLabel(item, out string label)
            && label.Contains(search, StringComparison.CurrentCultureIgnoreCase)) return true;
        if (TryGetOption(item, out OptionSnapshot option) && option.Options.Count > 0
            && option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)]
                .Contains(search, StringComparison.CurrentCultureIgnoreCase)) return true;
        foreach (TextMenuExt.EaseInSubHeaderExt description in DescriptionCandidates(tab, item)) {
            if (description.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)) return true;
        }
        return false;
    }

    private static bool TryGetSearchLabel(TextMenu.Item item, out string label) {
        if (item is TextMenu.SubHeader header) {
            label = header.Title;
            return label.Length > 0;
        }
        return TryGetLabel(item, out label);
    }

    private List<RowEntry> VisibleRows() {
        List<RowEntry> rows = [];
        if (tabs.Count == 0 || !FilteredTabIndices().Contains(selectedTab)) return rows;
        ModTab tab = tabs[selectedTab];
        bool hasOwner = false;
        foreach (TextMenu.Item item in tab.Items) {
            if (item is TextMenuExt.EaseInSubHeaderExt description) {
                if (!hasOwner && description.Title.Length > 0 && description.Alpha > 0.01f)
                    rows.Add(new RowEntry(description, null));
                continue;
            }
            hasOwner = true;
            if (!item.Visible) continue;
            rows.Add(new RowEntry(item, SelectDescription(SourceTabFor(item, tab), item)));
        }
        return rows;
    }

    private static List<TextMenuExt.EaseInSubHeaderExt> DescriptionCandidates(ModTab tab,
        TextMenu.Item owner) {
        List<TextMenuExt.EaseInSubHeaderExt> result = [];
        int index = tab.Items.IndexOf(owner);
        for (int next = index + 1; next < tab.Items.Count; next++) {
            if (tab.Items[next] is not TextMenuExt.EaseInSubHeaderExt description) break;
            result.Add(description);
        }
        return result;
    }

    private static TextMenuExt.EaseInSubHeaderExt? SelectDescription(ModTab tab, TextMenu.Item owner) {
        List<TextMenuExt.EaseInSubHeaderExt> candidates = DescriptionCandidates(tab, owner);
        if (candidates.Count == 0) return null;
        string relaunch = Dialog.Clean("MODOPTIONS_NEEDSRELAUNCH");
        TextMenuExt.EaseInSubHeaderExt? warning = candidates.LastOrDefault(description =>
            description.FadeVisible
            && !string.Equals(description.Title, relaunch, StringComparison.CurrentCultureIgnoreCase)
            && IsWarningColor(description.TextColor));
        if (warning is not null) return warning;
        TextMenuExt.EaseInSubHeaderExt? regular = candidates.FirstOrDefault(description =>
            description.TextColor == Color.Gray);
        if (regular is not null) return regular;
        TextMenuExt.EaseInSubHeaderExt? active = candidates.FirstOrDefault(description =>
            description.FadeVisible
            && !string.Equals(description.Title, relaunch, StringComparison.CurrentCultureIgnoreCase));
        if (active is not null) return active;
        return candidates.FirstOrDefault(description =>
            string.Equals(description.Title, relaunch, StringComparison.CurrentCultureIgnoreCase));
    }

    private static bool IsWarningColor(Color color) =>
        color == Color.OrangeRed || color == Color.Goldenrod || color == Color.Red || color == Color.Yellow;

    private void TouchSearch(SearchTarget target, string value) {
        SetSearchTarget(target);
        if (target == SearchTarget.Tabs) tabSearch.SetText(value);
        else settingSearch.SetText(value);
        SearchChanged();
        SetSearchTarget(SearchTarget.None);
    }
}
