using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Celeste.Mod.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;
using MonoMod.RuntimeDetour;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Material replacement for Everest's module options page.</summary>
public sealed partial class MaterialModOptions : Oui, IMaterialAcrylicPage, IMaterialAcrylicOverlay, IMaterialCursorOverlay {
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
    private const float DescriptionDetailsHeight = 30f;
    private const float DescriptionDetailsGap = 6f;
    private const float DescriptionDetailsWidth = 230f;
    private const float DescriptionOverlayScale = 0.34f;
    private const float DescriptionOverlayLineHeight = 32f;
    private const float DescriptionOverlayPadding = 10f;
    private const float RowTextOffset = 58f;
    // Error text uses a lighter tone than the border.
    private static readonly Color ErrorTextColor = new(255, 180, 171);
    private static readonly Color PaletteSeed = new(126, 99, 184);
    private const float DropdownItemHeight = 46f;
    private const int DropdownMaxVisibleItems = 8;
    private const int SearchTextLimit = 80;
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
    private static readonly ConditionalWeakTable<TextMenu.Item, OptionMetadata> optionMetadata = new();

    private readonly List<ModTab> tabs = [];
    private readonly List<ModTab> sourceTabs = [];
    private readonly Dictionary<TextMenu.Item, bool> naturalVisibility = [];
    private readonly Dictionary<TextMenu.Item, ModTab> itemOwners = [];
    private readonly Dictionary<TextMenu.Item, string> favoriteKeys = [];
    private readonly MaterialScrollController tabScroll = new();
    private readonly MaterialScrollController rowScroll = new();
    private readonly MaterialScrollViewport tabViewport = new("mqol-mod-options-tabs");
    private readonly MaterialScrollViewport rowViewport = new("mqol-mod-options-rows");
    private readonly MaterialScrollViewport subpageViewport = new("mqol-mod-options-subpage");
    private readonly MaterialScrollViewport descriptionOverlayViewport = new("mqol-mod-options-description-overlay");
    private readonly MaterialMotionController motion = new();
    private readonly List<SubpageEntry> subpageStack = [];
    private PendingReturn? pendingReturn;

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
    private string TouchContext => $"mods:{selectedTab}:{tabSearch.Text}:{settingSearch.Text}:{IdentityHash(dropdownItem)}:{SubpageTouchKey()}";
    private CloseDestination closeDestination;
    private bool saveStarted;
    private string? savedTabId;
    private int savedItemOrdinal = -1;
    private TextMenu.Item? dropdownItem;
    private TextMenu.Item? draggedSlider;
    private bool pendingMenuRebuild;
    private DescriptionOverlayState? descriptionOverlay;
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
    private bool externalMenuOpen;
    private readonly List<Entity> externalOverlays = [];
    private readonly List<(Entity Entity, bool Visible)> hiddenOverlays = [];
    private readonly Dictionary<TextMenu.Item, StringSettingEntry> stringSettings = [];
    private TextEntryOverlay? textEntry;
    private StringSettingEntry? textEntrySetting;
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
        bool restoring = pendingReturn is { } pending && ReferenceEquals(pending.Source, from);
        PendingReturn? returnState = restoring ? pendingReturn : null;
        pendingReturn = null;
        CloseDescriptionOverlay(playSound: false);
        CloseSubpage(playSound: false);
        BuildMenu(inGame: false);
        AttachMenu();
        RestoreTab(restoring || from is OuiModOptions.ISubmenu);
        if (returnState?.Frames is { Count: > 0 } frames)
            RestoreSubpageFrames(frames);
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
        pendingReturn = next is not null && next is not OuiMainMenu
            ? new PendingReturn(next, CaptureSubpageFrames())
            : null;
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
        CancelInlineEdit(playSound: false);
        CloseTextEntry();
        DetachMenu();
        if (pauseLevel is not null) pauseLevel.AllowHudHide = oldAllowHudHide;
        tabViewport.Dispose();
        rowViewport.Dispose();
        subpageViewport.Dispose();
        descriptionOverlayViewport.Dispose();
        motion.Dispose();
        base.Removed(scene);
    }

    public override void Update() {
        MaterialTouch.BeginUpdate(this);
        base.Update();
        UpdateCore();
        RefreshWarningStates();
    }

    private void UpdateCore() {
        RefreshExternalOverlays();
        ModOptionsLayout layout = ModOptionsLayout.Create(1f - Ease.CubeOut(ease));
        tabScroll.Update(MaxTabScroll(layout));
        if (subpageStack.Count > 0) {
            ModOptionsLayout contentLayout = SubpageContentLayout(layout, out _, out _, out _, out _);
            subpageStack[^1].Scroll.Update(MaxRowScroll(contentLayout));
        } else {
            rowScroll.Update(MaxRowScroll(layout));
        }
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
        if (externalMenuOpen) {
            // The external menu owns input while it is open.
            CancelSliderDrag();
            menu.Focused = false;
            return;
        }
        if (textEntry is { Scene: null }) {
            StringSettingEntry? orphan = textEntrySetting;
            textEntry = null;
            textEntrySetting = null;
            if (orphan is not null) NotifyStringEditorExit(orphan, false);
        }
        if (textEntry is not null) {
            // The text prompt owns input now.
            menu.Focused = false;
            return;
        }
        if (inlineEditing is not null) {
            ModOptionsLayout inlineLayout = subpageStack.Count > 0
                ? SubpageContentLayout(layout, out _, out _, out _, out _)
                : layout;
            if (UpdateInlineEdit(inlineLayout)) {
                menu.Focused = false;
                return;
            }
            // Handle the closing click below so the highlight follows the pointer this frame.
            skipClickAfterInlineExit = true;
        }
        if (pendingMenuRebuild && inlineEditing is null && textEntry is null) {
            pendingMenuRebuild = false;
            RebuildMenuPreservingState();
            layout = ModOptionsLayout.Create(1f - Ease.CubeOut(ease));
            UpdateInteractions(layout);
        }
        bool acceptsInput = pauseLevel is not null || Selected && Focused;
        if (descriptionOverlay is not null) {
            CancelSliderDrag();
            menu.Focused = false;
            if (acceptsInput && inputDelay <= 0f) UpdateDescriptionOverlay(layout);
            return;
        }
        if (subpageStack.Count > 0) {
            menu.Focused = false;
            if (!acceptsInput || inputDelay > 0f) {
                CancelSliderDrag();
                UpdateSubpageMenu();
                return;
            }
            UpdateSubpage(layout);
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

        if (RowConfirmPressed() && menu.Current is { } keyboardItem) {
            ActivateRowKeyboard(keyboardItem, RowGamepadConfirm());
            return;
        }

        bool rowNavigationHandled = HandleRowLeftRightKeyboard(menu.Current);
        UpdateMouse(layout);
        if (subpageStack.Count > 0) {
            FinishSubpageOpenFrame();
            return;
        }
        if (menu!.Current is { } hoverExpanded && IsCompositeMenu(hoverExpanded)
            && IsExpandedComposite(hoverExpanded)) {
            AdoptExpandedSubpage(hoverExpanded);
            FinishSubpageOpenFrame();
            return;
        }
        HandleRowSecondaryAction(menu.Current, layout);
        int previousSelection = menu.Selection;
        bool suppressMenuInput = rowNavigationHandled;
        if (suppressMenuInput) menu.Focused = false;
        if (menu.Current is TextMenuExt.OptionSubMenu) {
            ConsumeMenuButton(Input.MenuLeft);
            ConsumeMenuButton(Input.MenuRight);
        }
        menu.Update();
        if (suppressMenuInput) menu.Focused = true;
        if (menu.Current is { } expanded && IsCompositeMenu(expanded) && IsExpandedComposite(expanded)) {
            AdoptExpandedSubpage(expanded);
            FinishSubpageOpenFrame();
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
            UiText.Get("microblocks_qol_modoptions_title", "模组设置"), palette, alpha);
        int shownTabs = FilteredTabIndices().Count;
        string tabCount = shownTabs == tabs.Count ? tabs.Count.ToString() : $"{shownTabs}/{tabs.Count}";
        MaterialUiKit.Text($"{tabCount} {UiText.Get("microblocks_qol_modoptions_tabs", "个分类")}",
            new Vector2(layout.Header.Right, layout.Header.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Caption, palette.OnSurfaceVariant, alpha, scaleOverride: 0.29f);

        RenderTabs(layout, palette, alpha);
        if (subpageStack.Count > 0) RenderSubpage(layout, palette, alpha);
        else RenderRows(layout, palette, alpha);
        if (dropdownItem is not null) RenderDropdown(layout, palette, alpha);
        if (descriptionOverlay is not null) RenderDescriptionOverlay(layout, palette, alpha);
    }

    void IMaterialCursorOverlay.RenderCursorOverlay() {
        if (!Visible || ease <= 0f || menu is null || textEntry is not null) return;
        float alpha = Ease.CubeOut(ease);
        MaterialPalette palette = MaterialPalette.FromSeed(PaletteSeed);
        MaterialUiKit.Cursor(MaterialTouch.Position, palette, alpha);
    }

    private void BeginClose(CloseDestination destination) {
        if (pauseLevel is null || closeDestination != CloseDestination.None) return;
        CloseDropdown(playSound: false);
        CloseDescriptionOverlay(playSound: false);
        CloseSubpage(playSound: false);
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
            if (ReferenceEquals(material, self.Current)) return EmptyRoutine();
            next = material;
        } else if (next is OuiModOptionString optionString
            && MicroblocksQolUtilsModule.Settings.ReplaceEverestModOptions
            && self.GetUI<MaterialModOptions>() is { } page
            && page.Selected && page.Visible) {
            // GotoRoutine is constructed before the caller runs Init, so the request
            // fields are only populated once this coroutine starts.
            return DeferredStringEntry(orig, self, page, optionString);
        }
        return orig(self, next);
    }

    private static IEnumerator DeferredStringEntry(GotoRoutineOrig orig, Overworld self,
        MaterialModOptions page, OuiModOptionString optionString) {
        if (page.BeginStringEntry(optionString)) yield break;
        yield return orig(self, optionString);
    }

    private static IEnumerator EmptyRoutine() {
        yield break;
    }

    private delegate IEnumerator GotoRoutineOrig(Overworld self, Oui next);
    private delegate IEnumerator GotoRoutineDetour(GotoRoutineOrig orig, Overworld self, Oui next);
}
