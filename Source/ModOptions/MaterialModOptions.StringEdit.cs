using Celeste.Mod.Core;
using Celeste.Mod.UI;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private bool TryGetStringSetting(TextMenu.Item? item,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out StringSettingEntry? setting) {
        setting = null;
        return item is not null && stringSettings.TryGetValue(item, out setting);
    }

    private void OpenStringEditor(StringSettingEntry setting, bool allowGameKeyboard) {
        if (allowGameKeyboard && PreferGameKeyboard()) OpenTextEntry(setting);
        else BeginInlineEdit(setting);
    }

    /// <summary>True when the gamepad drove input or keyboard text input is disabled.</summary>
    private static bool PreferGameKeyboard() {
        try {
            if (!CoreModule.Settings.UseKeyboardForTextInput) return true;
        } catch {
            // Fall back to the controller flag.
        }
        return MInput.ControllerHasFocus;
    }

    private void BeginInlineEdit(StringSettingEntry setting) {
        if (inlineEditing is not null) CancelInlineEdit(playSound: false);
        CloseDropdown(playSound: false);
        inlineEditing = setting;
        inlineText = new TextEditBuffer(setting.Value(), setting.MaxLength);
        inlineIme = "";
        inlineError = null;
        inlineBlink.Reset();
        inlineLeftRepeat.Reset();
        inlineRightRepeat.Reset();
        Audio.Play("event:/ui/main/savefile_rename_start");
        SubscribeInlineInput();
        MaterialTextInputFocus.Focus(this);
        if (menu is not null) menu.Focused = false;
    }

    /// <summary>
    /// Runs one frame of the inline editor; returns false when this frame's click ended the edit.
    /// </summary>
    private bool UpdateInlineEdit(ModOptionsLayout layout) {
        if (inlineText is null) {
            CancelInlineEdit();
            return false;
        }
        if (MaterialTextInputFocus.Pressed(Keys.Escape) || Input.MenuCancel.Pressed) {
            CancelInlineEdit();
            return true;
        }
        if (MaterialTextInputFocus.Pressed(Keys.Enter)) {
            // A rejected commit keeps the field open and consumes the key.
            CommitInlineEdit();
            return true;
        }
        bool extend = MaterialTextInputFocus.ShiftDown;
        if (TextEditShortcuts.Handle(inlineText)) {
            inlineIme = "";
            inlineBlink.Reset();
        } else {
            // Left/right repeat while held; Home/End/Delete are single-shot.
            bool left = inlineLeftRepeat.Update(MaterialTextInputFocus.Down(Keys.Left),
                Engine.RawDeltaTime);
            bool right = inlineRightRepeat.Update(MaterialTextInputFocus.Down(Keys.Right),
                Engine.RawDeltaTime);
            bool moved = true;
            if (left) inlineText.MoveLeft(extend);
            else if (right) inlineText.MoveRight(extend);
            else if (MaterialTextInputFocus.Pressed(Keys.Home)) inlineText.MoveHome(extend);
            else if (MaterialTextInputFocus.Pressed(Keys.End)) inlineText.MoveEnd(extend);
            else if (MaterialTextInputFocus.Pressed(Keys.Delete)) inlineText.Delete();
            else moved = false;
            if (moved) inlineBlink.Reset();
        }
        // Re-check a too-short error after edits.
        RefreshInlineError();

        if (!MaterialTouch.PressedLeftButton) return true;
        MaterialRect? field = null;
        foreach (RowPlacement placement in RowPlacements(layout)) {
            if (placement.Item != inlineEditing?.Item) continue;
            field = TextControlRect(placement.Rect);
            break;
        }
        // A click outside the field commits; a rejected commit keeps it open.
        if (field is not { } control || !control.Contains(MaterialTouch.Position)) {
            return !CommitInlineEdit();
        }
        // Move the caret to the nearest character boundary.
        TextEditGeometry.TextWindow window = TextEditGeometry.Window(inlineText,
            control.Width - 62f, 0.27f, UiFontWeight.Bold);
        inlineText.SetCursor(TextEditGeometry.IndexFromX(inlineText,
            MaterialTouch.Position.X - (control.X + 15f), window, 0.27f, UiFontWeight.Bold), extend);
        inlineIme = "";
        inlineBlink.Reset();
        return true;
    }

    private void OnInlineInput(char character) {
        if (inlineEditing is null || inlineText is null) return;
        bool changed;
        if (character == '\b') {
            changed = inlineText.Backspace();
        } else if (!char.IsControl(character)) {
            changed = inlineText.Insert(character);
        } else {
            return;
        }
        if (!changed) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        inlineIme = "";
        RefreshInlineError();
        inlineBlink.Reset();
    }

    private void OnInlineEditing(string? text, int start, int length) {
        _ = start;
        _ = length;
        if (inlineEditing is null) return;
        inlineIme = text ?? "";
        inlineBlink.Reset();
    }

    private bool CommitInlineEdit() {
        StringSettingEntry? setting = inlineEditing;
        if (setting is null) return true;
        if (inlineText is null) {
            CancelInlineEdit();
            return false;
        }
        if (inlineText.Text.Length < setting.MinLength) {
            inlineError = TextEditError.TooShort(setting.MinLength);
            Audio.Play("event:/ui/main/button_invalid");
            return false;
        }
        if (!CommitStringSetting(setting, inlineText.Text)) {
            inlineError = TextEditError.SaveFailed;
            Audio.Play("event:/ui/main/button_invalid");
            return false;
        }
        EndInlineEdit();
        NotifyStringEditorExit(setting, true);
        Audio.Play("event:/ui/main/button_select");
        return true;
    }

    /// <summary>Clears the inline error once the text resolves it.</summary>
    private void RefreshInlineError() {
        if (inlineError is { } error && inlineText is { } text && error.IsResolvedBy(text.Text.Length)) {
            inlineError = null;
        }
    }

    /// <summary>The localized error line, or null when valid.</summary>
    private string? InlineErrorMessage() => inlineError switch {
        { Kind: TextEditErrorKind.TooShort } error => string.Format(
            UiText.Format("microblocks_qol_modoptions_error_min_length", "至少需要 {0} 个字符"),
            error.MinLength),
        { Kind: TextEditErrorKind.SaveFailed } => UiText.Get("microblocks_qol_modoptions_error_save", "保存失败"),
        _ => null
    };

    private void CancelInlineEdit(bool playSound = true) {
        StringSettingEntry? setting = inlineEditing;
        EndInlineEdit();
        if (setting is not null) NotifyStringEditorExit(setting, false);
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void EndInlineEdit() {
        if (inlineEditing is null) return;
        inlineEditing = null;
        inlineText = null;
        inlineIme = "";
        inlineError = null;
        inlineLeftRepeat.Reset();
        inlineRightRepeat.Reset();
        ReleaseInlineInput();
        if (menu is not null)
            menu.Focused = subpageStack.Count == 0 && searchTarget == SearchTarget.None;
    }

    private void SubscribeInlineInput() {
        if (inlineInputSubscribed) return;
        inlineInputSubscribed = true;
        TextInput.OnInput += OnInlineInput;
        TextInputEXT.TextEditing += OnInlineEditing;
    }

    private void ReleaseInlineInput() {
        if (!inlineInputSubscribed) return;
        inlineInputSubscribed = false;
        TextInput.OnInput -= OnInlineInput;
        TextInputEXT.TextEditing -= OnInlineEditing;
        MaterialTextInputFocus.Blur(this);
    }

    private void OpenTextEntry(StringSettingEntry setting) {
        if (textEntry is not null || Scene is null || menu is null) return;
        CloseDropdown(playSound: false);
        Audio.Play("event:/ui/main/savefile_rename_start");
        menu.Focused = false;
        textEntrySetting = setting;
        textEntry = new TextEntryOverlay(
            setting.DisplayName,
            setting.Value(),
            setting.MaxLength,
            setting.MinLength,
            value => CommitStringSetting(setting, value),
            accepted => {
                textEntry = null;
                if (ReferenceEquals(textEntrySetting, setting)) textEntrySetting = null;
                NotifyStringEditorExit(setting, accepted);
                if (menu is not null)
                    menu.Focused = subpageStack.Count == 0 && searchTarget == SearchTarget.None;
            }
        );
        Scene.Add(textEntry);
    }

    private bool CommitStringSetting(StringSettingEntry setting, string value) {
        try {
            setting.Setter(value);
            return true;
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialModOptions");
            return false;
        }
    }

    private static void ArmStringSettingExit(StringSettingEntry setting) {
        if (setting.OnExit is null) setting.OnExit = setting.DefaultExit;
    }

    private static void NotifyStringEditorExit(StringSettingEntry setting, bool confirmed) {
        Action<bool>? exit = setting.OnExit;
        setting.OnExit = null;
        if (exit is null) return;
        try {
            exit(confirmed);
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialModOptions");
        }
    }

    private void CloseTextEntry() {
        StringSettingEntry? setting = textEntry is not null ? textEntrySetting : null;
        textEntrySetting = null;
        if (textEntry is not null) {
            textEntry.RemoveSelf();
            textEntry = null;
        }
        if (setting is not null) NotifyStringEditorExit(setting, false);
    }

    /// <summary>
    /// Opens the shared in-game prompt for an <see cref="OuiModOptionString"/> request.
    /// </summary>
    internal bool BeginStringEntry(OuiModOptionString optionString) {
        if (menu is null || Scene is null) return false;
        TextMenu.Item? item = subpageStack.Count > 0
            ? SelectedSubpageItem(subpageStack[^1])
            : menu.Current;
        if (item is null || item.Disabled) return false;
        Action<bool>? exit = OptionStringCallbacks.UnwrapExit(
            stringExitField?.GetValue(optionString) as Action<bool>,
            typeof(OuiModOptionString));
        if (!stringSettings.TryGetValue(item, out StringSettingEntry? entry)) {
            string initial = optionString.StartingValue ?? "";
            string label = item is TextMenu.Button button
                ? button.Label
                : TryGetLabel(item, out string itemLabel) ? itemLabel : "";
            string displayName = DisplayNameFromLabel(label, initial);
            Action<string>? apply = stringValueChangeField?.GetValue(optionString) as Action<string>;
            string current = initial;
            int maxLength = optionString.MaxValueLength > 0
                ? optionString.MaxValueLength
                : TextEditBuffer.UnboundedLength;
            int minLength = Math.Clamp(optionString.MinValueLength, 0, maxLength);
            entry = new StringSettingEntry(displayName, item,
                () => current,
                value => {
                    bool changed = !string.Equals(current, value, StringComparison.Ordinal);
                    current = value;
                    apply?.Invoke(value);
                    if (item is TextMenu.Button target)
                        target.Label = Relabel(target.Label, displayName, value);
                    if (changed) pendingMenuRebuild = true;
                },
                minLength, maxLength, exit);
            stringSettings[item] = entry;
        } else {
            entry.OnExit = exit;
            if (exit is not null) entry.DefaultExit = exit;
        }
        // Drop the exit handlers; this request never enters the Oui.
        stringValueChangeField?.SetValue(optionString, null);
        stringExitField?.SetValue(optionString, null);
        OpenStringEditor(entry, allowGameKeyboard: MInput.ControllerHasFocus);
        return true;
    }

    private static string DisplayNameFromLabel(string label, string value) {
        string name = label;
        if (value.Length > 0 && name.EndsWith(value, StringComparison.Ordinal)) {
            name = name[..^value.Length];
        } else if (value.Length > 24 && name.EndsWith(value[..24] + "...", StringComparison.Ordinal)) {
            name = name[..^(24 + 3)];
        }
        name = name.TrimEnd().TrimEnd(':', '：');
        return name.Length > 0 ? name : "文本";
    }

    private static string Relabel(string label, string displayName, string value) {
        if (label.StartsWith(displayName, StringComparison.Ordinal)) {
            string rest = label[displayName.Length..].TrimStart();
            if (rest.Length == 0) return displayName + ": " + value;
            char separator = rest[0];
            if (separator is ':' or '：') return $"{displayName}{separator} {value}";
        }
        return $"{displayName}: {value}";
    }
}
