using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;
using MonoMod.RuntimeDetour;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect : Oui, IMaterialAcrylicPage {
    private const float ScreenWidth = 1920f;
    private const float ScreenHeight = 1080f;
    private const int Columns = 4;
    private const float CardHeight = 164f;
    private const float CardHorizontalGap = 18f;
    private const float CardVerticalGap = 18f;
    private const string RecentGroupId = "__microblocks_recently_played";
    private const float GroupHeaderHeight = 58f;
    private const float GroupHeaderGap = 12f;
    private const float GroupVerticalGap = 24f;
    private const float MetadataTagHeight = 28f;
    private static readonly Regex CollabTagRegex = new(
        "^{cu2_tag(\\s+(?<key>\\w+)=\"(?<value>[^\"]+)\")*}\\s*(?<text>.*)$",
        RegexOptions.Compiled
    );
    private static readonly Regex DialogCommandRegex = new("\\{[^}]*}", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new("[ \\t]+", RegexOptions.Compiled);

    private static Hook? gotoRoutineHook;
    private static bool hookFailed;
    private static bool replaceNextChapterSelect;
    private static bool materialSessionActive;

    private readonly List<ChapterEntry> allEntries = [];
    private readonly List<ChapterEntry> entries = [];
    private readonly List<LevelSetEntry> levelSets = [];
    private readonly List<ChapterEntry> ungroupedEntries = [];
    private readonly List<ChapterSection> sections = [];
    private readonly Dictionary<string, bool> collapsedSections = new(StringComparer.Ordinal);
    private readonly MaterialScrollController cardScroll = new();
    private readonly MaterialScrollController levelSetScroll = new();
    private readonly MaterialScrollViewport cardViewport = new("mqol-chapter-cards");
    private readonly MaterialScrollViewport levelSetViewport = new("mqol-chapter-levelsets");
    private readonly MaterialMotionController motion = new();
    private int selectedIndex;
    private int selectedLevelSet;
    private float ease;
    private bool display;
    private Color paletteSeed = new(126, 99, 184);
    private string searchText = "";
    internal bool AcceptsTouch => Visible && Active && Focused && display && ease > 0.99f;
    private string TouchContext => $"chapters:{selectedLevelSet}:{searchText}";
    private string imeText = "";
    private bool searchFocused;
    private readonly TextCaretBlink searchBlink = new();

    public bool SuppressNormalRender { get; set; }

    internal static MaterialChapterSelect? ActivePage {
        get {
            if (Engine.Scene is not Overworld overworld) return null;
            MaterialChapterSelect? page = overworld.Current as MaterialChapterSelect
                ?? overworld.Next as MaterialChapterSelect;
            return page is { Visible: true } ? page : null;
        }
    }

    public static void Load() {
        if (gotoRoutineHook is not null || hookFailed) return;
        try {
            On.Celeste.OuiFileSelectSlot.OnContinueSelected += FileSelectContinue;
            MethodInfo method = typeof(Overworld).GetMethod(
                "GotoRoutine",
                BindingFlags.Instance | BindingFlags.NonPublic
            ) ?? throw new MissingMethodException(typeof(Overworld).FullName, "GotoRoutine");
            gotoRoutineHook = new Hook(method, (GotoRoutineDetour)DetourGotoRoutine);
        } catch (Exception exception) {
            On.Celeste.OuiFileSelectSlot.OnContinueSelected -= FileSelectContinue;
            hookFailed = true;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialChapterSelect");
        }
    }

    public static void Unload() {
        On.Celeste.OuiFileSelectSlot.OnContinueSelected -= FileSelectContinue;
        gotoRoutineHook?.Dispose();
        gotoRoutineHook = null;
        hookFailed = false;
        replaceNextChapterSelect = false;
        materialSessionActive = false;
    }

    public override bool IsStart(Overworld overworld, Overworld.StartMode start) => false;

    public override IEnumerator Enter(Oui from) {
        Visible = true;
        display = true;
        ease = 0f;
        Overworld.ShowInputUI = false;
        Overworld.Mountain.AllowUserRotation = false;
        Overworld.Maddy.Hide();
        RebuildEntries();
        paletteSeed = entries.Count == 0
            ? new Color(126, 99, 184)
            : entries[Math.Clamp(selectedIndex, 0, entries.Count - 1)].Area.TitleBaseColor;
        materialSessionActive = true;
        Audio.Play("event:/ui/world_map/icon/roll_right");
        yield return null;
    }

    public override IEnumerator Leave(Oui next) {
        display = false;
        SetSearchFocused(false);
        float duration = 0.16f;
        for (float timer = 0f; timer < duration; timer += Engine.DeltaTime) yield return null;
        Visible = false;
        Overworld.ShowInputUI = true;
        Overworld.Mountain.AllowUserRotation = true;
    }

    public override void Update() {
        MaterialTouch.BeginUpdate(this);
        ChapterLayout layout = ChapterLayout.Create(0f);
        cardScroll.Update(MaxCardScroll(layout));
        levelSetScroll.Update(MaxLevelSetScroll(layout));
        ease = Calc.Approach(ease, display ? 1f : 0f, Engine.DeltaTime * 7f);
        searchBlink.Advance(Engine.DeltaTime);
        UpdateInteractions(layout);
        if (Focused && display) UpdateInput();
        base.Update();
    }

    public override void Removed(Scene scene) {
        SetSearchFocused(false);
        cardViewport.Dispose();
        levelSetViewport.Dispose();
        motion.Dispose();
        base.Removed(scene);
    }

    public override void Render() {
        if (SuppressNormalRender) return;
        RenderMaterialContent(acrylicActive: false);
    }

    public void RenderMaterialContent(bool acrylicActive) {
        if (!Visible || ease <= 0f) return;
        ChapterEntry? selected = entries.Count == 0 ? null : entries[Math.Clamp(selectedIndex, 0, entries.Count - 1)];
        MaterialPalette palette = MaterialPalette.FromSeed(paletteSeed);
        float eased = Ease.CubeOut(ease);
        Draw.Rect(0f, 0f, ScreenWidth, ScreenHeight, palette.Scrim * (0.90f * eased));

        ChapterLayout layout = ChapterLayout.Create(1f - eased);

        MaterialSplitPageChrome.RenderHeader(layout.Header, "map",
            UiText.Get("microblocks_qol_chapter_title", "选择章节"), palette, eased);
        RenderSearchBox(palette, layout, eased);

        RenderLevelSets(palette, layout, eased);
        MaterialSplitPageChrome.RenderContentSurface(layout.Content, palette, eased);
        string levelSetTitle = levelSets.Count == 0
            ? UiText.Get("microblocks_qol_chapter_level_sets", "地图集")
            : levelSets[Math.Clamp(selectedLevelSet, 0, levelSets.Count - 1)].Title;
        MaterialSplitPageChrome.RenderContentHeading(layout.ContentHeader, "folder_open",
            levelSetTitle, layout.ContentHeader.Width - 56f, palette.Primary, palette, eased);
        RenderCards(palette, layout, eased);
        RenderSelectedMetadata(palette, selected, layout, eased);
        RenderFooter(palette, selected, layout, eased);
        RenderMouseCursor(palette, eased);
    }

    private void UpdateInput() {
        ChapterLayout layout = ChapterLayout.Create(0f);
        Vector2 mouse = MaterialTouch.Position;
        if (MaterialTouch.PressedLeftButton && layout.Search.Contains(mouse)) {
            SetSearchFocused(true);
            Audio.Play("event:/ui/main/button_select");
            return;
        }
        if (MInput.Keyboard.Check(Keys.LeftControl, Keys.RightControl)
            && MInput.Keyboard.Pressed(Keys.F)) {
            SetSearchFocused(true);
            return;
        }
        if (searchFocused) {
            if (Input.MenuCancel.Pressed || MaterialTextInputFocus.Pressed(Keys.Escape)) {
                SetSearchFocused(false);
            } else if (MaterialTextInputFocus.Pressed(Keys.Enter)) {
                SetSearchFocused(false);
            } else if (MaterialTouch.PressedLeftButton && !layout.Search.Contains(mouse)) {
                SetSearchFocused(false);
            }
            return;
        }

        if (Input.MenuCancel.Pressed || MInput.Keyboard.Pressed(Keys.Escape)) {
            Audio.Play("event:/ui/main/button_back");
            materialSessionActive = false;
            Overworld.Goto<OuiFileSelect>();
            return;
        }

        if (MaterialTabNavigation.TryGetShiftVerticalDirection(out int tabDirection)) {
            SelectLevelSet(selectedLevelSet + tabDirection);
        } else if (entries.Count > 0) {
            if (Input.MenuLeft.Pressed) MoveSelection(-Vector2.UnitX);
            else if (Input.MenuRight.Pressed) MoveSelection(Vector2.UnitX);
            else if (Input.MenuUp.Pressed) MoveSelection(-Vector2.UnitY);
            else if (Input.MenuDown.Pressed) MoveSelection(Vector2.UnitY);
            else if (Input.MenuConfirm.Pressed || MInput.Keyboard.Pressed(Keys.Enter)) ActivateSelected();
        }

        bool inSidebar = layout.Sidebar.Contains(mouse);
        if (MaterialTouch.WheelDelta != 0) {
            if (inSidebar) {
                levelSetScroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * 150f,
                    MaxLevelSetScroll(layout));
            } else {
                cardScroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * 220f,
                    MaxCardScroll(layout));
            }
        }

        if (MaterialTouch.WasMoved || MaterialTouch.PressedLeftButton) {
            int sidebar = SidebarIndexAt(mouse, layout);
            if (sidebar >= 0) {
                if (MaterialTouch.PressedLeftButton) SelectLevelSet(sidebar);
                return;
            }
            int header = SectionHeaderIndexAt(mouse, layout);
            if (header >= 0 && MaterialTouch.PressedLeftButton) {
                ToggleSection(header);
                return;
            }
            int card = CardIndexAt(mouse, layout);
            if (card >= 0) {
                if (selectedIndex != card) {
                    selectedIndex = card;
                    Audio.Play("event:/ui/world_map/icon/roll_right");
                }
                if (MaterialTouch.PressedLeftButton) ActivateSelected();
            }
        }
    }

    private void UpdateInteractions(ChapterLayout layout) {
        List<MaterialInteractionTarget> targets = [
            new MaterialInteractionTarget("chapter.search", layout.Search, Focused: searchFocused,
                TouchKind: "text", TouchText: searchText, TouchTextChanged: value => {
                    searchText = value; SetSearchFocused(false); RebuildEntries();
                })
        ];
        if (!Visible || !display || searchFocused) {
            MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
            return;
        }

        for (int index = 0; index < levelSets.Count; index++) {
            MaterialRect item = layout.SidebarItem(index, levelSetScroll.Offset);
            if (item.Bottom < layout.SidebarItems.Y || item.Y > layout.SidebarItems.Bottom) continue;
            targets.Add(new MaterialInteractionTarget(
                $"chapter.levelset.{levelSets[index].Id}",
                item,
                Focused: index == selectedLevelSet
            ));
        }

        ChapterContentLayout content = BuildContentLayout(layout, cardScroll.Offset);
        foreach (SectionPlacement placement in content.Sections) {
            if (placement.Rect.Bottom < layout.Cards.Y || placement.Rect.Y > layout.Cards.Bottom) continue;
            targets.Add(new MaterialInteractionTarget(
                $"chapter.section.{sections[placement.SectionIndex].Id}", placement.Rect));
        }
        foreach (CardPlacement placement in content.Cards) {
            if (placement.Rect.Bottom < layout.Cards.Y || placement.Rect.Y > layout.Cards.Bottom) continue;
            targets.Add(new MaterialInteractionTarget(
                $"chapter.card.{entries[placement.EntryIndex].Sid}",
                placement.Rect,
                Focused: placement.EntryIndex == selectedIndex
            ));
        }
        MaterialTouch.Publish(this, targets, TouchContext);
        motion.Update(targets);
    }

    private void MoveSelection(Vector2 direction) {
        if (entries.Count == 0) return;
        ChapterLayout layout = ChapterLayout.Create(0f);
        List<CardPlacement> placements = BuildContentLayout(layout, 0f).Cards;
        CardPlacement? current = placements.FirstOrDefault(item => item.EntryIndex == selectedIndex);
        if (current is null) return;

        int next = selectedIndex;
        float bestScore = float.MaxValue;
        foreach (CardPlacement candidate in placements) {
            if (candidate.EntryIndex == selectedIndex) continue;
            Vector2 offset = candidate.Rect.Center - current.Rect.Center;
            float primary = Vector2.Dot(offset, direction);
            if (primary <= 1f) continue;
            float secondary = Math.Abs(Vector2.Dot(offset,
                direction.X == 0f ? Vector2.UnitX : Vector2.UnitY));
            if (direction.X != 0f && secondary > CardHeight * 0.45f) continue;
            float score = primary * 1000f + secondary;
            if (score >= bestScore) continue;
            bestScore = score;
            next = candidate.EntryIndex;
        }
        if (next == selectedIndex) return;
        selectedIndex = next;
        Audio.Play(direction.X < 0f || direction.Y < 0f
            ? "event:/ui/world_map/icon/roll_left"
            : "event:/ui/world_map/icon/roll_right");
        EnsureSelectionVisible();
    }

    private void ActivateSelected() {
        SaveData? save = SaveData.Instance;
        if (entries.Count == 0 || save is null) {
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        ChapterEntry entry = entries[selectedIndex];
        AreaKey area = entry.Area.ToKey();
        Audio.Play("event:/ui/world_map/icon/select");
        save.LastArea_Safe = area;
        AlignSelectedAreaStats(save, area);
        Logger.Log(LogLevel.Info, "MicroblocksQolUtils/ChapterSelect",
            $"Selected {entry.Sid} area={entry.Area.ID} levelSet={entry.LevelSet}");

        // Use CollabUtils' stored-session path instead of the vanilla chapter panel.
        if (CollabUtils2Bridge.HasSavedState(entry.Sid)) {
            Focused = false;
            Add(new Coroutine(ResumeSavedCollabSession(entry)));
            return;
        }

        // Leave saving to the normal game flow.
        Overworld.Goto<OuiChapterPanel>();
    }

    private void OnTextInput(char character) {
        if (!searchFocused) return;
        if (character == '\b') {
            if (searchText.Length > 0) searchText = searchText[..^1];
        } else if (!char.IsControl(character) && searchText.Length < 80) {
            searchText += character;
        } else {
            return;
        }
        imeText = "";
        searchBlink.Reset();
        FilterEntries(keepArea: true);
    }

    private void SetSearchFocused(bool focused) {
        if (searchFocused == focused) return;
        searchFocused = focused;
        if (focused) {
            searchBlink.Reset();
            TextInput.OnInput += OnTextInput;
            TextInputEXT.TextEditing += OnTextEditing;
            MaterialTextInputFocus.Focus(this);
        } else {
            TextInput.OnInput -= OnTextInput;
            TextInputEXT.TextEditing -= OnTextEditing;
            MaterialTextInputFocus.Blur(this);
            imeText = "";
        }
    }

    private void OnTextEditing(string? text, int start, int length) {
        _ = start;
        _ = length;
        if (!searchFocused) return;
        imeText = text ?? "";
        searchBlink.Reset();
    }
}
