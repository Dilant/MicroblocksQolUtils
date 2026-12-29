using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Full-screen text entry prompt with letters and numbers/symbols pages.</summary>
internal sealed partial class TextEntryOverlay : Entity {
    private const float PanelX = 260f;
    private const float PanelY = 120f;
    private const float PanelWidth = 1400f;
    private const float PanelHeight = 720f;
    private const float PanelInset = 40f;
    private const float FieldOffsetY = 84f;
    private const float FieldHeight = 88f;
    private const float KeyboardOffsetY = 236f;
    private const float KeyGap = 12f;
    private const float KeyHeight = 104f;
    private const float RepeatDelay = 0.36f;
    private const float RepeatInterval = 0.08f;
    // DAS/ARR frames at 60 Hz.
    private const int NavFirstRepeatFrames = 22;
    private const int NavRepeatFrames = 6;
    // At most one sound per interval.
    private const float AudioInterval = 0.08f;

    // Error text tone.
    private static readonly Color ErrorTextColor = new(255, 180, 171);
    // Functional key tints.
    private static readonly Color AcceptKeyColor = new(64, 104, 66);
    private static readonly Color AcceptKeyActiveColor = new(66, 188, 76);
    private static readonly Color CancelKeyColor = new(132, 58, 58);
    private static readonly Color CancelKeyActiveColor = new(232, 64, 64);

    // Both pages share these rows.
    private const string LettersRow0 = "qwertyuiop";
    private const string LettersRow1 = "asdfghjkl";
    private const string LettersRow2 = "zxcvbnm";
    private const string HintsRow0 = "1234567890";
    private const string HintsRow1 = "~@#!%&*()";
    private const string HintsRow2 = "'/-_:;?";

    // Fixed glyph size for every key, independent of the UI font scale.
    private const float KeyLabelScale = 0.70f;
    private const float KeyHintScale = 0.60f;
    // Input text is larger than the rest of the panel.
    private const float FieldTextScale = 0.54f;

    private readonly string title;
    private readonly int maxLength;
    private readonly int minLength;
    private readonly Func<string, bool> commit;
    private readonly Action<bool> closed;
    private readonly MaterialPalette palette = MaterialPalette.FromSeed(new Color(126, 99, 184));

    private TextEditBuffer edit;
    private Page page = Page.Letters;
    private bool fieldFocused;
    // Set once the stick centers; a downward push only leaves the field when this is true.
    private bool fieldExitReady = true;
    private bool upper;
    private Key[][] rows = [];
    private int cursorRow;
    private int cursorColumn;
    // Horizontal center of the focused key, used when leaving the field downward.
    private float cursorX;
    private int hoverRow = -1;
    private int hoverColumn = -1;
    private bool mouseOverField;
    // True while the pointer moved last; hides the hover highlight once the gamepad is used.
    private bool pointerActive;
    // Per-frame classified direction and auto-repeat state.
    private readonly StickDirectionFilter stickFilter = new();
    private int inputDirX;
    private int inputDirY;
    private int navDirX;
    private int navDirY;
    private int navFrames;
    private bool navActive;
    private bool navRepeating;
    // True when the current hold began on the field.
    private bool navFromField;
    private string imeText = "";
    private float repeatHold;
    private float repeatTimer;
    private float audioCooldown;
    // Submit error while the field is invalid.
    private TextEditError? error;
    private bool opened;
    private readonly TextCaretBlink blink = new();
    private readonly TextKeyRepeat leftRepeat = new();
    private readonly TextKeyRepeat rightRepeat = new();

    public TextEntryOverlay(
        string title,
        string initial,
        int maxLength,
        int minLength,
        Func<string, bool> commit,
        Action<bool> closed
    ) {
        this.title = title;
        this.maxLength = Math.Max(1, maxLength);
        this.minLength = Math.Clamp(minLength, 0, this.maxLength);
        this.commit = commit;
        this.closed = closed;
        // The limit only applies to new input; an existing longer value is kept.
        edit = new TextEditBuffer(initial ?? "", this.maxLength);
        RebuildRows();
        Tag = Tags.HUD | Tags.PauseUpdate;
        Depth = -3_000_000;
    }

