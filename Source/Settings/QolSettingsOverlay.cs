using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay : Entity, IMaterialAcrylicPage {
    private const float ScreenWidth = 1920f;
    private const float ScreenHeight = 1080f;
    private const int Columns = 2;
    private const float RowHeight = 92f;
    private const float RowGap = 12f;
    private const float RecorderHeroHeight = 150f;
    private const float RecorderFileHeight = 104f;
    private const float RecorderSettingHeight = 92f;
    private const float DropdownItemHeight = 42f;
    private const int DropdownMaxVisibleItems = 7;
    private const float ProfilerRowHeight = 84f;
    private const float ProfilerRowGap = 10f;
    private const float ProfilerScrollStep = (ProfilerRowHeight + ProfilerRowGap) * 2f;

    private static QolSettingsOverlay? activePage;

    private readonly Level level;
    private readonly int returnIndex;
    private readonly bool minimal;
    private readonly bool oldAllowHudHide;
    private readonly List<SettingsTab> tabs;
    private readonly MaterialScrollController rowScroll = new();
    private readonly MaterialScrollViewport rowViewport = new("mqol-settings-rows");
    private readonly MaterialMotionController motion = new();
    private int selectedTab;
    private int selectedRow;
    private float inputDelay = 0.16f;
    internal bool AcceptsTouch => Visible && Active && bindingConfig is null && inputDelay <= 0
        && closeDestination == CloseDestination.None && ease > 0.99f;
    private string TouchContext => $"qol:{selectedTab}:{recorderSettingsSection}:{recordingLibraryKind}:{dropdownRow?.GetHashCode()}:{pendingRecordingDelete?.GetHashCode()}";
    private float ease;
    private float contentEase = 1f;
    private Entity? bindingConfig;
    private SettingRow? editingRow;
    private string editBuffer = "";
    private string imeText = "";
    private bool textInputSubscribed;
    private float editError;
    private readonly TextCaretBlink editBlink = new();
    // The closing click only moves the highlight; it does not activate the row.
    private bool skipClickAfterEditExit;
    private SettingRow? draggedSlider;
    private SettingRow? dropdownRow;
    private int dropdownHighlight;
    private int dropdownFirstVisible;
    private CloseDestination closeDestination;
    private readonly List<RecordingLibraryEntry> recordingFiles = [];
    private RecorderSettingsSection recorderSettingsSection;
    private List<SettingRow>? visibleRecorderRows;
    private RecorderSettingsSection? visibleRecorderSection;
    private AutoRecordingMode visibleAutoMode;
    private int autoRecordingCount;
    private RecordingLibraryKind recordingLibraryKind = RecordingLibraryKind.Full;
    private int fullRecordingCount;
    private int deathReplayCount;
    private int recorderSelectedItem;
    private float recordingRefreshTimer;
    private RecordingLibraryEntry? pendingRecordingDelete;
    private string recordingNotice = "";
    private float recordingNoticeTimer;

    public static QolSettingsOverlay? ActivePage => activePage is { Scene: not null, Visible: true }
        ? activePage
        : null;

    public bool SuppressNormalRender { get; set; }

    public QolSettingsOverlay(Level level, int returnIndex, bool minimal, bool oldAllowHudHide) {
        this.level = level;
        this.returnIndex = returnIndex;
        this.minimal = minimal;
        this.oldAllowHudHide = oldAllowHudHide;
        tabs = BuildTabs();
        foreach (SettingRow row in tabs.SelectMany(tab => tab.Rows)) row.InitializeVisuals();
        Tag = Tags.HUD | Tags.PauseUpdate | Tags.TransitionUpdate;
        Depth = -2_000_000;
    }

    public override void Added(Scene scene) {
        base.Added(scene);
        activePage = this;
        RefreshRecordingFiles();
    }

    public override void Removed(Scene scene) {
        if (activePage == this) activePage = null;
        bindingConfig?.RemoveSelf();
        bindingConfig = null;
        ReleaseFocusedInput();
        rowViewport.Dispose();
        motion.Dispose();
        base.Removed(scene);
    }

    public override void Update() {
        MaterialTouch.BeginUpdate(this);
        base.Update();
        ease = Calc.Approach(ease, closeDestination == CloseDestination.None ? 1f : 0f,
            Engine.RawDeltaTime * 7.5f);
        contentEase = Calc.Approach(contentEase, 1f, Engine.RawDeltaTime * 9f);
        editError = Calc.Approach(editError, 0f, Engine.RawDeltaTime * 4f);
        editBlink.Advance(Engine.RawDeltaTime);
        if (!MaterialTouch.CheckLeftButton) skipClickAfterEditExit = false;
        recordingNoticeTimer = Math.Max(0f, recordingNoticeTimer - Engine.RawDeltaTime);
        recordingRefreshTimer -= Engine.RawDeltaTime;
        if (IsRecorderTab && IsRecorderLibrary && recordingRefreshTimer <= 0f) RefreshRecordingFiles();

        if (bindingConfig is not null) {
            // The key/button config screen handles its own input; do not leave the hidden
            // setting rows alive as touch targets underneath it.
            MaterialTouch.Suppress(this, motion, TouchContext);
            return;
        }

        OverlayLayout layout = OverlayLayout.Create(1f - Ease.CubeOut(ease));
        rowScroll.Update(MaxRowScroll(layout));
        UpdateRowAnimations(layout);
        UpdateInteractions(layout);

        if (closeDestination != CloseDestination.None) {
            if (ease <= 0.001f) FinishClose();
            return;
        }

        if (pendingRecordingDelete is not null) {
            UpdateRecordingDeleteModal();
            return;
        }

        inputDelay -= Engine.DeltaTime;
        if (editingRow is not null) {
            if (UpdateTextEdit(layout)) return;
            // Keep going this frame so the highlight follows the pointer; it only selects.
            skipClickAfterEditExit = true;
        }
        if (draggedSlider is not null) {
            UpdateSliderDrag(layout);
            if (draggedSlider is not null) return;
        }
        if (inputDelay > 0f) return;

        if (dropdownRow is not null) {
            UpdateDropdown(layout);
            return;
        }

        if (Input.Pause.Pressed) {
            BeginClose(CloseDestination.Game);
            return;
        }
        if (Input.MenuCancel.Pressed || Input.ESC.Pressed || MInput.Keyboard.Pressed(Keys.Escape)) {
            BeginClose(CloseDestination.PauseMenu);
            return;
        }
        if (MaterialTabNavigation.TryGetShiftVerticalDirection(out int tabDirection)) {
            SelectTab(selectedTab + tabDirection);
            return;
        }

        if (IsRecorderTab) {
            UpdateRecorderPage(layout);
            return;
        }

        if (IsProfilerTab) {
            if (Input.MenuLeft.Pressed) SetProfilerSimpleMode(true);
            else if (Input.MenuRight.Pressed) SetProfilerSimpleMode(false);
            if (Input.MenuUp.Pressed) rowScroll.Scroll(-ProfilerScrollStep, MaxRowScroll(layout));
            else if (Input.MenuDown.Pressed) rowScroll.Scroll(ProfilerScrollStep, MaxRowScroll(layout));
            if (Input.MenuConfirm.Pressed
                || MInput.Keyboard.Pressed(Keys.Enter)
                || MInput.Keyboard.Pressed(Keys.Space)) StartProfilerSampling();
            UpdateMouse(layout);
            return;
        }

        if (CurrentRows.Count > 0) {
            if (Input.MenuUp.Pressed) SelectRow(selectedRow - 1);
            else if (Input.MenuDown.Pressed) SelectRow(selectedRow + 1);
            else if (Input.MenuLeft.Pressed) AdjustSelected(-1);
            else if (Input.MenuRight.Pressed) AdjustSelected(1);
            else if (Input.MenuConfirm.Pressed
                || MInput.Keyboard.Pressed(Keys.Enter)
                || MInput.Keyboard.Pressed(Keys.Space)) ActivateSelected();
        }
        UpdateMouse(layout);
    }

    public override void Render() {
        base.Render();
        if (SuppressNormalRender) return;
        RenderMaterialContent(acrylicActive: false);
    }

    public void RenderMaterialContent(bool acrylicActive) {
        if (ease <= 0f) return;
        OverlayLayout layout = OverlayLayout.Create(1f - Ease.CubeOut(ease));
        MaterialPalette palette = MaterialPalette.FromSeed(new Color(126, 99, 184));
        Draw.Rect(0f, 0f, ScreenWidth, ScreenHeight, palette.Scrim * (0.90f * ease));

        MaterialSplitPageChrome.RenderHeader(layout.Header, "dashboard",
            "Microblock 的 QOL 工具", palette, ease);

        RenderNavigation(layout, palette);
        RenderContent(layout, palette);
        if (dropdownRow is not null) RenderDropdown(layout, palette);

        if (pendingRecordingDelete is not null) RenderRecordingDeleteModal(palette);
        MaterialUiKit.Cursor(MaterialTouch.Position, palette, ease);
    }

    private void SelectTab(int index) {
        int next = (index % tabs.Count + tabs.Count) % tabs.Count;
        if (next == selectedTab) return;
        selectedTab = next;
        selectedRow = 0;
        rowScroll.Reset();
        contentEase = 0f;
        draggedSlider = null;
        dropdownRow = null;
        if (IsRecorderTab) RefreshRecordingFiles();
        Audio.Play("event:/ui/main/rollover_down");
    }

    private void SelectRow(int index) {
        int count = CurrentRows.Count;
        if (count == 0) return;
        selectedRow = (index % count + count) % count;
        EnsureRowVisible();
        Audio.Play("event:/ui/main/rollover_down");
    }

    private float MaxRowScroll(OverlayLayout layout) {
        if (IsRecorderTab) return Math.Max(0f, RecorderContentHeight(layout) - RecorderViewport(layout).Height);
        if (IsProfilerTab) return ProfilerMaxScroll(layout);
        int bands = (CurrentRows.Count + Columns - 1) / Columns;
        float contentHeight = bands == 0 ? 0f : bands * RowHeight + (bands - 1) * RowGap;
        return Math.Max(0f, contentHeight - layout.Rows.Height);
    }

    private void BeginClose(CloseDestination destination) {
        if (closeDestination != CloseDestination.None) return;
        if (editingRow is not null) editingRow.CommitEdit!(editBuffer);
        editingRow = null;
        closeDestination = destination;
        draggedSlider = null;
        dropdownRow = null;
        ReleaseFocusedInput();
        Audio.Play("event:/ui/main/button_back");
    }

    private void FinishClose() {
        CloseDestination destination = closeDestination;
        closeDestination = CloseDestination.None;
        level.AllowHudHide = oldAllowHudHide;
        RemoveSelf();
        if (destination == CloseDestination.PauseMenu) level.Pause(returnIndex, minimal);
        else level.Paused = false;
        MicroblocksQolUtilsModule.Instance.SaveSettings();
    }

    private List<SettingRow> CurrentRows {
        get {
            if (!IsRecorderTab) return tabs[selectedTab].Rows;
            AutoRecordingMode mode = MicroblocksQolUtilsModule.Settings.AutomaticRecording;
            if (visibleRecorderRows is null || visibleRecorderSection != recorderSettingsSection || visibleAutoMode != mode) {
                visibleRecorderRows = tabs[selectedTab].Rows.Where(row => row.IsVisible?.Invoke() != false).ToList();
                visibleRecorderSection = recorderSettingsSection;
                visibleAutoMode = mode;
            }
            return visibleRecorderRows;
        }
    }


    private bool IsProfilerTab => tabs[selectedTab].ProfilerPage;

    private bool IsRecorderLibrary => recorderSettingsSection == RecorderSettingsSection.Library;

    private bool IsRecorderTab => tabs[selectedTab].RecorderPage;

    private static bool RecorderActive => AutoRecorder.ManualMode || AutoRecorder.IsRecording;
}
