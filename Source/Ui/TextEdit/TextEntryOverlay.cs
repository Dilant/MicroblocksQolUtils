using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Full-screen text entry prompt with letters and numbers/symbols pages.</summary>
internal sealed class TextEntryOverlay : Entity {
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

    private enum Page {
        Letters,
        Secondary
    }

    private enum KeyAction {
        Character,
        Shift,
        ToggleSecondary,
        Space,
        Backspace,
        Accept,
        Cancel
    }

    private readonly record struct Key(string Label, char Character, KeyAction Action, string Hint = "",
        float Weight = 1f);

    private readonly string title;
    private readonly int maxLength;
    private readonly int minLength;
    private readonly Func<string, bool> commit;
    private readonly Action closed;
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
        Action closed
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

    private void UpdateNavigation() {
        int dx = inputDirX;
        int dy = inputDirY;
        if ((dx != 0 || dy != 0) && pointerActive) pointerActive = false;

        if (fieldFocused) {
            // Moving sideways or up keeps the field; only a centered stick arms a down exit.
            if (dx != 0 || dy < 0) fieldExitReady = false;
            else if (dy == 0) fieldExitReady = true;
        }

        UpdateDirectionRepeat(dx, dy);
    }

    /// <summary>
    /// Steps the direction with delayed auto-shift; a turn during the pause steps at once, one
    /// during the repeat only swaps the direction.
    /// </summary>
    private void UpdateDirectionRepeat(int dx, int dy) {
        if (dx == 0 && dy == 0) {
            navActive = false;
            navRepeating = false;
            navDirX = 0;
            navDirY = 0;
            navFrames = 0;
            return;
        }
        if (!navActive) {
            navActive = true;
            navRepeating = false;
            navFromField = fieldFocused;
            navDirX = dx;
            navDirY = dy;
            ApplyStepOrLeave(dx, dy);
            navFrames = NavFirstRepeatFrames;
            return;
        }
        if (dx != navDirX || dy != navDirY) {
            navDirX = dx;
            navDirY = dy;
            if (!navRepeating) {
                ApplyNavStep(dx, dy);
                navFrames = NavFirstRepeatFrames;
            }
            return;
        }
        if (navFrames > 0) navFrames--;
        if (navFrames > 0) return;
        ApplyNavStep(navDirX, navDirY);
        navRepeating = true;
        navFrames = NavRepeatFrames;
    }

    /// <summary>First step of a hold; a downward first move from the field leaves it.</summary>
    private void ApplyStepOrLeave(int dx, int dy) {
        if (fieldFocused && navFromField && dy > 0) {
            navFromField = false;
            LeaveField();
            return;
        }
        ApplyNavStep(dx, dy);
    }

