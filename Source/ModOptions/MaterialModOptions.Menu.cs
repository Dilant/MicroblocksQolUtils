using System.Reflection;
using Celeste.Mod.UI;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private void BuildMenu(bool inGame) {
        DetachMenu();
        ClearDescriptionLineCache();
        MaterialText.ClearCache();
        tabs.Clear();
        sourceTabs.Clear();
        naturalVisibility.Clear();
        itemOwners.Clear();
        favoriteKeys.Clear();
        stringSettings.Clear();
        menu = OuiModOptions.CreateMenu(inGame, null!);
        menu.Active = false;
        menu.Visible = false;
        menu.Focused = true;
        menu.AutoScroll = false;
        menu.ItemSpacing = RowGap;

        List<TextMenu.Item> leading = [];
        ModTab? current = null;
        Dictionary<string, int> tabTitleOccurrences = new(StringComparer.OrdinalIgnoreCase);
        foreach (TextMenu.Item item in menu.Items) {
            naturalVisibility[item] = item.Visible;
            if (IsEverestHeaderImage(item)) {
                naturalVisibility[item] = false;
                continue;
            }
            if (item is TextMenu.SubHeader header
                && TrySplitModuleHeader(header.Title, out string title, out string version)) {
                int occurrence = tabTitleOccurrences.GetValueOrDefault(title);
                tabTitleOccurrences[title] = occurrence + 1;
                string persistentId = PersistentTabId(title, occurrence);
                current = new ModTab(persistentId, title, version, [], pinnable: true);
                sourceTabs.Add(current);
                naturalVisibility[item] = false;
                continue;
            }
            if (current is null) leading.Add(item);
            else current.Items.Add(item);
        }

        if (leading.Any(item => naturalVisibility.GetValueOrDefault(item))) {
            sourceTabs.Insert(0, new ModTab("__status",
                UiText.Get("microblocks_qol_modoptions_status", "状态"), "", leading, pinnable: false));
        } else {
            foreach (TextMenu.Item item in leading) naturalVisibility[item] = false;
        }
        if (sourceTabs.Count == 0) {
            sourceTabs.Add(new ModTab("__empty",
                UiText.Get("microblocks_qol_modoptions_empty", "没有可用设置"), "", [], pinnable: false));
        }
        IndexStringSettings();
        IndexSourceItems();
        RebuildTabs();
    }

    /// <summary>Maps each string-setting button to its property and bounds.</summary>
    private void IndexStringSettings() {
        foreach (ModTab tab in sourceTabs) {
            if (!tab.Pinnable) continue;
            EverestModule? module = FindModuleForTitle(tab.Title);
            Type? type = module?.SettingsType;
            object? settings = module?._Settings;
            if (type is null || settings is null) continue;

            string typeName = type.Name.ToLowerInvariant();
            if (typeName.EndsWith("settings", StringComparison.Ordinal)) typeName = typeName[..^8];
            string dialogPrefix = $"modoptions_{typeName}_";
            List<TextMenu.Button> buttons = tab.Items.OfType<TextMenu.Button>().ToList();

            foreach (PropertyInfo property in type.GetProperties()) {
                if (!property.CanRead || !property.CanWrite) continue;
                if (property.PropertyType != typeof(string)) continue;
                if (property.GetCustomAttribute<SettingIgnoreAttribute>() != null) continue;

                string name = property.GetCustomAttribute<SettingNameAttribute>()?.Name
                    ?? $"{dialogPrefix}{property.Name.ToLowerInvariant()}";
                name = UiText.Get(name, SpacedPascalCase(property.Name));

                TextMenu.Button? button = buttons.FirstOrDefault(candidate =>
                    !stringSettings.ContainsKey(candidate)
                    && LabelStartsWith(candidate.Label, name));
                if (button is null) continue;

                // A missing limit attribute means unbounded.
                int maxLength = property.GetCustomAttribute<SettingMaxLengthAttribute>() is { } maxLimit
                    && maxLimit.Max > 0
                    ? maxLimit.Max
                    : TextEditBuffer.UnboundedLength;
                int minLength = Math.Max(0,
                    property.GetCustomAttribute<SettingMinLengthAttribute>()?.Min ?? 0);
                stringSettings[button] = new StringSettingEntry(name, button,
                    () => {
                        try {
                            return property.GetValue(settings) as string ?? "";
                        } catch {
                            return "";
                        }
                    },
                    value => {
                        property.SetValue(settings, value);
                        button.Label = Relabel(button.Label, name, value);
                    },
                    minLength, maxLength);
            }
            IndexManualStringButtons(buttons);
        }
    }

    /// <summary>Recognises hand-built string buttons by their getter/setter closure.</summary>
    private void IndexManualStringButtons(List<TextMenu.Button> buttons) {
        foreach (TextMenu.Button button in buttons) {
            if (stringSettings.ContainsKey(button) || button.OnPressed?.Target is not { } closure)
                continue;
            Func<string>? getter = null;
            Action<string>? setter = null;
            // Use captured int bounds when present.
            int? maxLimit = null;
            int? minLimit = null;
            foreach (FieldInfo field in closure.GetType().GetFields(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
                if (field.FieldType == typeof(Func<string>))
                    getter ??= field.GetValue(closure) as Func<string>;
                else if (field.FieldType == typeof(Action<string>))
                    setter ??= field.GetValue(closure) as Action<string>;
                else if (field.FieldType == typeof(int)) {
                    if (field.Name == "maxValueLength") maxLimit = (int)field.GetValue(closure)!;
                    else if (field.Name == "minValueLength") minLimit = (int)field.GetValue(closure)!;
                }
            }
            if (getter is null || setter is null) continue;
            string value;
            try {
                value = getter() ?? "";
            } catch {
                continue;
            }
            if (!LabelCarriesValue(button.Label, value)) continue;
            string displayName = DisplayNameFromLabel(button.Label, value);
            Action<string> apply = setter;
            int maxLength = maxLimit is > 0 ? maxLimit.Value : TextEditBuffer.UnboundedLength;
            int minLength = Math.Clamp(minLimit ?? 0, 0, maxLength);
            stringSettings[button] = new StringSettingEntry(displayName, button,
                () => value,
                newValue => {
                    apply(newValue);
                    value = newValue;
                    button.Label = Relabel(button.Label, displayName, newValue);
                },
                minLength, maxLength);
        }
    }

    private static bool LabelStartsWith(string label, string name) =>
        label.StartsWith(name + ": ", StringComparison.Ordinal)
        || label.StartsWith(name + "：", StringComparison.Ordinal)
        || string.Equals(label, name, StringComparison.Ordinal);

    private static bool LabelCarriesValue(string label, string value) {
        // An empty value matches only a bare "name:" prefix.
        if (value.Length == 0) {
            string trimmed = label.TrimEnd();
            return trimmed.EndsWith(':') || trimmed.EndsWith('：');
        }
        if (label.EndsWith(value, StringComparison.Ordinal)) return true;
        const int truncationLength = 24;
        if (value.Length <= truncationLength) return false;
        return label.EndsWith(value[..truncationLength] + "...", StringComparison.Ordinal);
    }

    private static bool MetadataMatches(EverestModule module, string title) {
        string? name = module.Metadata?.Name;
        if (string.IsNullOrEmpty(name)) return false;
        return string.Equals(name, title, StringComparison.Ordinal)
            || title.StartsWith(name, StringComparison.Ordinal)
            || name.StartsWith(title, StringComparison.Ordinal);
    }

    /// <summary>Resolves the module behind a tab title; exact names win over prefixes.</summary>
    private static EverestModule? FindModuleForTitle(string title) {
        EverestModule? exact = Everest.Modules.FirstOrDefault(candidate =>
            string.Equals(candidate.Metadata?.Name, title, StringComparison.Ordinal));
        if (exact is not null) return exact;
        EverestModule? unique = null;
        foreach (EverestModule candidate in Everest.Modules) {
            if (!MetadataMatches(candidate, title)) continue;
            if (unique is not null) return null;
            unique = candidate;
        }
        return unique;
    }

    private static string SpacedPascalCase(string value) {
        System.Text.StringBuilder builder = new();
        for (int index = 0; index < value.Length; index++) {
            char character = value[index];
            if (index > 0 && char.IsUpper(character) && char.IsLower(value[index - 1]))
                builder.Append(' ');
            builder.Append(character);
        }
        return builder.ToString();
    }

    private void IndexSourceItems() {
        foreach (ModTab tab in sourceTabs) {
            int favoriteOrdinal = 0;
            foreach (TextMenu.Item item in tab.Items) {
                itemOwners[item] = tab;
                if (!CanFavorite(item)) continue;
                favoriteKeys[item] = $"{tab.Id}|item:{favoriteOrdinal}";
                favoriteOrdinal++;
            }
        }
    }

    private void RebuildTabs(string? preferredTabId = null, TextMenu.Item? preferredItem = null) {
        string? restoreId = preferredTabId;
        if (restoreId is null && tabs.Count > 0 && selectedTab >= 0 && selectedTab < tabs.Count)
            restoreId = tabs[selectedTab].Id;

        tabs.Clear();
        List<TextMenu.Item> favorites = favoriteKeys
            .Where(pair => IsFavorite(pair.Key))
            .Select(pair => pair.Key)
            .ToList();
        if (favorites.Count > 0) {
            tabs.Add(new ModTab("__favorites",
                UiText.Get("microblocks_qol_modoptions_favorites", "收藏的选项"), "", favorites,
                pinnable: false));
        }
        tabs.AddRange(sourceTabs.Where(IsPinned));
        tabs.AddRange(sourceTabs.Where(tab => !IsPinned(tab)));

        selectedTab = restoreId is null ? 0 : tabs.FindIndex(tab => tab.Id == restoreId);
        if (selectedTab < 0) selectedTab = 0;
        if (preferredItem is not null && tabs.Count > 0)
            tabs[selectedTab].Selection = menu?.IndexOf(preferredItem) ?? -1;
    }

    private static string PersistentTabId(string title, int occurrence) =>
        $"mod:{Uri.EscapeDataString(title)}:{occurrence}";

    private bool IsPinned(ModTab tab) => tab.Pinnable
        && MicroblocksQolUtilsModule.Settings.PinnedModOptionsTabs.Contains(tab.Id,
            StringComparer.Ordinal);

    private bool IsFavorite(TextMenu.Item item) => favoriteKeys.TryGetValue(item, out string? key)
        && MicroblocksQolUtilsModule.Settings.FavoriteModOptionsItems.Contains(key,
            StringComparer.Ordinal);

    private static bool CanFavorite(TextMenu.Item item) =>
        item is not TextMenu.SubHeader
        && !IsDescriptionItem(item)
        && item.Selectable;

    private ModTab SourceTabFor(TextMenu.Item item, ModTab fallback) =>
        itemOwners.GetValueOrDefault(item) ?? fallback;

    private void ToggleTabPin(ModTab tab) {
        if (!tab.Pinnable) return;
        List<string> pinned = MicroblocksQolUtilsModule.Settings.PinnedModOptionsTabs;
        bool remove = pinned.RemoveAll(id => string.Equals(id, tab.Id, StringComparison.Ordinal)) > 0;
        if (!remove) pinned.Add(tab.Id);
        RebuildTabs(tab.Id);
        ApplyTabVisibility();
        EnsureTabVisible(ModOptionsLayout.Create(0f));
        Audio.Play(remove ? "event:/ui/main/button_toggle_off" : "event:/ui/main/button_toggle_on");
    }

    private void ToggleFavorite(TextMenu.Item item) {
        if (!favoriteKeys.TryGetValue(item, out string? key)) return;
        List<string> favorites = MicroblocksQolUtilsModule.Settings.FavoriteModOptionsItems;
        bool remove = favorites.RemoveAll(value => string.Equals(value, key, StringComparison.Ordinal)) > 0;
        if (!remove) favorites.Add(key);

        string currentTabId = tabs[selectedTab].Id;
        string sourceTabId = SourceTabFor(item, tabs[selectedTab]).Id;
        string destination = currentTabId == "__favorites" && remove
            ? "__favorites"
            : currentTabId;
        RebuildTabs(destination, remove ? null : item);
        if (tabs[selectedTab].Id != destination && currentTabId == "__favorites" && remove) {
            tabSearch.SetText("");
            RebuildTabs(sourceTabId, item);
        }
        rowScroll.Reset();
        ApplyTabVisibility();
        EnsureSelectionVisible(ModOptionsLayout.Create(0f));
        Audio.Play(remove ? "event:/ui/main/button_toggle_off" : "event:/ui/main/button_toggle_on");
    }

    private void AttachMenu() {
        if (menu is null || Scene is null || menu.Scene is not null) return;
        Scene.Add(menu);
    }

    private void DetachMenu() {
        if (menu is null) return;
        CloseDescriptionOverlay(playSound: false);
        CloseSubpage(playSound: false);
        if (menu.Scene is not null) menu.RemoveSelf();
        menu = null;
    }

    private static bool TrySplitModuleHeader(string value, out string title, out string version) {
        const string marker = " | v.";
        int markerIndex = value.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex <= 0 || markerIndex + marker.Length >= value.Length) {
            title = "";
            version = "";
            return false;
        }
        title = value[..markerIndex].Trim();
        version = "v." + value[(markerIndex + marker.Length)..].Trim();
        return title.Length > 0;
    }

    private static bool IsEverestHeaderImage(TextMenu.Item item) =>
        item.GetType().Name.Contains("HeaderImage", StringComparison.Ordinal);
}
