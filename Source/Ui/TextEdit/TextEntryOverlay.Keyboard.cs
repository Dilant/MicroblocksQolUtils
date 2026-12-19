using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class TextEntryOverlay {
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

    private void Backspace() {
        if (!edit.Backspace()) return;
        imeText = "";
        RefreshError();
        blink.Reset();
        Audio.Play("event:/ui/main/button_back");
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
        new Key(UiText.Get("microblocks_qol_text_entry_cancel", "Cancel"), '\0', KeyAction.Cancel),
        new Key(page == Page.Letters ? "123" : "ABC", '\0', KeyAction.ToggleSecondary),
        new Key(",", ',', KeyAction.Character),
        new Key(UiText.Get("microblocks_qol_text_entry_space", "Space"), '\0', KeyAction.Space),
        new Key(".", '.', KeyAction.Character),
        new Key(UiText.Get("microblocks_qol_text_entry_accept", "Accept"), '\0', KeyAction.Accept)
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
}
