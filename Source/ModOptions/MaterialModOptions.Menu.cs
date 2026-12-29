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
        pendingMenuRebuild = false;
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

    private void IndexStringSettings() {
        foreach (ModTab tab in sourceTabs) {
            if (!tab.Pinnable) continue;
            IndexModuleStringProperties(tab);
            IndexManualStringButtons(EnumerateButtons(tab.Items));
        }
    }

    /// <summary>Maps top-level string-setting buttons to their property and bounds.</summary>
    private void IndexModuleStringProperties(ModTab tab) {
        EverestModule? module = FindModuleForTitle(tab.Title);
        Type? type = module?.SettingsType;
        object? settings = module?._Settings;
        if (type is null || settings is null) return;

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

            // Missing limit attributes mean unbounded / no minimum.
            int maxLength = property.GetCustomAttribute<SettingMaxLengthAttribute>() is { } maxLimit
                && maxLimit.Max > 0
                ? maxLimit.Max
                : TextEditBuffer.UnboundedLength;
            // Keep the minimum within the effective maximum so the text remains valid.
            int minLength = Math.Clamp(
                property.GetCustomAttribute<SettingMinLengthAttribute>()?.Min ?? 0, 0, maxLength);
            stringSettings[button] = new StringSettingEntry(name, button,
                () => OptionBindingRules.ReadPropertyString(property, settings),
                value => {
                    property.SetValue(settings, value);
                    button.Label = Relabel(button.Label, name, value);
                },
                minLength, maxLength, null);
        }
    }

    private static IEnumerable<TextMenu.Button> EnumerateButtons(IEnumerable<TextMenu.Item> items) {
        foreach (TextMenu.Item item in items) {
            if (item is TextMenu.Button button) yield return button;
            if (item is TextMenuExt.SubMenu submenu) {
                foreach (TextMenu.Button nested in EnumerateButtons(submenu.Items))
                    yield return nested;
            } else if (item is TextMenuExt.OptionSubMenu optionSubMenu) {
                foreach (Tuple<string, List<TextMenu.Item>> menu in optionSubMenu.Menus)
                    foreach (TextMenu.Button nested in EnumerateButtons(menu.Item2))
                        yield return nested;
            }
        }
    }

    /// <summary>Recognises hand-built string buttons by their captured closures.</summary>
    private void IndexManualStringButtons(IEnumerable<TextMenu.Button> buttons) {
        foreach (TextMenu.Button button in buttons) {
            if (stringSettings.ContainsKey(button) || button.OnPressed?.Target is not { } closure)
                continue;
            if (TryIndexClosurePropertyButton(button, closure)) continue;
            if (TryIndexCallbackButton(button, closure)) continue;
            IndexFuncStringButton(button, closure);
        }
    }

    private bool TryIndexClosurePropertyButton(TextMenu.Button button, object closure) {
        int? maxLimit = null;
        int? minLimit = null;
        if (!OptionBindingRules.TryFindPropertyBinding(closure, out PropertyInfo? property,
                out object? target, ref maxLimit, ref minLimit))
            return false;
        string value = OptionBindingRules.ReadPropertyString(property!, target!);
        if (!OptionBindingRules.LabelCarriesValue(button.Label, value)) return false;
        string displayName = DisplayNameFromLabel(button.Label, value);
        int maxLength = maxLimit is > 0 ? maxLimit.Value : TextEditBuffer.UnboundedLength;
        int minLength = Math.Clamp(minLimit ?? 0, 0, maxLength);
        PropertyInfo boundProperty = property!;
        object boundTarget = target!;
        stringSettings[button] = new StringSettingEntry(displayName, button,
            () => OptionBindingRules.ReadPropertyString(boundProperty, boundTarget),
            newValue => {
                boundProperty.SetValue(boundTarget, newValue);
                button.Label = Relabel(button.Label, displayName, newValue);
            },
            minLength, maxLength, null);
        return true;
    }

    private bool TryIndexCallbackButton(TextMenu.Button button, object closure) {
        if (!OptionBindingRules.TryResolveCallbackBinding(closure, button.Label,
                out MethodInfo? applyMethod, out FieldInfo? valueField, out MethodInfo? exitMethod,
                out int? maxLimit, out int? minLimit))
            return false;
        FieldInfo boundField = valueField!;
        string value = OptionBindingRules.ReadStringField(boundField, closure);
        string displayName = DisplayNameFromLabel(button.Label, value);
        Action<string> apply;
        Action<bool> exit;
        try {
            apply = (Action<string>)Delegate.CreateDelegate(
                typeof(Action<string>), closure, applyMethod!);
            exit = (Action<bool>)Delegate.CreateDelegate(
                typeof(Action<bool>), closure, exitMethod!);
        } catch {
            return false;
        }
        int maxLength = maxLimit is > 0 ? maxLimit.Value : TextEditBuffer.UnboundedLength;
        int minLength = Math.Clamp(minLimit ?? 0, 0, maxLength);
        stringSettings[button] = new StringSettingEntry(displayName, button,
            () => OptionBindingRules.ReadStringField(boundField, closure),
            newValue => {
                string previous = OptionBindingRules.ReadStringField(boundField, closure);
                apply(newValue);
                button.Label = Relabel(button.Label, displayName, newValue);
                if (!string.Equals(previous, newValue, StringComparison.Ordinal))
                    pendingMenuRebuild = true;
            },
            minLength, maxLength, exit);
        return true;
    }

    private void RebuildMenuPreservingState() {
        if (menu is null || tabs.Count == 0) return;
        int tabIndex = Math.Clamp(selectedTab, 0, tabs.Count - 1);
        string currentTabId = tabs[tabIndex].Id;
        List<SubpageFrameSnapshot>? frames = CaptureSubpageFrames();
        int rootOrdinal = -1;
        string? rootLabel = null;
        float rootScroll = 0f;
        if (frames is null) {
            ModTab tab = tabs[tabIndex];
            if (menu.Current is { } current) {
                rootOrdinal = tab.Items.IndexOf(current);
                if (TryGetLabel(current, out string label)) rootLabel = label;
            }
            rootScroll = rowScroll.Offset;
        }
        CancelSliderDrag();
        CloseDropdown(playSound: false);
        BuildMenu(pauseLevel is not null);
        AttachMenu();
        int restoredTab = tabs.FindIndex(tab => tab.Id == currentTabId);
        selectedTab = restoredTab >= 0 ? restoredTab : 0;
        ApplyTabVisibility(invokeSelectionCallbacks: false);
        EnsureTabVisible(ModOptionsLayout.Create(0f));
        if (frames is { Count: > 0 }) {
            RestoreSubpageFrames(frames);
            if (menu is not null && subpageStack.Count > 0) {
                int index = menu.IndexOf(subpageStack[0].Container);
                if (index >= 0) {
                    menu.Selection = index;
                    tabs[selectedTab].Selection = index;
                    menu.Items[index].OnEnter?.Invoke();
                }
                RevealSubpageDescriptions();
            }
            return;
        }
        if (menu is not null) {
            int restoredIndex = FindRestoredRootIndex(rootLabel, rootOrdinal);
            if (restoredIndex >= 0) {
                menu.Selection = restoredIndex;
                tabs[selectedTab].Selection = restoredIndex;
                menu.Items[restoredIndex].OnEnter?.Invoke();
            }
        }
        rowScroll.Restore(rootScroll);
        EnsureSelectionVisible(ModOptionsLayout.Create(0f));
    }

    private int FindRestoredRootIndex(string? label, int ordinal) {
        if (menu is null || tabs.Count == 0) return -1;
        IReadOnlyList<TextMenu.Item> items = tabs[selectedTab].Items;
        if (ordinal >= 0 && ordinal < items.Count) {
            TextMenu.Item ordinalItem = items[ordinal];
            if (label is null
                || (TryGetLabel(ordinalItem, out string ordinalLabel)
                    && string.Equals(ordinalLabel, label, StringComparison.Ordinal))) {
                int index = menu.IndexOf(ordinalItem);
                if (index >= 0 && CanSelect(ordinalItem)) return index;
            }
        }
        if (label is not null) {
            int bestIndex = -1;
            int bestDistance = int.MaxValue;
            int bestPosition = -1;
            for (int position = 0; position < items.Count; position++) {
                TextMenu.Item candidate = items[position];
                if (!TryGetLabel(candidate, out string candidateLabel)
                    || !string.Equals(candidateLabel, label, StringComparison.Ordinal)) continue;
                int index = menu.IndexOf(candidate);
                if (index < 0 || !CanSelect(candidate)) continue;
                int distance = ordinal >= 0 ? Math.Abs(position - ordinal) : position;
                if (distance < bestDistance
                    || (distance == bestDistance && position > bestPosition)) {
                    bestDistance = distance;
                    bestIndex = index;
                    bestPosition = position;
                }
            }
            if (bestIndex >= 0) return bestIndex;
        }
        if (ordinal < 0 || ordinal >= items.Count) return -1;
        int fallback = menu.IndexOf(items[ordinal]);
        return fallback >= 0 && CanSelect(items[ordinal]) ? fallback : -1;
    }

    private void RevealSubpageDescriptions() {
        for (int index = 0; index < subpageStack.Count; index++) {
            if (SubpageEntryDescription(index) is { } description)
                SetDescriptionVisibleNow(description);
        }
    }

    private void IndexFuncStringButton(TextMenu.Button button, object closure) {
        Func<string>? getter = null;
        Action<string>? setter = null;
        int? maxLimit = null;
        int? minLimit = null;
        foreach (FieldInfo field in closure.GetType().GetFields(
            OptionBindingRules.AllInstanceFields)) {
            if (field.FieldType == typeof(Func<string>))
                getter ??= field.GetValue(closure) as Func<string>;
            else if (field.FieldType == typeof(Action<string>))
                setter ??= field.GetValue(closure) as Action<string>;
            else if (field.FieldType == typeof(int)) {
                if (field.Name == "maxValueLength") maxLimit = (int)field.GetValue(closure)!;
                else if (field.Name == "minValueLength") minLimit = (int)field.GetValue(closure)!;
            }
        }
        if (getter is null || setter is null) return;
        Func<string> read = getter;
        string ReadValue() {
            try {
                return read() ?? "";
            } catch {
                return "";
            }
        }
        string value = ReadValue();
        if (!OptionBindingRules.LabelCarriesValue(button.Label, value)) return;
        string displayName = DisplayNameFromLabel(button.Label, value);
        Action<string> apply = setter;
        int maxLength = maxLimit is > 0 ? maxLimit.Value : TextEditBuffer.UnboundedLength;
        int minLength = Math.Clamp(minLimit ?? 0, 0, maxLength);
        stringSettings[button] = new StringSettingEntry(displayName, button,
            ReadValue,
            newValue => {
                apply(newValue);
                button.Label = Relabel(button.Label, displayName, newValue);
            },
            minLength, maxLength, null);
    }

    private static bool LabelStartsWith(string label, string name) =>
        label.StartsWith(name + ": ", StringComparison.Ordinal)
        || label.StartsWith(name + "：", StringComparison.Ordinal)
        || string.Equals(label, name, StringComparison.Ordinal);

    /// <summary>Resolves the module behind a tab title; exact names win over prefixes.</summary>
    private static EverestModule? FindModuleForTitle(string title) {
        string normalizedTitle = OptionBindingRules.NormalizeModName(title);
        if (normalizedTitle.Length == 0) return null;
        List<(EverestModule Module, string Name)> modules = [];
        foreach (EverestModule candidate in Everest.Modules) {
            string? name = candidate.Metadata?.Name;
            if (string.IsNullOrEmpty(name)) continue;
            string normalizedName = OptionBindingRules.NormalizeModName(name);
            if (normalizedName.Length == 0) continue;
            modules.Add((candidate, normalizedName));
        }
        foreach ((EverestModule module, string name) in modules) {
            if (string.Equals(name, normalizedTitle, StringComparison.Ordinal)) return module;
        }
        EverestModule? unique = null;
        foreach ((EverestModule module, string name) in modules) {
            if (!name.StartsWith(normalizedTitle, StringComparison.Ordinal)
                && !normalizedTitle.StartsWith(name, StringComparison.Ordinal)) continue;
            if (unique is not null) return null;
            unique = module;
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