    private void ApplyNavStep(int dx, int dy) {
        if (fieldFocused) {
            if (navFromField) {
                // Caret gesture that began in the field: caret only until the stick centers.
                if (dx < 0) {
                    edit.MoveLeft();
                    blink.Reset();
                } else if (dx > 0) {
                    edit.MoveRight();
                    blink.Reset();
                } else if (dy > 0 && fieldExitReady) {
                    LeaveField();
                }
                return;
            }
            // A keyboard-origin hold keeps navigating instead of editing.
            if (dy > 0) LeaveField();
            return;
        }
        if (dy < 0 && cursorRow == 0) {
            // ↑ / ↖ / ↗ from the top row returns to the field.
            fieldFocused = true;
            fieldExitReady = false;
            blink.Reset();
            Audio.Play("event:/ui/main/rollover_down");
            return;
        }
        if (MoveGrid(dx, dy)) Audio.Play("event:/ui/main/rollover_down");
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

    /// <summary>Moves focus from the field down onto the top keyboard row.</summary>
    private void LeaveField() {
        fieldFocused = false;
        cursorRow = 0;
        cursorColumn = ColumnAtX(0, cursorX);
        Audio.Play("event:/ui/main/rollover_down");
    }

    /// <summary>One step: rows 1-3 are a 3x9 grid, rows 0-1 a triangle (down-left, up-right).</summary>
    private bool MoveGrid(int dx, int dy) {
        int last = rows.Length - 1;
        if (dy == 0) {
            if (dx == 0) return false;
            cursorColumn = Wrap(cursorColumn + dx, rows[cursorRow].Length);
            SyncCursorX();
            return true;
        }
        if (dy > 0 && cursorRow == last) {
            // No row below the bottom: diagonals slide sideways instead.
            if (dx == 0) return false;
            cursorColumn = Wrap(cursorColumn + dx, rows[cursorRow].Length);
            SyncCursorX();
            return true;
        }
        int targetRow = cursorRow + dy;
        if (targetRow < 0 || targetRow >= rows.Length) return false;
        int targetColumn;
        if (cursorRow == 0 && dy > 0) {
            int count = rows[targetRow].Length;
            targetColumn = dx < 0 ? Wrap(cursorColumn - 1, count)
                : dx > 0 ? Wrap(cursorColumn, count)
                : Math.Clamp(cursorColumn - 1, 0, count - 1);
        } else if (cursorRow == 1 && dy < 0) {
            int count = rows[targetRow].Length;
            targetColumn = dx < 0 ? cursorColumn : Math.Min(cursorColumn + 1, count - 1);
        } else {
            // The space sits on a cell boundary, so only it takes the half-column diagonal.
            float offset = dy < 0 && cursorRow == last && cursorColumn == 3 ? 0.5f : 1f;
            float column = ColumnOf(cursorRow, cursorColumn) + dx * offset;
            targetColumn = KeyAtColumn(targetRow, column);
        }
        cursorRow = targetRow;
        cursorColumn = targetColumn;
        SyncCursorX();
        return true;
    }

    /// <summary>A key's column on the 3x9 grid.</summary>
    private float ColumnOf(int row, int keyIndex) {
        if (row != rows.Length - 1) return keyIndex;
        return keyIndex switch { 0 => 0f, 1 => 1f, 2 => 2f, 3 => 4.5f, 4 => 7f, _ => 8f };
    }

    /// <summary>The key covering a grid column; ties between two keys go to the right one.</summary>
    private int KeyAtColumn(int row, float column) {
        if (row == rows.Length - 1) {
            if (column < 1f) return 0;
            if (column < 2f) return 1;
            if (column < 3f) return 2;
            if (column < 7f) return 3;
            if (column < 8f) return 4;
            return 5;
        }
        return Math.Clamp((int)MathF.Floor(column + 0.5f), 0, rows[row].Length - 1);
    }

    /// <summary>Remembers the focused key's center so leaving or re-entering the field lines up.</summary>
    private void SyncCursorX() => cursorX = KeyRect(cursorRow, cursorColumn).Center.X;

    /// <summary>Column containing <paramref name="x"/>, or the nearest when it is in a gap.</summary>
    private int ColumnAtX(int row, float x) {
        Key[] keys = rows[row];
        int best = 0;
        float bestDistance = float.MaxValue;
        for (int column = 0; column < keys.Length; column++) {
            MaterialRect rect = KeyRect(row, column);
            float distance = x < rect.X ? rect.X - x : x > rect.Right ? x - rect.Right : 0f;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = column;
        }
        return best;
    }

    private void UpdateLongPress() {
        char character = '\0';
        bool backspace = false;
        bool holding = false;
        if (MaterialTouch.CheckLeftButton && hoverRow >= 0) {
            holding = Repeatable(rows[hoverRow][hoverColumn], out character, out backspace);
        } else if (Input.MenuConfirm.Check && !fieldFocused) {
            holding = Repeatable(rows[cursorRow][cursorColumn], out character, out backspace);
        }
        if (!holding) {
            repeatHold = 0f;
            repeatTimer = 0f;
            return;
        }
        repeatHold += Engine.RawDeltaTime;
        if (repeatHold < RepeatDelay) return;
        repeatTimer += Engine.RawDeltaTime;
        while (repeatTimer >= RepeatInterval) {
            repeatTimer -= RepeatInterval;
            if (character != '\0') {
                // Stop once the field is full.
                if (!edit.Insert(character)) break;
                imeText = "";
                RefreshError();
                blink.Reset();
                PlayThrottled("event:/ui/main/button_select");
            } else if (backspace) {
                if (!edit.Backspace()) break;
                imeText = "";
                RefreshError();
                blink.Reset();
                PlayThrottled("event:/ui/main/button_back");
            } else {
                break;
            }
        }
    }

    /// <summary>Characters, space and backspace repeat; shift and the page toggle do not.</summary>
    private static bool Repeatable(Key key, out char character, out bool backspace) {
        character = '\0';
        backspace = false;
        if (key.Action == KeyAction.Character) {
            character = key.Character;
            return true;
        }
        if (key.Action == KeyAction.Space) {
            character = ' ';
            return true;
        }
        if (key.Action == KeyAction.Backspace) {
            backspace = true;
            return true;
        }
        return false;
    }

    private void PressKey(Key key) {
        switch (key.Action) {
            case KeyAction.Character:
                Append(key.Character);
                break;
            case KeyAction.Shift:
                upper = !upper;
                RebuildRows();
                Audio.Play("event:/ui/main/button_toggle_on");
                break;
            case KeyAction.ToggleSecondary:
                page = page == Page.Letters ? Page.Secondary : Page.Letters;
                RebuildRows();
                Audio.Play("event:/ui/main/button_toggle_on");
                break;
            case KeyAction.Space:
                Append(' ');
                break;
            case KeyAction.Backspace:
                Backspace();
                break;
            case KeyAction.Accept:
                Accept();
                break;
            case KeyAction.Cancel:
                Cancel();
                break;
        }
    }

    private void Append(char character) {
        if (!edit.Insert(character)) {
            PlayThrottled("event:/ui/main/button_invalid");
            return;
        }
        imeText = "";
        RefreshError();
        blink.Reset();
        PlayThrottled("event:/ui/main/button_select");
    }

    /// <summary>Clears a too-short error once the minimum length is reached.</summary>
    private void RefreshError() {
        if (error is { } current && current.IsResolvedBy(edit.Text.Length)) error = null;
    }

    private void PlayThrottled(string path) {
        if (audioCooldown > 0f) return;
        audioCooldown = AudioInterval;
        Audio.Play(path);
    }

    private void Backspace() {
        if (!edit.Backspace()) return;
        imeText = "";
        RefreshError();
        blink.Reset();
        Audio.Play("event:/ui/main/button_back");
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
        Close();
    }

    private void Cancel() {
        Audio.Play("event:/ui/main/button_back");
        Close();
    }

    private void Close() {
        if (!opened) return;
        opened = false;
        closed();
        RemoveSelf();
    }

    private void RebuildRows() {
        rows = page == Page.Letters
            ? [
                Characters(Cased(LettersRow0), HintsRow0),
                Characters(Cased(LettersRow1), HintsRow1),
                [
                    ShiftKey(),
                    ..Characters(Cased(LettersRow2), HintsRow2),
                    BackspaceKey()
                ],
                BottomRow()
            ]
            : [
                Characters(HintsRow0, Cased(LettersRow0)),
                Characters(HintsRow1, Cased(LettersRow1)),
                [
                    ShiftKey(),
                    ..Characters(HintsRow2, Cased(LettersRow2)),
                    BackspaceKey()
                ],
                BottomRow()
            ];
        cursorRow = Math.Clamp(cursorRow, 0, rows.Length - 1);
        cursorColumn = Math.Clamp(cursorColumn, 0, rows[cursorRow].Length - 1);
        SyncCursorX();
    }

    private string Cased(string text) => upper ? text.ToUpperInvariant() : text;

    private Key ShiftKey() => new(upper ? "⇩" : "⇧", '\0', KeyAction.Shift, Weight: 1.55f);

    private Key[] BottomRow() => [
        new Key(UiText("microblocks_qol_text_entry_cancel", "Cancel"), '\0', KeyAction.Cancel),
        new Key(page == Page.Letters ? "123" : "ABC", '\0', KeyAction.ToggleSecondary),
        new Key(",", ',', KeyAction.Character),
        new Key(UiText("microblocks_qol_text_entry_space", "Space"), '\0', KeyAction.Space),
        new Key(".", '.', KeyAction.Character),
        new Key(UiText("microblocks_qol_text_entry_accept", "Accept"), '\0', KeyAction.Accept)
    ];

    private Key BackspaceKey() => new("←", '\0', KeyAction.Backspace, Weight: 1.55f);

    private static Key[] Characters(string characters, string hints = "") {
        Key[] keys = new Key[characters.Length];
        for (int index = 0; index < characters.Length; index++) {
            char character = characters[index];
            string hint = index < hints.Length ? hints[index].ToString() : "";
            keys[index] = new Key(character.ToString(), character, KeyAction.Character, hint);
        }
        return keys;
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

    public override void Render() {
        Draw.Rect(0f, 0f, 1920f, 1080f, Color.Black * 0.7f);
        MaterialRect panel = new(PanelX, PanelY, PanelWidth, PanelHeight);
        MaterialUiKit.Surface(panel, 30f, palette);
        MaterialUi.RoundedOutline(panel.X, panel.Y, panel.Width, panel.Height, 30f, 1f,
            palette.Outline * 0.8f);

        MaterialUiKit.Text($"{UiText("microblocks_qol_text_entry_title", "Edit")} · {title}",
            new Vector2(panel.X + PanelInset, panel.Y + 30f),
            Vector2.Zero, MaterialTextRole.Section, palette.OnSurface, 1f, scaleOverride: 0.57f);
        MaterialUiKit.Text(PageHint(),
            new Vector2(panel.Right - PanelInset, panel.Y + 38f), new Vector2(1f, 0f),
            MaterialTextRole.Caption, palette.OnSurfaceVariant, 0.9f, scaleOverride: 0.39f);

        RenderField(panel);
        RenderKeyboard();
        MaterialUiKit.Cursor(MaterialTouch.Position, palette, 1f);
    }

    private string PageHint() => UiText("microblocks_qol_text_entry_hint",
        "Stick: select · A: type · B: cancel · Up: field");

    private void RenderField(MaterialRect panel) {
        MaterialRect field = FieldRect(panel);
        bool invalid = error is not null;
        bool fieldHighlight = pointerActive ? mouseOverField : fieldFocused;
        MaterialUi.RoundedRect(field.X, field.Y, field.Width, field.Height, 18f,
            palette.SurfaceHighest);
        MaterialUi.RoundedOutline(field.X, field.Y, field.Width, field.Height, 18f,
            fieldHighlight || invalid ? 2f : 1f,
            (invalid ? Color.OrangeRed : palette.Primary)
            * (fieldHighlight || invalid ? 1f : 0.7f));

        float textWidth = field.Width - 100f;
        TextEditGeometry.TextWindow window = TextEditGeometry.Window(edit, textWidth,
            FieldTextScale, UiFontWeight.Bold);
        int caretOffset = Math.Clamp(window.CaretOffset, 0, window.Text.Length);
        string before = window.Text[..caretOffset];
        string after = window.Text[caretOffset..];
        string shown = before + imeText + after;
        bool empty = shown.Length == 0;
        RenderSelection(edit, window, field.X + 24f, field.Center.Y, FieldTextScale,
            UiFontWeight.Bold);
        Color color = empty ? palette.OnSurfaceVariant * 0.7f : palette.OnSurface;
        // Pen-aligned draw keeps leading spaces from shifting the run.
        SystemTtfFont.DrawAdvance(
            empty ? UiText("microblocks_qol_text_entry_placeholder", "Enter text…") : shown,
            new Vector2(field.X + 24f, field.Center.Y), new Vector2(0f, 0.5f), FieldTextScale,
            color, UiFontWeight.Bold);

        if (blink.Visible) {
            float width = SystemTtfFont.MeasureAdvance(before + imeText, FieldTextScale,
                UiFontWeight.Bold);
            float caretX = Math.Min(field.Right - 100f, field.X + 24f + width);
            MaterialUi.Line(new Vector2(caretX, field.Y + 20f),
                new Vector2(caretX, field.Bottom - 20f), 2.5f, palette.Primary);
        }
        SetTextInputRectangle(field);

        // Unbounded fields show only the count.
        string counter = edit.IsUnbounded
            ? edit.Text.Length.ToString()
            : $"{edit.Text.Length}/{maxLength}";
        MaterialUiKit.Text(counter,
            new Vector2(field.Right - 22f, field.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Caption, invalid ? ErrorTextColor : palette.OnSurfaceVariant,
            1f, scaleOverride: 0.40f);

        if (invalid && ErrorMessage() is { } reason) {
            // Reason sits under the field, left-aligned.
            MaterialUiKit.Text(reason, new Vector2(field.X + 24f, field.Bottom + 20f),
                new Vector2(0f, 0.5f), MaterialTextRole.Caption, ErrorTextColor, 1f,
                scaleOverride: 0.39f);
        } else if (!pointerActive && fieldFocused) {
            MaterialUiKit.Text(UiText("microblocks_qol_text_entry_field_hint",
                    "Stick: move caret · Down: back to keyboard"),
                new Vector2(field.X + 24f, field.Bottom + 20f), new Vector2(0f, 0.5f),
                MaterialTextRole.Caption, palette.Primary, 1f, scaleOverride: 0.39f);
        }
    }

    private void RenderSelection(TextEditBuffer buffer, TextEditGeometry.TextWindow window,
        float textX, float centerY, float scale, UiFontWeight weight) {
        if (!buffer.HasSelection) return;
        int from = Math.Clamp(buffer.SelectionStart - window.Start, 0, window.Text.Length);
        int to = Math.Clamp(buffer.SelectionStart + buffer.SelectionLength - window.Start, 0,
            window.Text.Length);
        if (to <= from) return;
        float left = textX + SystemTtfFont.MeasureAdvance(window.Text[..from], scale, weight);
        float right = textX + SystemTtfFont.MeasureAdvance(window.Text[..to], scale, weight);
        if (right - left <= 0.5f) return;
        MaterialUi.RoundedRect(left, centerY - 11f, right - left, 22f, 4f,
            palette.Primary * 0.30f);
    }

    private static void SetTextInputRectangle(MaterialRect rect) {
        float xScale = Engine.ViewWidth / 1920f;
        float yScale = Engine.ViewHeight / 1080f;
        TextInputEXT.SetInputRectangle(new Rectangle(
            (int)(rect.X * xScale),
            (int)(rect.Y * yScale),
            Math.Max(1, (int)(rect.Width * xScale)),
            Math.Max(1, (int)(rect.Height * yScale))
        ));
    }

    private void RenderKeyboard() {
        for (int row = 0; row < rows.Length; row++) {
            Key[] keys = rows[row];
            for (int column = 0; column < keys.Length; column++) {
                RenderKey(keys[column], KeyRect(row, column),
                    !pointerActive && !fieldFocused && cursorRow == row && cursorColumn == column,
                    pointerActive && hoverRow == row && hoverColumn == column);
            }
        }
    }

    private void RenderKey(Key key, MaterialRect rect, bool focused, bool hovered) {
        bool highlighted = focused || hovered;
        bool activeToggle = key.Action == KeyAction.Shift && upper;
        bool isAccept = key.Action == KeyAction.Accept;
        bool isCancel = key.Action == KeyAction.Cancel;
        // Content keys (letters, digits, symbols) share one color on both pages.
        bool isContent = key.Action == KeyAction.Character;
        Color fill;
        Color text;
        if (highlighted) {
            if (isAccept) {
                fill = AcceptKeyActiveColor;
                text = Color.White;
            } else if (isCancel) {
                fill = CancelKeyActiveColor;
                text = Color.White;
            } else {
                fill = palette.Primary;
                text = palette.OnPrimary;
            }
        } else if (activeToggle) {
            fill = palette.Primary * 0.82f;
            text = palette.OnPrimary;
        } else if (isAccept) {
            fill = AcceptKeyColor;
            text = Color.White;
        } else if (isCancel) {
            fill = CancelKeyColor;
            text = Color.White;
        } else if (isContent) {
            fill = palette.SurfaceHighest * 0.58f;
            text = palette.OnSurface;
        } else {
            fill = Color.Lerp(palette.SurfaceHighest, palette.Primary, 0.34f) * 0.66f;
            text = palette.OnSurface;
        }
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 14f, fill);
        if (key.Hint.Length > 0) {
            MaterialUiKit.Text(key.Hint, new Vector2(rect.Right - 14f, rect.Y + 12f),
                new Vector2(1f, 0f), MaterialTextRole.Caption,
                (highlighted ? palette.OnPrimary : palette.OnSurfaceVariant) * 0.72f, 1f,
                scaleOverride: KeyScale(KeyHintScale));
        }
        MaterialUiKit.Text(key.Label, new Vector2(rect.Center.X, rect.Center.Y + 8f),
            new Vector2(0.5f), MaterialTextRole.Label, text, 1f,
            scaleOverride: KeyScale(KeyLabelScale));
    }

    /// <summary>Compensates the UI font scale so the keyboard keeps a fixed glyph size.</summary>
    private static float KeyScale(float size) => size / Math.Clamp(
        MicroblocksQolUtilsModule.Settings.FontScalePercent / 100f, 0.8f, 1.6f);

    private MaterialRect FieldRect(MaterialRect panel) =>
        new(panel.X + PanelInset, panel.Y + FieldOffsetY, panel.Width - PanelInset * 2f,
            FieldHeight);

    /// <summary>Shared width of one unit so every letter key is the same size on every row.</summary>
    private float KeyUnit() {
        float available = PanelWidth - PanelInset * 2f;
        float unit = float.MaxValue;
        for (int row = 0; row < rows.Length - 1; row++) {
            Key[] keys = rows[row];
            unit = Math.Min(unit, (available - KeyGap * (keys.Length - 1)) / RowWeight(keys));
        }
        return unit;
    }

    private static float RowWeight(Key[] keys) {
        float weight = 0f;
        foreach (Key key in keys) weight += key.Weight;
        return weight;
    }

    /// <summary>Centers a row; shorter rows are not stretched to the panel edges.</summary>
    private static void RowStart(Key[] keys, float unit, out float startX) {
        float rowWidth = RowWeight(keys) * unit + KeyGap * (keys.Length - 1);
        startX = PanelX + (PanelWidth - rowWidth) / 2f;
    }

    private static float KeyY(int row) => PanelY + KeyboardOffsetY + row * (KeyHeight + KeyGap);

    private MaterialRect KeyRect(int row, int column) {
        if (row == rows.Length - 1) return BottomKeyRect(column);
        Key[] keys = rows[row];
        float unit = KeyUnit();
        RowStart(keys, unit, out float x);
        for (int index = 0; index < column; index++) x += unit * keys[index].Weight + KeyGap;
        return new MaterialRect(x, KeyY(row), unit * keys[column].Weight, KeyHeight);
    }

    /// <summary>
    /// Bottom row on the third row's grid: cancel/123 share the left gap, then comma=/x,
    /// space=c..n, period=/m, accept=/backspace.
    /// </summary>
    private MaterialRect BottomKeyRect(int column) {
        int third = rows.Length - 2;
        float y = KeyY(rows.Length - 1);
        MaterialRect first = KeyRect(third, 0);
        float width = (KeyRect(third, 1).Right - first.X - KeyGap) / 2f;
        return column switch {
            0 => new MaterialRect(first.X, y, width, KeyHeight),
            1 => new MaterialRect(first.X + width + KeyGap, y, width, KeyHeight),
            2 => SpanAt(third, 2, y),
            3 => new MaterialRect(KeyRect(third, 3).X, y,
                KeyRect(third, 6).Right - KeyRect(third, 3).X, KeyHeight),
            4 => SpanAt(third, 7, y),
            _ => SpanAt(third, 8, y)
        };
    }

    private MaterialRect SpanAt(int row, int column, float y) {
        MaterialRect rect = KeyRect(row, column);
        return new MaterialRect(rect.X, y, rect.Width, KeyHeight);
    }

    private int RowAt(Vector2 point) {
        for (int row = 0; row < rows.Length; row++) {
            if (point.Y < KeyY(row) || point.Y > KeyY(row) + KeyHeight) continue;
            return ColumnAt(row, point) >= 0 ? row : -1;
        }
        return -1;
    }

    private int ColumnAt(int row, Vector2 point) {
        Key[] keys = rows[row];
        for (int column = 0; column < keys.Length; column++) {
            if (KeyRect(row, column).Contains(point)) return column;
        }
        return -1;
    }

    private static int Wrap(int value, int count) =>
        count <= 0 ? 0 : (value % count + count) % count;

    private static string UiText(string key, string fallback) {
        string value = Dialog.Clean(key);
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"{{{key}}}"
            ? fallback
            : value;
    }

    /// <summary>Dialog lookup that preserves <c>{0}</c>-style placeholders;
    /// <see cref="Dialog.Clean"/> strips them.</summary>
    private static string UiTextFormat(string key, string fallback) {
        string value = Dialog.Has(key) ? Dialog.Get(key) : "";
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"[{key}]"
            ? fallback
            : value;
    }

    /// <summary>The localized error reason, or null when valid.</summary>
    private string? ErrorMessage() => error switch {
        { Kind: TextEditErrorKind.TooShort } current => string.Format(
            UiTextFormat("microblocks_qol_modoptions_error_min_length", "至少需要 {0} 个字符"),
            current.MinLength),
        { Kind: TextEditErrorKind.SaveFailed } => UiText("microblocks_qol_modoptions_error_save", "保存失败"),
        _ => null
    };
}
