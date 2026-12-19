using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Celeste.Mod.Core;
using Celeste.Mod.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;
using MonoMod.RuntimeDetour;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Material replacement for Everest's module options page.</summary>
public sealed class MaterialModOptions : Oui, IMaterialAcrylicPage, IMaterialAcrylicOverlay, IMaterialCursorOverlay {
    private const float ScreenWidth = 1920f;
    private const float ScreenHeight = 1080f;
    private const float TabHeight = MaterialSplitPageLayout.TabHeight;
    private const float TabGap = MaterialSplitPageLayout.TabGap;
    private const float RowGap = 10f;
    private const float StandardRowHeight = 78f;
    private const float DescribedTitleHeight = 48f;
    private const float DescriptionLineHeight = 28f;
    private const float DescriptionScale = 0.32f;
    private const float DescriptionTopPadding = 8f;
    private const float DescriptionBottomPadding = 8f;
    private const float RowTextOffset = 58f;
    // Error text uses a lighter tone than the border.
    private static readonly Color ErrorTextColor = new(255, 180, 171);
    private static readonly Color PaletteSeed = new(126, 99, 184);
    private const float DropdownItemHeight = 46f;
    private const int DropdownMaxVisibleItems = 8;
    private const int SearchTextLimit = 80;
    private const float CompositePopupHorizontalPadding = 48f;
    private const float CompositePopupDescriptionGap = 14f;
    // Rate-limit the tick audio when adjusting slider.
    private const float SliderAudioInterval = 0.08f;

    private static readonly string[] TabIconPool = [
        "bolt", "layers", "map", "route", "sports_esports", "timer", "visibility",
        "replay", "memory", "analytics", "dashboard", "notifications", "group",
        "deployed_code", "list_alt", "blur_on", "keyboard", "toggle_on", "schedule", "speed"
    ];

    private static readonly Color[] TabAccentSeeds = [
        new Color(126, 99, 184),
        new Color(53, 132, 228),
        new Color(34, 157, 144),
        new Color(84, 148, 96),
        new Color(217, 137, 45),
        new Color(210, 90, 112),
        new Color(154, 103, 196),
        new Color(49, 151, 181)
    ];