    public string Buffer => edit.Text;

    public override void Added(Scene scene) {
        base.Added(scene);
        opened = true;
        blink.Reset();
        TextInput.OnInput += OnTextInput;
        TextInputEXT.TextEditing += OnEditing;
        MaterialTextInputFocus.Focus(this);
    }

    public override void Removed(Scene scene) {
        TextInput.OnInput -= OnTextInput;
        TextInputEXT.TextEditing -= OnEditing;
        MaterialTextInputFocus.Blur(this);
        base.Removed(scene);
    }

    private void OnTextInput(char character) {
        bool changed;
        if (character == '\b') {
            changed = edit.Backspace();
        } else if (!char.IsControl(character)) {
            changed = edit.Insert(character);
        } else {
            return;
        }
        FocusFieldFromKeyboard();
        if (!changed) {
            PlayThrottled("event:/ui/main/button_invalid");
            return;
        }
        imeText = "";
        RefreshError();
        blink.Reset();
        PlayThrottled("event:/ui/main/button_select");
    }

    private void OnEditing(string? text, int start, int length) {
        _ = start;
        _ = length;
        imeText = text ?? "";
        FocusFieldFromKeyboard();
        blink.Reset();
    }

    public override void Update() {
        base.Update();
        audioCooldown = Math.Max(0f, audioCooldown - Engine.RawDeltaTime);
        blink.Advance(Engine.RawDeltaTime);
        if (!opened) return;

        (inputDirX, inputDirY) = ReadDirection();

        if (Input.MenuCancel.Pressed || MaterialTextInputFocus.Pressed(Keys.Escape)) {
            Cancel();
            return;
        }
        // A physical Enter accepts the text; the gamepad confirm types the focused key.
        if (MaterialTextInputFocus.Pressed(Keys.Enter)) {
            Accept();
            return;
        }
        UpdateKeyboardCaret();
        UpdateHover();
        if (Input.MenuConfirm.Pressed) {
            if (pointerActive) {
                // With no highlight, the first confirm only restores the focus indicator.
                bool noHighlight = hoverRow < 0 && !mouseOverField;
                pointerActive = false;
                if (noHighlight) return;
            }
            if (fieldFocused) {
                Accept();
            } else {
                PressKey(rows[cursorRow][cursorColumn]);
            }
            return;
        }
        UpdateNavigation();
        UpdateLongPress();
    }

    /// <summary>Keyboard input moves the highlight onto the field.</summary>
    private void FocusFieldFromKeyboard() {
        fieldFocused = true;
        fieldExitReady = true;
        pointerActive = false;
    }

    /// <summary>Keyboard editing of the field, shared with the other text fields.</summary>
    private void UpdateKeyboardCaret() {
        if (TextEditShortcuts.Handle(edit)) {
            FocusFieldFromKeyboard();
            imeText = "";
            RefreshError();
            blink.Reset();
            return;
        }
        bool extend = MaterialTextInputFocus.ShiftDown;
        bool left = leftRepeat.Update(MaterialTextInputFocus.Down(Keys.Left), Engine.RawDeltaTime);
        bool right = rightRepeat.Update(MaterialTextInputFocus.Down(Keys.Right), Engine.RawDeltaTime);
        bool moved = true;
        if (left) edit.MoveLeft(extend);
        else if (right) edit.MoveRight(extend);
        else if (MaterialTextInputFocus.Pressed(Keys.Home)) edit.MoveHome(extend);
        else if (MaterialTextInputFocus.Pressed(Keys.End)) edit.MoveEnd(extend);
        else if (MaterialTextInputFocus.Pressed(Keys.Delete)) edit.Delete();
        else moved = false;
        if (!moved) return;
        FocusFieldFromKeyboard();
        imeText = "";
        blink.Reset();
    }

