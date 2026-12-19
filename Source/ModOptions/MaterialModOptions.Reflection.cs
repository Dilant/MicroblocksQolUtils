using System.Collections;
using System.Reflection;
using Celeste.Mod.UI;
using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private static readonly FieldInfo? textMenuWidthField = typeof(TextMenu).GetField("width",
        BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? intSliderMinimumField = typeof(TextMenuExt.IntSlider).GetField("min",
        BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? intSliderMaximumField = typeof(TextMenuExt.IntSlider).GetField("max",
        BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? stringValueChangeField =
        typeof(OuiModOptionString).GetField("OnValueChange",
            BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? stringExitField =
        typeof(OuiModOptionString).GetField("OnExit",
            BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? submenuEnterOnSelectField =
        typeof(TextMenuExt.SubMenu).GetField("enterOnSelect",
            BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? optionSubMenuLastDirField =
        typeof(TextMenuExt.OptionSubMenu).GetField("lastDir",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static bool TryGetOption(TextMenu.Item item, out OptionSnapshot snapshot) {
        OptionMetadata metadata = optionMetadata.GetValue(item, BuildOptionMetadata);
        if (!metadata.Valid
            || metadata.ValuesField?.GetValue(item) is not IEnumerable values) {
            snapshot = default;
            return false;
        }
        Delegate? change = metadata.ChangeField?.GetValue(item) as Delegate;
        if (!ReferenceEquals(change, metadata.Change) || !ValuesMatch(metadata, values))
            RefreshOptionMetadata(metadata, item, values, change);
        snapshot = new OptionSnapshot(
            metadata.LabelField!.GetValue(item)?.ToString() ?? "",
            metadata.Kind,
            Math.Clamp((int)(metadata.IndexField!.GetValue(item) ?? 0), 0,
                Math.Max(0, metadata.Labels.Count - 1)),
            metadata.Labels,
            metadata.Entries,
            metadata.IndexField!,
            metadata.PreviousIndexField,
            metadata.ChangeField
        );
        return true;
    }

    private static OptionMetadata BuildOptionMetadata(TextMenu.Item item) {
        OptionMetadata metadata = new();
        FieldInfo? labelField = null;
        FieldInfo? indexField = null;
        FieldInfo? previousIndexField = null;
        FieldInfo? valuesField = null;
        FieldInfo? changeField = null;
        for (Type? type = item.GetType(); type is not null; type = type.BaseType) {
            const BindingFlags declaredInstance = BindingFlags.Instance | BindingFlags.Public
                | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            labelField ??= type.GetField("Label", declaredInstance);
            indexField ??= type.GetField("Index", declaredInstance);
            previousIndexField ??= type.GetField("PreviousIndex", declaredInstance);
            valuesField ??= type.GetField("Values", declaredInstance);
            changeField ??= type.GetField("OnValueChange", declaredInstance);
        }
        if (labelField is null || indexField is null || valuesField is null
            || indexField.FieldType != typeof(int)
            || valuesField.GetValue(item) is not IEnumerable values) return metadata;
        metadata.LabelField = labelField;
        metadata.IndexField = indexField;
        metadata.PreviousIndexField = previousIndexField;
        metadata.ValuesField = valuesField;
        metadata.ChangeField = changeField;
        metadata.Valid = true;
        RefreshOptionMetadata(metadata, item, values, changeField?.GetValue(item) as Delegate);
        return metadata;
    }

    private static void RefreshOptionMetadata(OptionMetadata metadata, TextMenu.Item item,
        IEnumerable values, Delegate? change) {
        metadata.Labels.Clear();
        metadata.Entries.Clear();
        foreach (object? entry in values) {
            if (entry is null) continue;
            object? label = entry.GetType().GetProperty("Item1")?.GetValue(entry)
                ?? entry.GetType().GetField("Item1")?.GetValue(entry);
            metadata.Labels.Add(label?.ToString() ?? "");
            metadata.Entries.Add(entry);
        }
        metadata.Change = change;
        metadata.Kind = OptionRules.Classify(
            item is TextMenu.Option<bool>,
            item is TextMenu.Slider,
            item is TextMenu.Option<int>,
            OptionRules.ChangeTargetsEnum(change),
            metadata.Labels,
            metadata.Entries);
    }

    private static bool ValuesMatch(OptionMetadata metadata, IEnumerable values) {
        if (values is IList list && list.Count == metadata.Entries.Count) {
            for (int index = 0; index < list.Count; index++) {
                if (!ReferenceEquals(list[index], metadata.Entries[index])) return false;
            }
            return true;
        }
        int position = 0;
        foreach (object? entry in values) {
            if (entry is null) continue;
            if (position >= metadata.Entries.Count
                || !ReferenceEquals(metadata.Entries[position], entry)) return false;
            position++;
        }
        return position == metadata.Entries.Count;
    }

    private static bool TryGetIntSlider(TextMenu.Item item, out IntSliderSnapshot snapshot) {
        if (item is not TextMenuExt.IntSlider slider) {
            snapshot = default;
            return false;
        }
        int minimum = (int)(intSliderMinimumField?.GetValue(slider) ?? slider.Index);
        int maximum = (int)(intSliderMaximumField?.GetValue(slider) ?? slider.Index);
        snapshot = new IntSliderSnapshot(slider.Label, slider.Index, minimum, maximum);
        return true;
    }

    private static bool TryGetLabel(TextMenu.Item item, out string label) {
        for (Type? type = item.GetType(); type is not null; type = type.BaseType) {
            FieldInfo? field = type.GetField("Label",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field?.GetValue(item) is string value && value.Length > 0) {
                label = value;
                return true;
            }
        }
        label = item.SearchLabel() ?? "";
        return label.Length > 0;
    }

    private static bool IsExpandedComposite(TextMenu.Item item) => item switch {
        TextMenuExt.SubMenu submenu => submenu.Focused,
        TextMenuExt.OptionSubMenu optionSubMenu => optionSubMenu.Focused,
        _ => false
    };

    private static void SetExpandedComposite(TextMenu.Item item, bool focused) {
        if (item is TextMenuExt.SubMenu submenu) submenu.Focused = focused;
        else if (item is TextMenuExt.OptionSubMenu optionSubMenu) optionSubMenu.Focused = focused;
    }

    private static bool IsCompositeMenu(TextMenu.Item item) =>
        item is TextMenuExt.SubMenu or TextMenuExt.OptionSubMenu;

    private static bool TrySetTextMenuRenderWidth(TextMenu target, float width) {
        if (textMenuWidthField?.FieldType != typeof(float)) return false;
        textMenuWidthField.SetValue(target, width);
        return true;
    }

    private static bool SetOptionIndex(TextMenu.Item item, int targetIndex, bool playSound = true) {
        if (!TryGetOption(item, out OptionSnapshot option) || option.Options.Count == 0) return false;
        targetIndex = Math.Clamp(targetIndex, 0, option.Options.Count - 1);
        if (targetIndex == option.Index) return false;
        option.PreviousIndexField?.SetValue(item, option.Index);
        option.IndexField.SetValue(item, targetIndex);
        object? value = OptionRules.EntryValue(option.Entries[targetIndex]);
        if (option.ChangeField?.GetValue(item) is Delegate changed) changed.DynamicInvoke(value);
        item.ValueWiggler?.Start();
        if (playSound) {
            Audio.Play(targetIndex > option.Index
                ? "event:/ui/main/button_toggle_on"
                : "event:/ui/main/button_toggle_off");
        }
        return true;
    }

    private static bool SetOptionFromMouse(TextMenu.Item item, OptionSnapshot option,
        MaterialRect track, float mouseX, bool playSound = true) {
        if (option.Options.Count == 0) return false;
        float amount = Math.Clamp((mouseX - track.X) / Math.Max(1f, track.Width), 0f, 1f);
        return SetOptionIndex(item, (int)MathF.Round(amount * (option.Options.Count - 1)),
            playSound);
    }

    private static bool SetIntSliderFromMouse(TextMenu.Item item, IntSliderSnapshot slider,
        MaterialRect track, float mouseX, bool playSound = true) {
        float amount = Math.Clamp((mouseX - track.X) / Math.Max(1f, track.Width), 0f, 1f);
        int value = (int)MathF.Round(MathHelper.Lerp(slider.Minimum, slider.Maximum, amount));
        return SetIntSliderValue(item, slider, value, playSound);
    }
}