    private static Hook? gotoRoutineHook;
    private static bool hookFailed;
    private static readonly FieldInfo? textMenuWidthField = typeof(TextMenu).GetField("width",
        BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly ConditionalWeakTable<TextMenu.Item, OptionMetadata> optionMetadata = new();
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

    private readonly List<ModTab> tabs = [];
    private readonly List<ModTab> sourceTabs = [];
    private readonly Dictionary<TextMenu.Item, bool> naturalVisibility = [];
    private readonly Dictionary<TextMenu.Item, ModTab> itemOwners = [];
    private readonly Dictionary<TextMenu.Item, string> favoriteKeys = [];
    private readonly MaterialScrollController tabScroll = new();
    private readonly MaterialScrollController rowScroll = new();
    private readonly MaterialScrollController compositePopupScroll = new();
    private readonly MaterialScrollViewport tabViewport = new("mqol-mod-options-tabs");
    private readonly MaterialScrollViewport rowViewport = new("mqol-mod-options-rows");
    private readonly MaterialScrollViewport compositePopupViewport = new("mqol-mod-options-composite-popup");
    private readonly MaterialMotionController motion = new();

    private TextMenu? menu;
    private Level? pauseLevel;
    private int pauseReturnIndex;
    private bool pauseMinimal;
    private bool oldAllowHudHide;
    private int selectedTab;
    private float ease;
    private bool display;
    private float inputDelay;
    internal bool AcceptsTouch => Visible && Active && display && inputDelay <= 0 && ease > 0.99f
        && (pauseLevel is not null || Selected && Focused);
    private string TouchContext => $"mods:{selectedTab}:{tabSearch.Text}:{settingSearch.Text}:{IdentityHash(dropdownItem)}:{CompositeTouchKey()}";
    private CloseDestination closeDestination;
    private bool saveStarted;
    private string? savedTabId;
    private int savedItemOrdinal = -1;
    private TextMenu.Item? dropdownItem;
    private TextMenu.Item? compositePopupItem;
    private PopupDescriptionLayout? popupDescriptionLayout;
    private TextMenu.Item? draggedSlider;
    private int keyboardSliderDirection;
    private float keyboardSliderHold;
    private float keyboardSliderAccumulator;
    private float sliderAudioCooldown;
    private int dropdownHighlight;
    private int dropdownFirstVisible;
    private readonly TextEditBuffer tabSearch = new("", SearchTextLimit);
    private readonly TextEditBuffer settingSearch = new("", SearchTextLimit);
    private readonly TextKeyRepeat searchLeftRepeat = new();
    private readonly TextKeyRepeat searchRightRepeat = new();
    private readonly TextCaretBlink searchBlink = new();
    private string imeText = "";
    private SearchTarget searchTarget;
    private bool configOverlayOpen;
    private readonly List<Entity> externalOverlays = [];
    private readonly List<(Entity Entity, bool Visible)> hiddenOverlays = [];
    private readonly Dictionary<TextMenu.Item, StringSettingEntry> stringSettings = [];
    private TextEntryOverlay? textEntry;
    private StringSettingEntry? inlineEditing;
    private TextEditBuffer? inlineText;
    private string inlineIme = "";
    private bool inlineInputSubscribed;
    // Submit error for the inline edit.
    private TextEditError? inlineError;
    private readonly TextCaretBlink inlineBlink = new();
    private readonly TextKeyRepeat inlineLeftRepeat = new();
    private readonly TextKeyRepeat inlineRightRepeat = new();
    // The click that ends an inline edit only moves the highlight; it does not activate the row.
    private bool skipClickAfterInlineExit;

    public bool SuppressNormalRender { get; set; }

    internal static MaterialModOptions? ActivePage {
        get {
            if (Engine.Scene is not Overworld overworld) return null;
            MaterialModOptions? page = overworld.Current as MaterialModOptions
                ?? overworld.Next as MaterialModOptions;
            // The text prompt is a foreground entity, so keep the normal render path.
            return page is { Visible: true, textEntry: null } ? page : null;
        }
    }

    internal static MaterialModOptions? ActiveLevelPage =>
        activeLevelPage is { Visible: true } ? activeLevelPage : null;

    private static MaterialModOptions? activeLevelPage;

    public MaterialModOptions() {
        Tag = Tags.HUD | Tags.PauseUpdate | Tags.TransitionUpdate;
    }

    private MaterialModOptions(Level level, int returnIndex, bool minimal, bool allowHudHide) : this() {
        pauseLevel = level;
        pauseReturnIndex = returnIndex;
        pauseMinimal = minimal;
        oldAllowHudHide = allowHudHide;
        Depth = -2_000_000;
    }

    public static void Load() {
        Everest.Events.Level.OnCreatePauseMenuButtons += ReplacePauseMenuButton;
        if (gotoRoutineHook is not null || hookFailed) return;
        try {
            MethodInfo method = typeof(Overworld).GetMethod(
                "GotoRoutine",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new MissingMethodException(typeof(Overworld).FullName, "GotoRoutine");
            gotoRoutineHook = new Hook(method, (GotoRoutineDetour)DetourGotoRoutine);
        } catch (Exception exception) {
            hookFailed = true;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialModOptions");
        }
    }

    public static void Unload() {
        Everest.Events.Level.OnCreatePauseMenuButtons -= ReplacePauseMenuButton;
        activeLevelPage = null;
        gotoRoutineHook?.Dispose();
        gotoRoutineHook = null;
        hookFailed = false;
    }

    public override bool IsStart(Overworld overworld, Overworld.StartMode start) => false;

    public override IEnumerator Enter(Oui from) {
        Visible = true;
        display = true;
        ease = 0f;
        inputDelay = 0.18f;
        closeDestination = CloseDestination.None;
        saveStarted = false;
        BuildMenu(inGame: false);
        AttachMenu();
        RestoreTab(from is OuiModOptions.ISubmenu);
        Audio.Play("event:/ui/main/whoosh_large_in");
        yield return null;
    }

    public override IEnumerator Leave(Oui next) {
        display = false;
        SetSearchTarget(SearchTarget.None);
        if (inlineEditing is not null) CommitInlineEdit();
        CloseTextEntry();
        if (menu is not null) menu.Focused = false;
        SaveTabState();
        for (float timer = 0f; timer < 0.16f; timer += Engine.RawDeltaTime) yield return null;
        yield return Everest.SaveSettings();
        DetachMenu();
        Visible = false;
    }

    public override void Added(Scene scene) {
        base.Added(scene);
        if (pauseLevel is null) return;
        activeLevelPage = this;
        Visible = true;
        display = true;
        ease = 0f;
        inputDelay = 0.18f;
        BuildMenu(inGame: true);
        AttachMenu();
        RestoreTab(restoreSaved: false);
    }

    public override void Removed(Scene scene) {
        if (ReferenceEquals(activeLevelPage, this)) activeLevelPage = null;
        SetSearchTarget(SearchTarget.None);
        EndInlineEdit();
        CloseTextEntry();
        DetachMenu();
        if (pauseLevel is not null) pauseLevel.AllowHudHide = oldAllowHudHide;
        tabViewport.Dispose();
        rowViewport.Dispose();
        compositePopupViewport.Dispose();
        motion.Dispose();
        base.Removed(scene);
    }

    public override void Update() {
        MaterialTouch.BeginUpdate(this);
        base.Update();
        RefreshExternalOverlays();
        ModOptionsLayout layout = ModOptionsLayout.Create(1f - Ease.CubeOut(ease));
        tabScroll.Update(MaxTabScroll(layout));
        rowScroll.Update(MaxRowScroll(layout));
        compositePopupScroll.Update(MaxCompositePopupScroll(layout));
        ease = Calc.Approach(ease, display ? 1f : 0f, Engine.RawDeltaTime * 7.5f);
        inputDelay -= Engine.RawDeltaTime;
        sliderAudioCooldown = Math.Max(0f, sliderAudioCooldown - Engine.RawDeltaTime);
        inlineBlink.Advance(Engine.RawDeltaTime);
        searchBlink.Advance(Engine.RawDeltaTime);
        if (!MaterialTouch.CheckLeftButton) skipClickAfterInlineExit = false;
        UpdateInteractions(layout);

        if (!display) {
            CancelSliderDrag();
            if (pauseLevel is not null && ease <= 0.001f && !saveStarted) {
                saveStarted = true;
                Add(new Coroutine(SaveAndFinishPause()));
            }
            return;
        }

        if (menu is null) {
            CancelSliderDrag();
            return;
        }
        if (configOverlayOpen) {
            // The key/button config screen owns input while it is open.
            CancelSliderDrag();
            menu.Focused = false;
            return;
        }
        if (textEntry is { Scene: null }) textEntry = null;
        if (textEntry is not null) {
            // The text prompt owns input now.
            menu.Focused = false;
            return;
        }
        if (inlineEditing is not null) {
            if (UpdateInlineEdit(layout)) {
                menu.Focused = false;
                return;
            }
            // Handle the closing click below so the highlight follows the pointer this frame.
            skipClickAfterInlineExit = true;
        }
        bool acceptsInput = pauseLevel is not null || Selected && Focused;
        if (compositePopupItem is not null) {
            CancelSliderDrag();
            menu.Focused = false;
            if (!acceptsInput || inputDelay > 0f) {
                UpdateMenuWithoutCompositeInput();
                return;
            }
            UpdateCompositePopup(layout);
            return;
        }
        if (acceptsInput && inputDelay <= 0f && dropdownItem is null
            && !skipClickAfterInlineExit && UpdateSearchInput(layout)) {
            CancelSliderDrag();
            menu.Focused = false;
            menu.Update();
            CaptureNaturalVisibility();
            ApplyTabVisibility(invokeSelectionCallbacks: false);
            return;
        }
        menu.Focused = searchTarget == SearchTarget.None;
        if (!menu.Focused) {
            CancelSliderDrag();
            menu.Update();
            CaptureNaturalVisibility();
            ApplyTabVisibility(invokeSelectionCallbacks: false);
            return;
        }
        if (!acceptsInput || inputDelay > 0f) {
            CancelSliderDrag();
            menu.Focused = false;
            menu.Update();
            menu.Focused = true;
            CaptureNaturalVisibility();
            ApplyTabVisibility(invokeSelectionCallbacks: false);
            return;
        }

        if (dropdownItem is not null) {
            CancelSliderDrag();
            UpdateDropdown(layout);
            return;
        }

        if (Input.Pause.Pressed && pauseLevel is not null) {
            BeginClose(CloseDestination.Game);
            return;
        }
        if (Input.MenuCancel.Pressed || Input.ESC.Pressed || MInput.Keyboard.Pressed(Keys.Escape)) {
            if (pauseLevel is null) {
                Audio.Play("event:/ui/main/button_back");
                Overworld.Goto<OuiMainMenu>();
            } else {
                BeginClose(CloseDestination.PauseMenu);
            }
            return;
        }

        if (MaterialTabNavigation.TryGetShiftVerticalDirection(out int tabDirection)) {
            MoveTab(tabDirection);
            return;
        }

        bool control = MInput.Keyboard.Check(Keys.LeftControl, Keys.RightControl);
        if (control && MInput.Keyboard.Pressed(Keys.P)) {
            ToggleTabPin(tabs[selectedTab]);
            return;
        }
        if (control && MInput.Keyboard.Pressed(Keys.D)
            && menu.Current is { } favoriteCandidate
            && CanFavorite(favoriteCandidate)) {
            ToggleFavorite(favoriteCandidate);
            return;
        }

        if ((Input.MenuConfirm.Pressed
                || MInput.Keyboard.Pressed(Keys.Enter)
                || MInput.Keyboard.Pressed(Keys.Space))
            && menu.Current is { } composite
            && IsCompositeMenu(composite)) {
            OpenCompositePopup(composite);
            return;
        }

        if ((Input.MenuConfirm.Pressed
                || MInput.Keyboard.Pressed(Keys.Enter)
                || MInput.Keyboard.Pressed(Keys.Space))
            && menu.Current is { } current
            && TryGetOption(current, out OptionSnapshot option)) {
            if (option.Kind == OptionKind.Switch) {
                SetOptionIndex(current, option.Index == 0 ? 1 : 0);
                return;
            }
            if (option.Kind == OptionKind.Dropdown) {
                OpenDropdown(current, option);
                return;
            }
        }

        if ((Input.MenuConfirm.Pressed
                || MInput.Keyboard.Pressed(Keys.Enter)
                || MInput.Keyboard.Pressed(Keys.Space))
            && menu.Current is { Disabled: false } stringItem
            && TryGetStringSetting(stringItem, out StringSettingEntry? stringSetting)) {
            // Gamepad input opens the QWERTY prompt; keyboard and mouse edit in place.
            OpenStringEditor(stringSetting!,
                allowGameKeyboard: Input.MenuConfirm.Pressed
                    && !MInput.Keyboard.Pressed(Keys.Enter)
                    && !MInput.Keyboard.Pressed(Keys.Space));
            return;
        }

        bool rangeHandled = HandleRangeKeyboard();
        UpdateMouse(layout);
        int previousSelection = menu.Selection;
        if (rangeHandled) menu.Focused = false;
        if (menu.Current is TextMenuExt.OptionSubMenu) {
            ConsumeCompositeButton(Input.MenuLeft);
            ConsumeCompositeButton(Input.MenuRight);
        }
        menu.Update();
        if (rangeHandled) menu.Focused = true;
        if (menu.Current is { } expanded && IsCompositeMenu(expanded) && IsExpandedComposite(expanded)) {
            AdoptCompositePopup(expanded);
            return;
        }
        CaptureNaturalVisibility();
        ApplyTabVisibility(invokeSelectionCallbacks: false);
        if (menu.Selection != previousSelection) EnsureSelectionVisible(layout);
    }

    public override void Render() {
        if (SuppressNormalRender) return;
        RenderMaterialContent(acrylicActive: false);
    }

    public void RenderMaterialContent(bool acrylicActive) {
        if (!Visible || ease <= 0f || menu is null) return;
        float alpha = Ease.CubeOut(ease);
        ModOptionsLayout layout = ModOptionsLayout.Create(1f - alpha);
        MaterialPalette palette = MaterialPalette.FromSeed(PaletteSeed);
        Draw.Rect(0f, 0f, ScreenWidth, ScreenHeight, palette.Scrim * (0.90f * alpha));

        MaterialSplitPageChrome.RenderHeader(layout.Header, "extension",
            UiText("microblocks_qol_modoptions_title", "模组设置"), palette, alpha);
        int shownTabs = FilteredTabIndices().Count;
        string tabCount = shownTabs == tabs.Count ? tabs.Count.ToString() : $"{shownTabs}/{tabs.Count}";
        MaterialUiKit.Text($"{tabCount} {UiText("microblocks_qol_modoptions_tabs", "个分类")}",
            new Vector2(layout.Header.Right, layout.Header.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Caption, palette.OnSurfaceVariant, alpha, scaleOverride: 0.29f);

        RenderTabs(layout, palette, alpha);
        RenderRows(layout, palette, alpha);
        if (dropdownItem is not null) RenderDropdown(layout, palette, alpha);
        if (compositePopupItem is not null) RenderCompositePopup(layout, palette, alpha);
    }

    void IMaterialCursorOverlay.RenderCursorOverlay() {
        if (!Visible || ease <= 0f || menu is null || textEntry is not null) return;
        float alpha = Ease.CubeOut(ease);
        MaterialPalette palette = MaterialPalette.FromSeed(PaletteSeed);
        MaterialUiKit.Cursor(MaterialTouch.Position, palette, alpha);
    }

    private void BuildMenu(bool inGame) {
        DetachMenu();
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
                UiText("microblocks_qol_modoptions_status", "状态"), "", leading, pinnable: false));
        } else {
            foreach (TextMenu.Item item in leading) naturalVisibility[item] = false;
        }
        if (sourceTabs.Count == 0) {
            sourceTabs.Add(new ModTab("__empty",
                UiText("microblocks_qol_modoptions_empty", "没有可用设置"), "", [], pinnable: false));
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
                name = (Dialog.Has(name) ? Dialog.Clean(name) : null)
                    ?? SpacedPascalCase(property.Name);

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
                UiText("microblocks_qol_modoptions_favorites", "收藏的选项"), "", favorites,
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
        && item is not TextMenuExt.EaseInSubHeaderExt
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
        CloseCompositePopup(playSound: false);
        if (menu.Scene is not null) menu.RemoveSelf();
        menu = null;
    }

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
        if (inlineEditing is not null) EndInlineEdit();
        CloseDropdown(playSound: false);
        CloseCompositePopup(playSound: false);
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
            UiTextFormat("microblocks_qol_modoptions_error_min_length", "至少需要 {0} 个字符"),
            error.MinLength),
        { Kind: TextEditErrorKind.SaveFailed } => UiText("microblocks_qol_modoptions_error_save", "保存失败"),
        _ => null
    };

    private void CancelInlineEdit() {
        EndInlineEdit();
        Audio.Play("event:/ui/main/button_back");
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
        if (menu is not null) menu.Focused = searchTarget == SearchTarget.None;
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

    private static void SetTextInputRectangle(MaterialRect rect) {
        float xScale = Engine.ViewWidth / ScreenWidth;
        float yScale = Engine.ViewHeight / ScreenHeight;
        TextInputEXT.SetInputRectangle(new Rectangle(
            (int)(rect.X * xScale),
            (int)(rect.Y * yScale),
            Math.Max(1, (int)(rect.Width * xScale)),
            Math.Max(1, (int)(rect.Height * yScale))
        ));
    }

    private void OpenTextEntry(StringSettingEntry setting) {
        if (textEntry is not null || Scene is null || menu is null) return;
        CloseDropdown(playSound: false);
        CloseCompositePopup(playSound: false);
        Audio.Play("event:/ui/main/savefile_rename_start");
        menu.Focused = false;
        textEntry = new TextEntryOverlay(
            setting.DisplayName,
            setting.Value(),
            setting.MaxLength,
            setting.MinLength,
            value => CommitStringSetting(setting, value),
            () => {
                textEntry = null;
                if (menu is not null) menu.Focused = searchTarget == SearchTarget.None;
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

    private void CloseTextEntry() {
        textEntry?.RemoveSelf();
        textEntry = null;
    }

    /// <summary>
    /// Opens the shared in-game prompt for an <see cref="OuiModOptionString"/> request.
    /// </summary>
    internal bool BeginStringEntry(OuiModOptionString optionString) {
        if (menu is null || Scene is null || menu.Current is not { Disabled: false } item) return false;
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
                    current = value;
                    apply?.Invoke(value);
                    if (item is TextMenu.Button target)
                        target.Label = Relabel(target.Label, displayName, value);
                },
                minLength, maxLength);
            stringSettings[item] = entry;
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

    private void RestoreTab(bool restoreSaved) {
        int restored = restoreSaved && savedTabId is not null
            ? tabs.FindIndex(tab => tab.Id == savedTabId)
            : -1;
        selectedTab = restored >= 0 ? restored : 0;
        if (restoreSaved && savedItemOrdinal >= 0 && savedItemOrdinal < tabs[selectedTab].Items.Count) {
            tabs[selectedTab].Selection = menu?.IndexOf(tabs[selectedTab].Items[savedItemOrdinal]) ?? -1;
        }
        ApplyTabVisibility();
        EnsureTabVisible(ModOptionsLayout.Create(0f));
    }

    private void SelectTab(int index, bool playSound = true) {
        if (tabs.Count == 0) return;
        CloseDropdown(playSound: false);
        CloseCompositePopup(playSound: false);
        SaveTabState();
        selectedTab = Math.Clamp(index, 0, tabs.Count - 1);
        rowScroll.Reset();
        ApplyTabVisibility();
        EnsureTabVisible(ModOptionsLayout.Create(0f));
        if (playSound) Audio.Play("event:/ui/main/rollover_down");
    }

    private void MoveTab(int direction) {
        List<int> visible = FilteredTabIndices();
        if (visible.Count == 0) return;
        int position = visible.IndexOf(selectedTab);
        if (position < 0) position = 0;
        int nextPosition = (position + Math.Sign(direction) + visible.Count) % visible.Count;
        SelectTab(visible[nextPosition], playSound: false);
        Audio.Play(direction < 0 ? "event:/ui/main/rollover_up" : "event:/ui/main/rollover_down");
    }

    private void SaveTabState() {
        if (menu is null || tabs.Count == 0) return;
        CaptureNaturalVisibility();
        ModTab tab = tabs[Math.Clamp(selectedTab, 0, tabs.Count - 1)];
        savedTabId = tab.Id;
        tab.Selection = menu.Selection;
        savedItemOrdinal = menu.Current is { } current ? tab.Items.IndexOf(current) : -1;
    }

    private void ApplyTabVisibility(bool invokeSelectionCallbacks = true) {
        if (menu is null || tabs.Count == 0) return;
        if (invokeSelectionCallbacks) menu.Current?.OnLeave?.Invoke();
        ModTab tab = tabs[selectedTab];
        HashSet<TextMenu.Item> active = tab.Items.ToHashSet();
        bool tabVisible = FilteredTabIndices().Contains(selectedTab);
        foreach (TextMenu.Item item in menu.Items) {
            bool visible = tabVisible && active.Contains(item) && naturalVisibility.GetValueOrDefault(item);
            if (visible && item is not TextMenuExt.EaseInSubHeaderExt)
                visible = MatchesSettingSearch(SourceTabFor(item, tab), item);
            item.Visible = visible;
        }
        menu.MinWidth = Math.Max(600f, ModOptionsLayout.Create(0f).Rows.Width - 54f);
        menu.RecalculateSize();
        // Preserve TextMenu's live selection instead of restoring the tab's previous one.
        int selection = invokeSelectionCallbacks ? tab.Selection : menu.Selection;
        if ((selection < 0 || selection >= menu.Items.Count || !CanSelect(menu.Items[selection]))
            && tab.Selection >= 0 && tab.Selection < menu.Items.Count
            && CanSelect(menu.Items[tab.Selection])) {
            selection = tab.Selection;
        }
        if (selection < 0 || selection >= menu.Items.Count || !CanSelect(menu.Items[selection])) {
            selection = menu.Items.FindIndex(CanSelect);
        }
        menu.Selection = selection;
        tab.Selection = selection;
        if (invokeSelectionCallbacks && selection >= 0) menu.Items[selection].OnEnter?.Invoke();
    }

    private void CaptureNaturalVisibility() {
        if (menu is null || tabs.Count == 0) return;
        ModTab tab = tabs[selectedTab];
        foreach (TextMenu.Item item in tab.Items) {
            if (item is not TextMenuExt.EaseInSubHeaderExt
                && !MatchesSettingSearch(SourceTabFor(item, tab), item)) continue;
            naturalVisibility[item] = item.Visible;
        }
    }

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

    /// <summary>A tap moves one step; holding ramps; dragging stays pixel-linear.</summary>
    private bool HandleRangeKeyboard() {
        if (menu?.Current is not { } item) {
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
        if (placement is null || !placement.Value.Item.Hoverable) return;
        SelectItem(placement.Value.Item);
        if (!MaterialTouch.PressedLeftButton) return;
        TextMenu.Item item = placement.Value.Item;
        if (CanFavorite(item) && FavoriteRect(PrimaryRect(placement.Value)).Contains(mouse)) {
            ToggleFavorite(item);
            motion.Pulse(FavoriteKey(item), mouse);
            return;
        }
        if (item.Disabled) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        MaterialRect rect = placement.Value.Rect;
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
            OpenCompositePopup(item);
        } else if (TryGetStringSetting(item, out StringSettingEntry? setting)) {
            // Touch uses the published "text" target; desktop mouse edits in place.
            if (!MaterialTouch.Connected) OpenStringEditor(setting!, allowGameKeyboard: false);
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
        float y = layout.Rows.Y - rowScroll.Offset;
        foreach (RowEntry row in VisibleRows()) {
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

    private void RefreshExternalOverlays() {
        externalOverlays.Clear();
        configOverlayOpen = false;
        if (!Visible || Scene is not { } scene) return;
        foreach (Entity entity in scene.Entities) {
            if (entity is KeyboardConfigUI or ButtonConfigUI) {
                configOverlayOpen = true;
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
        if (configOverlayOpen) {
            // Do not leave hidden setting rows alive as touch targets under the config UI.
            MaterialTouch.Suppress(this, motion, TouchContext);
            return;
        }
        if (textEntry is not null) {
            MaterialTouch.Publish(this, textEntry.InteractionTargets(), TouchContext + ":text-entry");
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
        // Modal popups own their entire input surface. Their existing hit testing
        // handles taps/scrolls; do not expose text fields underneath the popup.
        if (compositePopupItem is { } popupRoot) {
            MaterialRect body = CompositePopupBody(layout);
            List<MaterialInteractionTarget> popupTargets = [
                new MaterialInteractionTarget("mod-options.popup.close", CompositePopupCloseRect(layout))
            ];
            foreach (CompositePlacement placement in CompositePlacements(layout, popupRoot)) {
                if (placement.Rect.Bottom < body.Y || placement.Rect.Y > body.Bottom) continue;
                popupTargets.Add(new MaterialInteractionTarget(CompositePlacementKey(placement),
                    placement.Rect));
            }
            MaterialTouch.Publish(this, popupTargets, TouchContext);
            motion.Update([]);
            return;
        }
        if (dropdownItem is not null) {
            MaterialTouch.Publish(this, [], TouchContext);
            motion.Update([]);
            return;
        }
        List<int> visibleTabs = FilteredTabIndices();
        for (int position = 0; position < visibleTabs.Count; position++) {
            int index = visibleTabs[position];
            MaterialRect rect = layout.Tab(position, tabScroll.Offset);
            if (rect.Bottom < layout.NavigationItems.Y || rect.Y > layout.NavigationItems.Bottom) continue;
            targets.Add(new MaterialInteractionTarget($"mod-options.tab.{tabs[index].Id}", rect,
                Focused: index == selectedTab));
            if (tabs[index].Pinnable) {
                targets.Add(new MaterialInteractionTarget(TabPinKey(tabs[index]), TabPinRect(rect),
                    Focused: IsPinned(tabs[index])));
            }
        }
        if (menu is not null && tabs.Count > 0) {
            foreach (RowPlacement placement in RowPlacements(layout)) {
                if (!placement.Item.Hoverable) continue;
                if (placement.Rect.Bottom < layout.Rows.Y || placement.Rect.Y > layout.Rows.Bottom) continue;
                targets.Add(new MaterialInteractionTarget(ItemKey(placement.Item), placement.Rect,
                    Focused: menu.Current == placement.Item));
                if (TryGetStringSetting(placement.Item, out StringSettingEntry? stringSetting)) {
                    // Only touch input uses the "text" target.
                    targets.Add(new MaterialInteractionTarget(ItemKey(placement.Item) + ".text",
                        TextControlRect(PrimaryRect(placement)), TouchKind: "text",
                        TouchText: stringSetting!.Value(),
                        TouchMaxLength: stringSetting.MaxLength,
                        TouchTextChanged: value => CommitStringSetting(stringSetting, value)));
                }
                if (TryGetOption(placement.Item, out OptionSnapshot touchOption)
                    && touchOption.Kind == OptionKind.Range) {
                    // Only real ranges get a slider gesture; an enum is also a TextMenu.Slider
                    // in Everest, but it is rendered as a dropdown.
                    targets.Add(new MaterialInteractionTarget(ItemKey(placement.Item) + ".touch-slider",
                        SliderControlRect(PrimaryRect(placement)), TouchKind: "slider"));
                }
                if (CanFavorite(placement.Item)) {
                    targets.Add(new MaterialInteractionTarget(FavoriteKey(placement.Item),
                        FavoriteRect(PrimaryRect(placement)), Focused: IsFavorite(placement.Item)));
                }
            }
        }
        MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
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

    private void TouchSearch(SearchTarget target, string value) {
        SetSearchTarget(target);
        if (target == SearchTarget.Tabs) tabSearch.SetText(value);
        else settingSearch.SetText(value);
        SearchChanged();
        SetSearchTarget(SearchTarget.None);
    }

    private void RenderTabs(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        MaterialSplitPageChrome.RenderNavigationSurface(layout.Navigation, palette, alpha);
        RenderSearchBox(layout.TabSearch, tabSearch, searchTarget == SearchTarget.Tabs,
            UiText("microblocks_qol_modoptions_search_tabs", "搜索模组…"), "mod-options.search.tabs",
            palette, alpha);
        MaterialUiKit.Text(UiText("microblocks_qol_modoptions_mods", "模组与分类"),
            new Vector2(layout.NavigationItems.X + 8f, layout.Navigation.Y + 91f),
            new Vector2(0f, 0.5f), MaterialTextRole.Label, palette.Primary, alpha,
            scaleOverride: 0.26f);

        tabViewport.Render(layout.NavigationItems, () => {
            List<int> visibleTabs = FilteredTabIndices();
            for (int position = 0; position < visibleTabs.Count; position++) {
                int index = visibleTabs[position];
                ModTab tab = tabs[index];
                MaterialRect rect = layout.Tab(position, tabScroll.Offset);
                if (rect.Bottom < layout.NavigationItems.Y || rect.Y > layout.NavigationItems.Bottom) continue;
                bool selected = index == selectedTab;
                TabVisual visual = TabVisualFor(tab, palette);
                MaterialSplitPageChrome.RenderTabLead(motion, $"mod-options.tab.{tab.Id}", rect,
                    visual.Icon, selected, palette.Primary, palette, alpha);
                float titleWidth = rect.Width - (tab.Pinnable ? 122f : 78f);
                string title = MaterialTextUtil.Ellipsize(tab.Title, titleWidth, 0.29f, UiFontWeight.Bold);
                float titleY = tab.Version.Length == 0 ? rect.Center.Y : rect.Center.Y - 9f;
                MaterialUiKit.Text(title, new Vector2(rect.X + 58f, titleY), new Vector2(0f, 0.5f),
                    MaterialTextRole.Label, selected ? palette.OnSurface : palette.OnSurfaceVariant,
                    alpha, scaleOverride: 0.29f);
                if (tab.Version.Length > 0) {
                    string version = MaterialTextUtil.Ellipsize(tab.Version, titleWidth, 0.21f);
                    MaterialUiKit.Text(version, new Vector2(rect.X + 58f, rect.Center.Y + 14f),
                        new Vector2(0f, 0.5f), MaterialTextRole.Caption,
                        palette.OnSurfaceVariant * 0.78f, alpha, scaleOverride: 0.21f);
                }
                if (tab.Pinnable) {
                    MaterialRect pin = TabPinRect(rect);
                    motion.RenderStateLayer(TabPinKey(tab), pin, pin.Width / 2f,
                        visual.Accent, alpha);
                    MaterialUiKit.Icon("push_pin", pin.Center, 19f,
                        visual.Accent, alpha, filled: IsPinned(tab));
                }
            }
            if (visibleTabs.Count == 0) {
                MaterialUiKit.Text(UiText("microblocks_qol_modoptions_no_tabs", "没有匹配的模组"),
                    layout.NavigationItems.Center, new Vector2(0.5f), MaterialTextRole.Caption,
                    palette.OnSurfaceVariant, alpha, scaleOverride: 0.29f);
            }
        });
    }

    private void RenderRows(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        ModTab tab = tabs[selectedTab];
        TabVisual visual = TabVisualFor(tab, palette);
        MaterialSplitPageChrome.RenderContentSurface(layout.Content, palette, alpha);
        float titleWidth = Math.Max(140f, layout.SettingSearch.X - layout.ContentHeader.X - 210f);
        MaterialSplitPageChrome.RenderContentHeading(layout.ContentHeader, visual.Icon, tab.Title,
            titleWidth, visual.Accent, palette, alpha);
        if (tab.Version.Length > 0) {
            MaterialUiKit.Chip(tab.Version, new Vector2(layout.SettingSearch.X - 16f, layout.ContentHeader.Y + 13f),
                palette, selected: false, alpha);
        }
        RenderSearchBox(layout.SettingSearch, settingSearch, searchTarget == SearchTarget.Settings,
            UiText("microblocks_qol_modoptions_search_settings", "搜索当前设置…"),
            "mod-options.search.settings", palette, alpha);

        menu!.Alpha = alpha;
        menu.HighlightColor = visual.Accent;
        menu.MinWidth = Math.Max(600f, layout.Rows.Width - 54f);
        rowViewport.Render(layout.Rows, () => {
            bool renderedAny = false;
            foreach (RowPlacement placement in RowPlacements(layout)) {
                TextMenu.Item item = placement.Item;
                MaterialRect rect = placement.Rect;
                if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
                renderedAny = true;
                bool selected = menu.Current == item && item.Hoverable;
                if (item is TextMenuExt.EaseInSubHeaderExt standalone && placement.Description is null) {
                    RenderDescription(standalone, rect, palette, alpha, embedded: false, listRow: true);
                    continue;
                }
                if (item is TextMenu.SubHeader header) {
                    string title = MaterialTextUtil.Ellipsize(header.Title, rect.Width - 16f,
                        0.34f, UiFontWeight.Bold);
                    MaterialUiKit.Text(title, new Vector2(rect.X + 8f, rect.Center.Y),
                        new Vector2(0f, 0.5f), MaterialTextRole.Section,
                        palette.Primary, alpha, scaleOverride: 0.34f);
                    continue;
                }
                Color rowFill = selected
                    ? Color.Lerp(palette.SurfaceHighest, visual.Accent, 0.10f)
                    : palette.SurfaceHigh;
                MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 18f,
                    rowFill * ((selected ? 0.96f : 0.48f) * alpha));
                MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 18f, 1f,
                    (selected ? visual.Accent : palette.Outline) * ((selected ? 0.34f : 0.12f) * alpha));
                motion.RenderStateLayer(ItemKey(item), rect, 18f, visual.Accent, alpha);
                MaterialRect primary = PrimaryRect(placement);
                bool hasDescription = placement.Description is not null;
                if (CanFavorite(item)) {
                    MaterialRect favorite = FavoriteRect(primary);
                    motion.RenderStateLayer(FavoriteKey(item), favorite, favorite.Width / 2f,
                        visual.Accent, alpha);
                    MaterialUiKit.Icon("star", favorite.Center, 21f, visual.Accent, alpha,
                        filled: IsFavorite(item));
                }
                if (!RenderStandardItem(item, primary, palette, alpha, selected, hasDescription)) {
                    item.Render(new Vector2(primary.X + 60f,
                        hasDescription ? primary.Y + DescribedTitleHeight / 2f : primary.Center.Y), selected);
                }
                if (placement.Description is { } description) {
                    RenderDescription(description,
                        new MaterialRect(rect.X, rect.Y + DescribedTitleHeight,
                            rect.Width, rect.Bottom - rect.Y - DescribedTitleHeight),
                        palette, alpha, embedded: true);
                }
            }
            if (!renderedAny) {
                string empty = FilteredTabIndices().Count == 0
                    ? UiText("microblocks_qol_modoptions_no_tabs", "没有匹配的模组")
                    : string.IsNullOrWhiteSpace(settingSearch.Text)
                    ? UiText("microblocks_qol_modoptions_empty", "没有可用设置")
                    : UiText("microblocks_qol_modoptions_no_settings", "没有匹配的设置");
                MaterialUiKit.Text(empty,
                    layout.Rows.Center, new Vector2(0.5f), MaterialTextRole.Body,
                    palette.OnSurfaceVariant, alpha, scaleOverride: 0.36f);
            }
        });

        float maximum = MaxRowScroll(layout);
        if (maximum > 0f) {
            float ratio = layout.Rows.Height / (layout.Rows.Height + maximum);
            float thumbHeight = Math.Max(52f, layout.Rows.Height * ratio);
            float travel = layout.Rows.Height - thumbHeight;
            float y = layout.Rows.Y + rowScroll.Offset / maximum * travel;
            MaterialUi.RoundedRect(layout.Rows.Right + 8f, layout.Rows.Y, 5f, layout.Rows.Height, 2.5f,
                palette.Outline * (0.20f * alpha));
            MaterialUi.RoundedRect(layout.Rows.Right + 8f, y, 5f, thumbHeight, 2.5f,
                palette.Primary * (0.72f * alpha));
        }
    }

    private bool RenderStandardItem(TextMenu.Item item, MaterialRect rect, MaterialPalette palette,
        float alpha, bool selected, bool hasDescription) {
        bool enabled = !item.Disabled;
        Color labelColor = enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f;
        if (TryGetOption(item, out OptionSnapshot option)) {
            MaterialRect control = option.Kind switch {
                OptionKind.Switch => SwitchControlArea(rect),
                _ => OptionControlRect(rect)
            };
            RenderItemLabel(option.Label, rect, control.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            if (option.Kind == OptionKind.Switch) {
                RenderSwitch(option, rect, palette, alpha, enabled);
            } else if (option.Kind == OptionKind.Dropdown) {
                RenderOptionControl(item, option, rect, palette, alpha, enabled);
            } else {
                RenderOptionSlider(option, rect, palette, alpha, enabled);
            }
            return true;
        }
        if (TryGetIntSlider(item, out IntSliderSnapshot slider)) {
            MaterialRect control = OptionControlRect(rect);
            RenderItemLabel(slider.Label, rect, control.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderIntSlider(slider, rect, palette, alpha, enabled);
            return true;
        }
        if (TryGetStringSetting(item, out StringSettingEntry? stringSetting)) {
            MaterialRect control = TextControlRect(rect);
            float labelWidth = control.X - rect.X - 62f;
            if (ReferenceEquals(stringSetting, inlineEditing) && InlineErrorMessage() is { } reason) {
                // Reserve room for the error reason.
                float errorWidth = SystemTtfFont.MeasureAdvance(reason, 0.24f) + 24f;
                labelWidth = Math.Max(80f, labelWidth - errorWidth);
            }
            RenderItemLabel(stringSetting!.DisplayName, rect, labelWidth, labelColor,
                alpha, hasDescription);
            RenderStringControl(stringSetting, control, palette, alpha, enabled);
            return true;
        }
        if (item is TextMenu.Button button) {
            MaterialRect action = ActionControlRect(rect);
            RenderItemLabel(button.Label, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderActionControl(action, UiText("microblocks_qol_modoptions_open", "打开"),
                palette, alpha, enabled);
            return true;
        }
        if (item is TextMenu.Setting setting) {
            MaterialRect action = ActionControlRect(rect);
            RenderItemLabel(setting.Label, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            string value = setting.Values.Count == 0
                ? UiText("microblocks_qol_modoptions_unbound", "未绑定")
                : string.Format(UiTextFormat("microblocks_qol_modoptions_bound", "已绑定 {0} 项"), setting.Values.Count);
            RenderActionControl(action, value, palette, alpha, enabled);
            return true;
        }
        if (TryGetLabel(item, out string label)) {
            MaterialRect action = ActionControlRect(rect);
            RenderItemLabel(label, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderActionControl(action, compositePopupItem == item
                    ? UiText("microblocks_qol_modoptions_active", "弹窗中")
                    : UiText("microblocks_qol_modoptions_open", "打开"),
                palette, alpha, enabled);
            return true;
        }
        return false;
    }

    private static void RenderItemLabel(string label, MaterialRect rect, float maximumWidth,
        Color color, float alpha, bool hasDescription) {
        string shown = MaterialTextUtil.Ellipsize(label, Math.Max(80f, maximumWidth),
            0.34f, UiFontWeight.Bold);
        float y = hasDescription ? rect.Y + DescribedTitleHeight / 2f : rect.Center.Y;
        MaterialUiKit.Text(shown,
            new Vector2(rect.X + RowTextOffset, y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, color, alpha, scaleOverride: 0.34f);
    }

    private static void RenderSwitch(OptionSnapshot option, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        bool on = option.Index > 0;
        MaterialRect track = SwitchRect(rect);
        Color trackColor = on ? palette.Primary : palette.Outline * 0.52f;
        MaterialUi.RoundedRect(track.X, track.Y, track.Width, track.Height, track.Height / 2f,
            trackColor * (alpha * (enabled ? 1f : 0.45f)));
        float knobX = on ? track.Right - 15f : track.X + 15f;
        MaterialUi.Circle(new Vector2(knobX, track.Center.Y), 11f,
            (on ? palette.OnPrimary : palette.OnSurfaceVariant) * alpha);
        string current = option.Options.Count == 0
            ? ""
            : option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)];
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(current, 250f, 0.29f, UiFontWeight.Bold),
            new Vector2(track.X - 18f, track.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Label, enabled ? palette.OnSurfaceVariant : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.29f);
    }

    private void RenderOptionControl(TextMenu.Item item, OptionSnapshot option, MaterialRect rect,
        MaterialPalette palette, float alpha, bool enabled) {
        MaterialRect control = OptionControlRect(rect);
        bool open = dropdownItem == item;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f,
            open ? 2f : 1f, (open ? palette.Primary : palette.Outline) * (alpha * (open ? 1f : 0.52f)));
        string current = option.Options.Count == 0
            ? ""
            : option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)];
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(current, control.Width - 52f, 0.28f, UiFontWeight.Bold),
            new Vector2(control.X + 15f, control.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.28f);
        MaterialUiKit.Text(open ? "▲" : "▼", new Vector2(control.Right - 16f, control.Center.Y),
            new Vector2(1f, 0.5f), MaterialTextRole.Label, palette.OnSurfaceVariant,
            alpha, scaleOverride: 0.20f);
    }

    private static void RenderOptionSlider(OptionSnapshot option, MaterialRect rect,
        MaterialPalette palette, float alpha, bool enabled) {
        MaterialRect control = OptionControlRect(rect);
        RenderSliderBackground(control, palette, alpha);
        MaterialRect track = SliderControlRect(rect);
        float amount = option.Options.Count <= 1 ? 0f : option.Index / (float)(option.Options.Count - 1);
        RenderSliderTrack(track, amount, palette, alpha, enabled);
        string value = option.Options.Count == 0
            ? ""
            : option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)];
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(value, control.Width - 30f, 0.27f, UiFontWeight.Bold),
            new Vector2(track.Center.X, track.Y - 5f), new Vector2(0.5f, 1f),
            MaterialTextRole.Label, enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.27f);
    }

    private static void RenderSliderBackground(MaterialRect control, MaterialPalette palette,
        float alpha) {
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f, 1f,
            palette.Outline * (0.52f * alpha));
    }

    private static void RenderIntSlider(IntSliderSnapshot slider, MaterialRect rect,
        MaterialPalette palette, float alpha, bool enabled) {
        MaterialRect control = OptionControlRect(rect);
        RenderSliderBackground(control, palette, alpha);
        MaterialRect track = SliderControlRect(rect);
        float amount = slider.Maximum == slider.Minimum
            ? 0f
            : (slider.Value - slider.Minimum) / (float)(slider.Maximum - slider.Minimum);
        RenderSliderTrack(track, amount, palette, alpha, enabled);
        MaterialUiKit.Text(slider.Value.ToString(),
            new Vector2(track.Center.X, track.Y - 5f),
            new Vector2(0.5f, 1f), MaterialTextRole.Label,
            enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.27f);
    }

    private static void RenderSliderTrack(MaterialRect track, float amount, MaterialPalette palette,
        float alpha, bool enabled) {
        amount = Math.Clamp(amount, 0f, 1f);
        MaterialUi.RoundedRect(track.X, track.Y, track.Width, track.Height, track.Height / 2f,
            palette.Outline * (0.34f * alpha));
        float fill = Math.Max(track.Height, track.Width * amount);
        MaterialUi.RoundedRect(track.X, track.Y, fill, track.Height, track.Height / 2f,
            palette.Primary * (alpha * (enabled ? 1f : 0.45f)));
        MaterialUi.Circle(new Vector2(track.X + track.Width * amount, track.Center.Y), 10f,
            palette.Primary * (alpha * (enabled ? 1f : 0.45f)));
    }

    private void RenderStringControl(StringSettingEntry setting, MaterialRect control,
        MaterialPalette palette, float alpha, bool enabled) {
        bool editing = ReferenceEquals(setting, inlineEditing);
        bool invalid = editing && inlineError is not null;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f,
            editing ? 2f : 1f,
            (editing ? (invalid ? Color.OrangeRed : palette.Primary) : palette.Outline)
            * (editing ? alpha : alpha * 0.52f));
        if (invalid) {
            // The reason sits left of the field.
            MaterialUiKit.Text(InlineErrorMessage() ?? "",
                new Vector2(control.X - 18f, control.Center.Y), new Vector2(1f, 0.5f),
                MaterialTextRole.Caption, ErrorTextColor, alpha, scaleOverride: 0.24f);
        }
        float textWidth = control.Width - 62f;
        string shown;
        bool empty;
        Color textColor;
        if (editing && inlineText is not null) {
            TextEditGeometry.TextWindow window = TextEditGeometry.Window(inlineText, textWidth,
                0.27f, UiFontWeight.Bold);
            int caret = Math.Clamp(window.CaretOffset, 0, window.Text.Length);
            string before = window.Text[..caret];
            string after = window.Text[caret..];
            RenderTextSelection(inlineText, window, control.X + 15f, control.Center.Y, palette,
                alpha, 0.27f, UiFontWeight.Bold);
            shown = before + inlineIme + after;
            empty = shown.Length == 0;
            textColor = palette.OnSurface;
            if (inlineBlink.Visible) {
                float caretWidth = SystemTtfFont.MeasureAdvance(before + inlineIme, 0.27f,
                    UiFontWeight.Bold);
                float caretX = Math.Min(control.Right - 36f, control.X + 15f + caretWidth);
                MaterialUi.Line(new Vector2(caretX, control.Y + 8f),
                    new Vector2(caretX, control.Bottom - 8f), 2f, palette.Primary);
            }
            SetTextInputRectangle(control);
        } else {
            shown = setting.Value();
            empty = shown.Length == 0;
            textColor = empty ? palette.OnSurfaceVariant * 0.72f : palette.OnSurface;
            MaterialUiKit.Icon("edit", new Vector2(control.Right - 26f, control.Center.Y), 20f,
                enabled ? palette.Primary : palette.OnSurfaceVariant * 0.5f, alpha);
        }
        // Draw by advance so leading and trailing spaces keep their width.
        SystemTtfFont.DrawAdvance(MaterialTextUtil.Ellipsize(
                empty ? UiText("microblocks_qol_modoptions_text_placeholder", "点击输入") : shown,
                textWidth, 0.27f, UiFontWeight.Bold, byAdvance: true),
            new Vector2(control.X + 15f, control.Center.Y), new Vector2(0f, 0.5f), 0.27f,
            (enabled ? textColor : textColor * 0.45f) * alpha, UiFontWeight.Bold);
    }

    private static MaterialRect TextControlRect(MaterialRect rect) => new(
        rect.Right - 504f,
        rect.Center.Y - 24f,
        480f,
        48f
    );

    private static void RenderActionControl(MaterialRect control, string value, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Primary * (0.26f * alpha));
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(value, control.Width - 48f, 0.27f, UiFontWeight.Bold),
            new Vector2(control.X + 14f, control.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.27f);
        MaterialUiKit.Icon("arrow_forward", new Vector2(control.Right - 18f, control.Center.Y), 18f,
            enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f, alpha);
    }

    private static void RenderDescription(TextMenuExt.EaseInSubHeaderExt description,
        MaterialRect rect, MaterialPalette palette, float alpha, bool embedded = false,
        bool listRow = false, List<string>? lines = null) {
        bool regular = embedded || description.TextColor == Color.Gray;
        float descriptionAlpha = embedded ? alpha : alpha * Math.Clamp(description.Alpha, 0f, 1f);
        if (!embedded && descriptionAlpha <= 0.001f) return;
        Color accent = regular ? palette.Primary : Color.Lerp(description.TextColor, Color.White, 0.2f);
        Color textColor = regular ? palette.OnSurfaceVariant : accent;
        float inset = embedded ? 24f : listRow ? 0f : 12f;
        float panelX = rect.X + inset;
        float panelWidth = rect.Width - inset * 2f;
        if (!embedded) MaterialUi.RoundedRect(panelX, rect.Y, panelWidth, rect.Height,
            listRow ? 14f : 18f, accent * (0.13f * descriptionAlpha));
        float textX = embedded ? rect.X + RowTextOffset : panelX + 42f;
        if (!embedded) {
            float iconY = rect.Y + DescriptionTopPadding + DescriptionLineHeight * 0.5f;
            MaterialUiKit.Icon("info", new Vector2(panelX + 22f, iconY), 20f,
                accent, descriptionAlpha, filled: true);
        }
        List<string> renderedLines = lines ?? DescriptionLines(description.Title, rect.Width, embedded, listRow);
        float y = rect.Y + DescriptionTopPadding;
        foreach (string line in renderedLines) {
            float lineCenterY = y + DescriptionLineHeight * 0.5f;
            MaterialUiKit.Text(line, new Vector2(textX, lineCenterY), new Vector2(0f, 0.5f),
                MaterialTextRole.Caption, textColor, descriptionAlpha, scaleOverride: DescriptionScale);
            y += DescriptionLineHeight;
        }
    }

    private void RenderSearchBox(MaterialRect rect, TextEditBuffer buffer, bool focused,
        string placeholder, string interactionKey, MaterialPalette palette, float alpha) {
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, rect.Height / 2f,
            (focused ? palette.SurfaceHighest : palette.SurfaceHigh) * (0.96f * alpha));
        motion.RenderStateLayer(interactionKey, rect, rect.Height / 2f, palette.Primary, alpha);
        if (focused) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, rect.Height / 2f,
                2f, palette.Primary * (alpha * 0.88f));
        }
        MaterialUiKit.Icon("search", new Vector2(rect.X + 27f, rect.Center.Y), 22f,
            focused ? palette.Primary : palette.OnSurfaceVariant, alpha);
        float textWidth = rect.Width - 74f;
        Vector2 textPosition = new(rect.X + 54f, rect.Center.Y);
        string before = "";
        string after = buffer.Text;
        if (focused) {
            TextEditGeometry.TextWindow window = TextEditGeometry.Window(buffer, textWidth, 0.28f,
                UiFontWeight.Regular);
            int caret = Math.Clamp(window.CaretOffset, 0, window.Text.Length);
            before = window.Text[..caret];
            after = window.Text[caret..];
            RenderTextSelection(buffer, window, textPosition.X, rect.Center.Y, palette, alpha,
                0.28f, UiFontWeight.Regular);
        }
        string shown = before + (focused ? imeText : "") + after;
        bool empty = shown.Length == 0;
        string text = empty ? placeholder : shown;
        Color color = empty ? palette.OnSurfaceVariant * 0.64f : palette.OnSurface;
        // Same origin as the caret, so spaces do not shift the run.
        SystemTtfFont.DrawAdvance(
            MaterialTextUtil.Ellipsize(text, textWidth, 0.28f, byAdvance: true), textPosition,
            new Vector2(0f, 0.5f), 0.28f, color * alpha);
        if (focused && searchBlink.Visible) {
            float caretX = Math.Min(rect.Right - 12f, textPosition.X
                + SystemTtfFont.MeasureAdvance(before + imeText, 0.28f) + 2f);
            MaterialUi.Line(new Vector2(caretX, rect.Y + 9f), new Vector2(caretX, rect.Bottom - 9f),
                2f, palette.Primary * alpha);
        }
        if (!focused) return;
        SetTextInputRectangle(rect);
    }

    /// <summary>
    /// Draws the selection highlight behind a text run, clipped to the visible window.
    /// </summary>
    private static void RenderTextSelection(TextEditBuffer buffer, TextEditGeometry.TextWindow window,
        float textX, float centerY, MaterialPalette palette, float alpha, float scale,
        UiFontWeight weight) {
        if (!buffer.HasSelection) return;
        int from = Math.Clamp(buffer.SelectionStart - window.Start, 0, window.Text.Length);
        int to = Math.Clamp(buffer.SelectionStart + buffer.SelectionLength - window.Start, 0,
            window.Text.Length);
        if (to <= from) return;
        float left = textX + SystemTtfFont.MeasureAdvance(window.Text[..from], scale, weight);
        float right = textX + SystemTtfFont.MeasureAdvance(window.Text[..to], scale, weight);
        if (right - left <= 0.5f) return;
        MaterialUi.RoundedRect(left, centerY - 11f, right - left, 22f, 4f,
            palette.Primary * (alpha * 0.30f));
    }

    private void RenderDropdown(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        TextMenu.Item? item = dropdownItem;
        if (item is null || !TryGetOption(item, out OptionSnapshot option)) return;
        MaterialRect dropdown = DropdownRect(layout, item, option.Options.Count);
        MaterialUi.RoundedRect(dropdown.X, dropdown.Y + 5f, dropdown.Width, dropdown.Height, 18f,
            Color.Black * (0.24f * alpha));
        MaterialUi.RoundedRect(dropdown.X, dropdown.Y, dropdown.Width, dropdown.Height, 18f,
            palette.SurfaceHighest * alpha);
        MaterialUi.RoundedOutline(dropdown.X, dropdown.Y, dropdown.Width, dropdown.Height, 18f,
            1f, palette.Outline * (0.62f * alpha));

        int visibleCount = DropdownVisibleCount(option.Options.Count);
        for (int visibleIndex = 0; visibleIndex < visibleCount; visibleIndex++) {
            int optionIndex = dropdownFirstVisible + visibleIndex;
            MaterialRect row = DropdownItemRect(dropdown, visibleIndex);
            bool highlighted = optionIndex == dropdownHighlight;
            bool current = optionIndex == option.Index;
            if (highlighted) {
                MaterialUi.RoundedRect(row.X, row.Y, row.Width, row.Height, 13f,
                    palette.Primary * (0.90f * alpha));
            }
            MaterialUiKit.Text(MaterialTextUtil.Ellipsize(option.Options[optionIndex], row.Width - 52f,
                    0.28f, UiFontWeight.Bold),
                new Vector2(row.X + 14f, row.Center.Y), new Vector2(0f, 0.5f),
                MaterialTextRole.Label, highlighted ? palette.OnPrimary : palette.OnSurface,
                alpha, scaleOverride: 0.28f);
            if (current) {
                MaterialUiKit.Icon("check", new Vector2(row.Right - 20f, row.Center.Y), 19f,
                    highlighted ? palette.OnPrimary : palette.Primary, alpha, filled: true);
            }
        }

        if (option.Options.Count > visibleCount) {
            float trackHeight = dropdown.Height - 16f;
            float thumbHeight = Math.Max(28f, trackHeight * visibleCount / option.Options.Count);
            float maximum = option.Options.Count - visibleCount;
            float thumbY = dropdown.Y + 8f
                + (trackHeight - thumbHeight) * dropdownFirstVisible / maximum;
            MaterialUi.RoundedRect(dropdown.Right - 5f, dropdown.Y + 8f, 3f, trackHeight, 1.5f,
                palette.Outline * (0.28f * alpha));
            MaterialUi.RoundedRect(dropdown.Right - 5f, thumbY, 3f, thumbHeight, 1.5f,
                palette.Primary * (0.84f * alpha));
        }
    }

    private void RenderCompositePopup(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        TextMenu.Item? item = compositePopupItem;
        if (item is null || menu is null) return;
        MaterialRect popup = CompositePopupRect(layout);
        MaterialRect body = CompositePopupBody(layout);
        MaterialRect close = CompositePopupCloseRect(layout);

        Draw.Rect(0f, 0f, ScreenWidth, ScreenHeight, Color.Black * (0.58f * alpha));
        MaterialUi.RoundedRect(popup.X, popup.Y + 10f, popup.Width, popup.Height, 32f,
            Color.Black * (0.30f * alpha));
        MaterialUi.RoundedRect(popup.X, popup.Y, popup.Width, popup.Height, 32f,
            palette.SurfaceHigh * alpha);
        MaterialUi.RoundedOutline(popup.X, popup.Y, popup.Width, popup.Height, 32f, 2f,
            palette.Outline * (0.72f * alpha));

        MaterialUiKit.Icon("tune", new Vector2(popup.X + 48f, popup.Y + 43f), 25f,
            palette.Primary, alpha, filled: true);
        string title = TryGetLabel(item, out string label)
            ? MaterialTextUtil.Ellipsize(label, popup.Width - 240f, 0.40f, UiFontWeight.Bold)
            : UiText("microblocks_qol_modoptions_open", "打开");
        MaterialUiKit.Text(title, new Vector2(popup.X + 78f, popup.Y + 43f), new Vector2(0f, 0.5f),
            MaterialTextRole.Title, palette.OnSurface, alpha, scaleOverride: 0.40f);
        MaterialUi.RoundedRect(close.X, close.Y, close.Width, close.Height, close.Height / 2f,
            palette.SurfaceHighest * (0.88f * alpha));
        MaterialUiKit.Icon("close", close.Center, 20f, palette.OnSurfaceVariant, alpha, filled: true);
        MaterialUi.Line(new Vector2(popup.X + 34f, body.Y - 18f),
            new Vector2(popup.Right - 34f, body.Y - 18f), 1f, palette.Outline * (0.42f * alpha));

        compositePopupViewport.Render(body, () => {
            float itemHeight = Math.Max(ActiveFont.LineHeight, item.Height());
            float originalWidth = menu.Width;
            float renderWidth = Math.Min(originalWidth,
                Math.Max(320f, body.Width - CompositePopupHorizontalPadding * 2f));
            bool widthOverridden = TrySetTextMenuRenderWidth(menu, renderWidth);
            try {
                float actualWidth = widthOverridden ? renderWidth : originalWidth;
                float x = body.X + Math.Max(18f, (body.Width - actualWidth) / 2f);
                float contentTop = body.Y - compositePopupScroll.Offset
                    + (itemHeight - item.Height()) * 0.5f;
                float y = body.Y - compositePopupScroll.Offset + itemHeight / 2f;
                bool highlighted = item is not TextMenuExt.OptionSubMenu optionSubMenu
                    || optionSubMenu.Selection < 0;
                item.Render(new Vector2(x, y), highlighted);
                if (PopupDescription(layout, item) is { } description) {
                    RenderDescription(description.Description,
                        new MaterialRect(body.X + 24f,
                            contentTop + item.Height() + CompositePopupDescriptionGap,
                            description.Width, description.Height),
                        palette, alpha, embedded: false, lines: description.Lines);
                }
            } finally {
                if (widthOverridden) TrySetTextMenuRenderWidth(menu, originalWidth);
            }
        });

        float maximum = MaxCompositePopupScroll(layout);
        if (maximum > 0f) {
            float ratio = body.Height / (body.Height + maximum);
            float thumbHeight = Math.Max(46f, body.Height * ratio);
            float travel = body.Height - thumbHeight;
            float y = body.Y + compositePopupScroll.Offset / maximum * travel;
            MaterialUi.RoundedRect(body.Right + 8f, body.Y, 5f, body.Height, 2.5f,
                palette.Outline * (0.24f * alpha));
            MaterialUi.RoundedRect(body.Right + 8f, y, 5f, thumbHeight, 2.5f,
                palette.Primary * (0.82f * alpha));
        }
        MaterialUiKit.Text(UiText("microblocks_qol_modoptions_popup_help", "方向键操作  ·  Esc 返回"),
            new Vector2(popup.Right - 88f, popup.Bottom - 24f), new Vector2(1f, 0.5f),
            MaterialTextRole.Caption, palette.OnSurfaceVariant, alpha, scaleOverride: 0.25f);
    }
    private List<RowPlacement> RowPlacements(ModOptionsLayout layout) {
        List<RowPlacement> placements = [];
        float y = layout.Rows.Y - rowScroll.Offset;
        foreach (RowEntry row in VisibleRows()) {
            float height = RowHeight(row, layout.Rows.Width);
            placements.Add(new RowPlacement(row.Item, row.Description,
                new MaterialRect(layout.Rows.X, y, layout.Rows.Width, height)));
            y += height + RowGap;
        }
        return placements;
    }

    private float MaxRowScroll(ModOptionsLayout layout) {
        if (tabs.Count == 0) return 0f;
        float height = 0f;
        int count = 0;
        foreach (RowEntry row in VisibleRows()) {
            height += RowHeight(row, layout.Rows.Width);
            count++;
        }
        height += Math.Max(0, count - 1) * RowGap;
        return Math.Max(0f, height - layout.Rows.Height);
    }

    private float MaxCompositePopupScroll(ModOptionsLayout layout) {
        if (compositePopupItem is not { } root) return 0f;
        float rootHeight = root.Height();
        float itemHeight = Math.Max(ActiveFont.LineHeight, rootHeight);
        float contentHeight = (itemHeight - rootHeight) * 0.5f + rootHeight;
        if (PopupDescription(layout, root) is { } description) {
            contentHeight += CompositePopupDescriptionGap + description.Height;
        }
        return Math.Max(0f, contentHeight - CompositePopupBody(layout).Height);
    }

    private PopupDescriptionLayout? PopupDescription(ModOptionsLayout layout, TextMenu.Item root) {
        if (popupDescriptionLayout is { } cached) return cached;
        if (tabs.Count == 0) return null;
        TextMenuExt.EaseInSubHeaderExt? description =
            SelectDescription(SourceTabFor(root, tabs[selectedTab]), root);
        if (description is null) return null;
        float width = CompositePopupDescriptionWidth(layout);
        List<string> lines = DescriptionLines(description.Title, width, embedded: false);
        PopupDescriptionLayout result = new(description, lines, width, DescriptionHeight(lines));
        popupDescriptionLayout = result;
        return result;
    }

    private static float CompositePopupDescriptionWidth(ModOptionsLayout layout) =>
        Math.Max(160f, CompositePopupBody(layout).Width - 48f);

    private float MaxTabScroll(ModOptionsLayout layout) {
        int count = FilteredTabIndices().Count;
        return Math.Max(0f, count * (TabHeight + TabGap) - TabGap - layout.NavigationItems.Height);
    }

    private int TabIndexAt(Vector2 point, ModOptionsLayout layout) {
        if (!layout.NavigationItems.Contains(point)) return -1;
        List<int> visible = FilteredTabIndices();
        for (int position = 0; position < visible.Count; position++) {
            if (layout.Tab(position, tabScroll.Offset).Contains(point)) return visible[position];
        }
        return -1;
    }

    private RowPlacement? RowAt(Vector2 point, ModOptionsLayout layout) {
        if (!layout.Rows.Contains(point)) return null;
        foreach (RowPlacement placement in RowPlacements(layout)) {
            if (placement.Rect.Contains(point)) return placement;
        }
        return null;
    }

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

    private MaterialRect DropdownRect(ModOptionsLayout layout, TextMenu.Item item, int optionCount) {
        RowPlacement? placement = RowPlacements(layout).FirstOrDefault(row => row.Item == item);
        MaterialRect control = placement is { Item: not null } row
            ? OptionControlRect(row.Rect)
            : OptionControlRect(new MaterialRect(layout.Rows.X, layout.Rows.Y, layout.Rows.Width, 78f));
        float height = DropdownVisibleCount(optionCount) * DropdownItemHeight + 12f;
        float y = control.Bottom + 6f;
        if (y + height > layout.Content.Bottom - 12f) y = control.Y - height - 6f;
        y = Math.Clamp(y, layout.Content.Y + 10f, Math.Max(layout.Content.Y + 10f,
            layout.Content.Bottom - height - 10f));
        return new MaterialRect(control.X, y, control.Width, height);
    }

    private static MaterialRect DropdownItemRect(MaterialRect dropdown, int visibleIndex) => new(
        dropdown.X + 6f,
        dropdown.Y + 6f + visibleIndex * DropdownItemHeight,
        dropdown.Width - 12f,
        DropdownItemHeight
    );

    private static int DropdownVisibleCount(int optionCount) =>
        Math.Min(DropdownMaxVisibleItems, optionCount);

    private static MaterialRect SwitchControlArea(MaterialRect rect) => new(
        rect.Right - 360f,
        rect.Y,
        336f,
        rect.Height
    );

    private static MaterialRect SwitchRect(MaterialRect rect) => new(
        rect.Right - 86f,
        rect.Center.Y - 16f,
        62f,
        32f
    );

    private static MaterialRect OptionControlRect(MaterialRect rect) => new(
        rect.Right - 424f,
        rect.Center.Y - 24f,
        400f,
        48f
    );

    private static MaterialRect SliderControlRect(MaterialRect rect) {
        MaterialRect control = OptionControlRect(rect);
        return new MaterialRect(control.X + 10f, control.Center.Y + 8f, control.Width - 20f, 8f);
    }

    private static MaterialRect ActionControlRect(MaterialRect rect) => new(
        rect.Right - 304f,
        rect.Center.Y - 22f,
        280f,
        44f
    );

    private static MaterialRect CompositePopupRect(ModOptionsLayout layout) =>
        layout.Frame.Inset(126f, 54f, 126f, 58f);

    private static MaterialRect CompositePopupBody(ModOptionsLayout layout) =>
        CompositePopupRect(layout).Inset(42f, 92f, 54f, 52f);

    private static MaterialRect CompositePopupCloseRect(ModOptionsLayout layout) {
        MaterialRect popup = CompositePopupRect(layout);
        return new MaterialRect(popup.Right - 70f, popup.Y + 20f, 46f, 46f);
    }

    private static MaterialRect TabPinRect(MaterialRect rect) => new(
        rect.Right - 44f,
        rect.Center.Y - 20f,
        40f,
        40f
    );

    private static MaterialRect FavoriteRect(MaterialRect rect) => new(
        rect.X + 8f,
        rect.Center.Y - 20f,
        40f,
        40f
    );

    private static MaterialRect PrimaryRect(RowPlacement placement) => new(
        placement.Rect.X,
        placement.Rect.Y,
        placement.Rect.Width,
        placement.Rect.Height
    );

    private static string TabPinKey(ModTab tab) => $"mod-options.tab-pin.{tab.Id}";

    private static string FavoriteKey(TextMenu.Item item) =>
        $"mod-options.favorite.{RuntimeHelpers.GetHashCode(item)}";

    private void BeginClose(CloseDestination destination) {
        if (pauseLevel is null || closeDestination != CloseDestination.None) return;
        CloseDropdown(playSound: false);
        CloseCompositePopup(playSound: false);
        closeDestination = destination;
        display = false;
        if (menu is not null) menu.Focused = false;
        SaveTabState();
        Audio.Play("event:/ui/main/button_back");
    }

    private IEnumerator SaveAndFinishPause() {
        yield return Everest.SaveSettings();
        Level? level = pauseLevel;
        if (level is null) yield break;
        level.AllowHudHide = oldAllowHudHide;
        CloseDestination destination = closeDestination;
        RemoveSelf();
        if (destination == CloseDestination.PauseMenu) {
            level.Pause(pauseReturnIndex, pauseMinimal, false);
        } else {
            level.Paused = false;
            Engine.FreezeTimer = 0.15f;
        }
    }

    private static void ReplacePauseMenuButton(Level level, TextMenu pauseMenu, bool minimal) {
        if (!MicroblocksQolUtilsModule.Settings.ReplaceEverestModOptions) return;
        string label = Dialog.Clean("menu_pause_modoptions");
        TextMenu.Button? original = pauseMenu.Items.OfType<TextMenu.Button>()
            .FirstOrDefault(button => button.Label == label);
        if (original is null) return;
        int index = pauseMenu.IndexOf(original);
        pauseMenu.Remove(original);
        TextMenu.Item replacement = new TextMenu.Button(label);
        replacement.Pressed(() => {
            int returnIndex = pauseMenu.IndexOf(replacement);
            pauseMenu.RemoveSelf();
            level.PauseMainMenuOpen = false;
            level.Paused = true;
            bool allowHudHide = level.AllowHudHide;
            level.AllowHudHide = false;
            level.Add(new MaterialModOptions(level, returnIndex, minimal, allowHudHide));
        });
        pauseMenu.Insert(index, replacement);
    }

    private static IEnumerator DetourGotoRoutine(GotoRoutineOrig orig, Overworld self, Oui next) {
        if (next is OuiModOptions
            && MicroblocksQolUtilsModule.Settings.ReplaceEverestModOptions
            && self.GetUI<MaterialModOptions>() is { } material) {
            next = material;
        } else if (next is OuiModOptionString optionString
            && MicroblocksQolUtilsModule.Settings.ReplaceEverestModOptions
            && self.GetUI<MaterialModOptions>() is { } page
            && page.Selected && page.Visible
            && page.BeginStringEntry(optionString)) {
            // Show the in-game text prompt instead of Everest's page.
            return EmptyRoutine();
        }
        return orig(self, next);
    }

    private static IEnumerator EmptyRoutine() {
        yield break;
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

    private static bool CanSelect(TextMenu.Item item) => item.Visible && item.Selectable;

    private static float RowHeight(RowEntry row, float rowWidth) {
        if (row.Item is TextMenuExt.EaseInSubHeaderExt standalone && row.Description is null)
            return DescriptionHeight(standalone.Title, rowWidth, embedded: false, listRow: true);
        float height = PrimaryRowHeight(row.Item);
        if (row.Description is { } description) {
            height = Math.Max(height,
                DescribedTitleHeight + DescriptionHeight(description.Title, rowWidth, embedded: true));
        }
        return height;
    }

    private static float PrimaryRowHeight(TextMenu.Item item) {
        if (item is TextMenu.SubHeader) return 54f;
        return StandardRowHeight;
    }

    private static float DescriptionHeight(string text, float rowWidth, bool embedded, bool listRow = false) =>
        DescriptionHeight(DescriptionLines(text, rowWidth, embedded, listRow));

    private static float DescriptionHeight(List<string> lines) =>
        DescriptionTopPadding
        + Math.Max(1, lines.Count) * DescriptionLineHeight
        + DescriptionBottomPadding;

    private static List<string> DescriptionLines(string text, float rowWidth, bool embedded,
        bool listRow = false) {
        float width = embedded
            ? Math.Max(80f, rowWidth - RowTextOffset - 456f)
            : Math.Max(80f, rowWidth - (listRow ? 0f : 24f) - 62f);
        return MaterialTextUtil.WrapLines(text, width, DescriptionScale, 4);
    }

    private static string ItemKey(TextMenu.Item item) =>
        $"mod-options.item.{RuntimeHelpers.GetHashCode(item)}";

    private static TabVisual TabVisualFor(ModTab tab, MaterialPalette palette) {
        Color seeded = MaterialPalette.FromSeed(TabAccentSeeds[tab.AccentIndex]).Primary;
        return new TabVisual(tab.Icon, Color.Lerp(palette.Primary, seeded, 0.72f));
    }

    private static string ResolveTabIcon(string id, string title) {
        if (id == "__favorites") return "star";
        if (id is "__status" or "__empty") return "info";
        string value = title.ToLowerInvariant();
        if (ContainsAny(value, "achievement", "成就")) return "dashboard";
        if (ContainsAny(value, "everest", "core", "settings", "config", "设置", "配置")) return "settings";
        if (ContainsAny(value, "boss", "death", "skull", "死亡", "首领", "bosses")) return "skull";
        if (ContainsAny(value, "map", "collab", "lobby", "地图", "大厅")) return "map";
        if (ContainsAny(value, "route", "path", "路线")) return "route";
        if (ContainsAny(value, "bounce", "dash", "ultra", "speed", "movement", "移动", "加速"))
            return "speed";
        if (ContainsAny(value, "record", "video", "movie", "录像", "录制")) return "movie";
        if (ContainsAny(value, "discord", "chat", "social", "聊天")) return "group";
        if (ContainsAny(value, "font", "text", "language", "字体", "语言")) return "font_download";
        if (ContainsAny(value, "key", "input", "keyboard", "按键", "输入")) return "keyboard";
        if (ContainsAny(value, "mirror", "database", "镜像", "数据库")) return "deployed_code";
        if (ContainsAny(value, "berry", "gem", "refill", "草莓", "水晶")) return "blur_on";
        if (ContainsAny(value, "bolt", "电气", "螺栓")) return "bolt";
        return TabIconPool[(int)(StableHash(id + "|" + title) % (uint)TabIconPool.Length)];
    }

    private static bool ContainsAny(string value, params string[] fragments) =>
        fragments.Any(fragment => value.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static uint StableHash(string value) {
        uint hash = 2166136261;
        foreach (char character in value) {
            hash ^= character;
            hash *= 16777619;
        }
        return hash;
    }

    private static string UiText(string key, string fallback) {
        string value = Dialog.Clean(key);
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"{{{key}}}"
            ? fallback
            : value;
    }

    /// <summary>
    /// Dialog lookup that preserves <c>{0}</c> placeholders;
    /// <see cref="Dialog.Clean"/> strips them.
    /// </summary>
    private static string UiTextFormat(string key, string fallback) {
        string value = Dialog.Has(key) ? Dialog.Get(key) : "";
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"[{key}]"
            ? fallback
            : value;
    }

    private delegate IEnumerator GotoRoutineOrig(Overworld self, Oui next);
    private delegate IEnumerator GotoRoutineDetour(GotoRoutineOrig orig, Overworld self, Oui next);

    private sealed class ModTab(string id, string title, string version, List<TextMenu.Item> items,
        bool pinnable) {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public string Version { get; } = version;
        public List<TextMenu.Item> Items { get; } = items;
        public string Icon { get; } = ResolveTabIcon(id, title);
        public int AccentIndex { get; } = (int)(StableHash(id) % (uint)TabAccentSeeds.Length);
        public bool Pinnable { get; } = pinnable;
        public int Selection { get; set; } = -1;
    }

    private readonly record struct TabVisual(string Icon, Color Accent);

    private sealed class StringSettingEntry(
        string displayName,
        TextMenu.Item item,
        Func<string> getter,
        Action<string> setter,
        int minLength,
        int maxLength
    ) {
        public string DisplayName { get; } = displayName;
        public TextMenu.Item Item { get; } = item;
        public Func<string> Getter { get; } = getter;
        public Action<string> Setter { get; } = setter;
        public int MinLength { get; } = minLength;
        public int MaxLength { get; } = maxLength;

        public string Value() => Getter();
    }

    private readonly record struct OptionSnapshot(
        string Label,
        OptionKind Kind,
        int Index,
        List<string> Options,
        List<object> Entries,
        FieldInfo IndexField,
        FieldInfo? PreviousIndexField,
        FieldInfo? ChangeField
    );

    private sealed class OptionMetadata {
        public bool Valid;
        public FieldInfo? LabelField;
        public FieldInfo? IndexField;
        public FieldInfo? PreviousIndexField;
        public FieldInfo? ValuesField;
        public FieldInfo? ChangeField;
        public Delegate? Change;
        public OptionKind Kind;
        public readonly List<string> Labels = [];
        public readonly List<object> Entries = [];
    }

    private readonly record struct IntSliderSnapshot(
        string Label,
        int Value,
        int Minimum,
        int Maximum
    );

    private readonly record struct RowEntry(
        TextMenu.Item Item,
        TextMenuExt.EaseInSubHeaderExt? Description
    );

    private readonly record struct RowPlacement(
        TextMenu.Item Item,
        TextMenuExt.EaseInSubHeaderExt? Description,
        MaterialRect Rect
    );

    private readonly record struct CompositePlacement(
        TextMenu.Item Container,
        TextMenu.Item Item,
        int Index,
        MaterialRect Rect
    );

    private readonly record struct PopupDescriptionLayout(
        TextMenuExt.EaseInSubHeaderExt Description,
        List<string> Lines,
        float Width,
        float Height
    );

    private enum CloseDestination {
        None,
        PauseMenu,
        Game
    }

    private enum SearchTarget {
        None,
        Tabs,
        Settings
    }

    private readonly record struct ModOptionsLayout(
        MaterialRect Frame,
        MaterialRect Header,
        MaterialRect Navigation,
        MaterialRect TabSearch,
        MaterialRect NavigationItems,
        MaterialRect Content,
        MaterialRect ContentHeader,
        MaterialRect SettingSearch,
        MaterialRect Rows
    ) {
        public static ModOptionsLayout Create(float transition) {
            MaterialSplitPageLayout page = MaterialSplitPageLayout.Create(transition);
            MaterialRect tabSearch = new(
                page.Navigation.X + 12f,
                page.Navigation.Y + 14f,
                page.Navigation.Width - 24f,
                52f
            );
            MaterialRect navigationItems = page.NavigationItems(116f);
            MaterialRect contentHeader = page.ContentHeader;
            MaterialRect settingSearch = new(
                contentHeader.Right - 430f,
                contentHeader.Center.Y - 23f,
                430f,
                46f
            );
            return new ModOptionsLayout(page.Frame, page.Header, page.Navigation, tabSearch,
                navigationItems, page.Content, contentHeader, settingSearch, page.ContentBody);
        }

        public MaterialRect Tab(int index, float scrollOffset) =>
            MaterialSplitPageLayout.Tab(NavigationItems, index, scrollOffset);
    }
}