    private void UpdateHover() {
        Vector2 mouse = MaterialTouch.Position;
        MaterialRect field = FieldRect(new MaterialRect(PanelX, PanelY, PanelWidth, PanelHeight));
        mouseOverField = field.Contains(mouse);
        hoverRow = RowAt(mouse);
        hoverColumn = hoverRow >= 0 ? ColumnAt(hoverRow, mouse) : -1;

        // Follow the pointer only when it actually moves or taps.
        if (MaterialTouch.WasMoved || MaterialTouch.PressedLeftButton) {
            pointerActive = true;
            if (mouseOverField) {
                fieldFocused = true;
                fieldExitReady = true;
            } else if (hoverRow >= 0) {
                fieldFocused = false;
                cursorRow = hoverRow;
                cursorColumn = hoverColumn;
                SyncCursorX();
            }
            // Over empty space the last focus is kept but not drawn.
        }

        if (!MaterialTouch.PressedLeftButton) return;
        if (mouseOverField) {
            SetCursorFromPointer(mouse, field);
        } else if (hoverRow >= 0) {
            PressKey(rows[hoverRow][hoverColumn]);
        }
    }

    private void SetCursorFromPointer(Vector2 mouse, MaterialRect field) {
        float textWidth = field.Width - 100f;
        TextEditGeometry.TextWindow window = TextEditGeometry.Window(edit, textWidth,
            FieldTextScale, UiFontWeight.Bold);
        int index = TextEditGeometry.IndexFromX(edit, mouse.X - (field.X + 24f), window,
            FieldTextScale, UiFontWeight.Bold);
        edit.SetCursor(index, MaterialTextInputFocus.ShiftDown);
        imeText = "";
        blink.Reset();
    }

    private static int Axis(bool negative, bool positive) =>
        (positive ? 1 : 0) - (negative ? 1 : 0);

    /// <summary>Classifies the strongest stick, falling back to the D-pad/keyboard.</summary>
    private (int dx, int dy) ReadDirection() {
        Vector2 stick = Vector2.Zero;
        foreach (var pad in MInput.GamePads) {
            if (!pad.Attached) continue;
            Vector2 candidate = pad.GetLeftStick(0f);
            if (candidate.LengthSquared() > stick.LengthSquared()) stick = candidate;
        }
        StickDirection direction = stickFilter.Update(stick.X, stick.Y);
        if (direction != StickDirection.Neutral) {
            return direction switch {
                StickDirection.Right => (1, 0),
                StickDirection.DownRight => (1, 1),
                StickDirection.Down => (0, 1),
                StickDirection.DownLeft => (-1, 1),
                StickDirection.Left => (-1, 0),
                StickDirection.UpLeft => (-1, -1),
                StickDirection.Up => (0, -1),
                _ => (1, -1)
            };
        }
        // Any stick deflection owns navigation; the D-pad mapping mirrors the stick.
        if (stick.LengthSquared() >= stickFilter.ReleaseMagnitude * stickFilter.ReleaseMagnitude) {
            return (0, 0);
        }
        return (Axis(Input.MenuLeft.Check, Input.MenuRight.Check),
            Axis(Input.MenuUp.Check, Input.MenuDown.Check));
    }

    private void PlayThrottled(string path) {
        if (audioCooldown > 0f) return;
        audioCooldown = AudioInterval;
        Audio.Play(path);
    }

    private void Accept() {
        if (edit.Text.Length < minLength) {
            error = TextEditError.TooShort(minLength);
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        if (!commit(edit.Text)) {
            error = TextEditError.SaveFailed;
            Audio.Play("event:/ui/main/button_invalid");
            return;
        }
        Close(accepted: true);
    }

    private void Cancel() {
        Audio.Play("event:/ui/main/button_back");
        Close(accepted: false);
    }

    private void Close(bool accepted) {
        if (!opened) return;
        opened = false;
        closed(accepted);
        RemoveSelf();
    }

    /// <summary>Touch targets published by the owning page while this prompt is open.</summary>
    public IEnumerable<MaterialInteractionTarget> InteractionTargets() {
        yield return new MaterialInteractionTarget("text-entry.field",
            FieldRect(new MaterialRect(PanelX, PanelY, PanelWidth, PanelHeight)));
        for (int row = 0; row < rows.Length; row++) {
            for (int column = 0; column < rows[row].Length; column++) {
                yield return new MaterialInteractionTarget($"text-entry.key.{row}.{column}",
                    KeyRect(row, column),
                    Focused: !pointerActive && !fieldFocused && cursorRow == row
                        && cursorColumn == column);
            }
        }
    }
}
