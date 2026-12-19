using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class TextEntryOverlay {
    public override void Render() {
        Draw.Rect(0f, 0f, 1920f, 1080f, Color.Black * 0.7f);
        MaterialRect panel = new(PanelX, PanelY, PanelWidth, PanelHeight);
        MaterialUiKit.Surface(panel, 30f, palette);
        MaterialUi.RoundedOutline(panel.X, panel.Y, panel.Width, panel.Height, 30f, 1f,
            palette.Outline * 0.8f);

        MaterialUiKit.Text($"{UiText.Get("microblocks_qol_text_entry_title", "Edit")} · {title}",
            new Vector2(panel.X + PanelInset, panel.Y + 30f),
            Vector2.Zero, MaterialTextRole.Section, palette.OnSurface, 1f, scaleOverride: 0.57f);
        MaterialUiKit.Text(PageHint(),
            new Vector2(panel.Right - PanelInset, panel.Y + 38f), new Vector2(1f, 0f),
            MaterialTextRole.Caption, palette.OnSurfaceVariant, 0.9f, scaleOverride: 0.39f);

        RenderField(panel);
        RenderKeyboard();
        MaterialUiKit.Cursor(MaterialTouch.Position, palette, 1f);
    }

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
            empty ? UiText.Get("microblocks_qol_text_entry_placeholder", "Enter text…") : shown,
            new Vector2(field.X + 24f, field.Center.Y), new Vector2(0f, 0.5f), FieldTextScale,
            color, UiFontWeight.Bold);

        if (blink.Visible) {
            float width = SystemTtfFont.MeasureAdvance(before + imeText, FieldTextScale,
                UiFontWeight.Bold);
            float caretX = Math.Min(field.Right - 100f, field.X + 24f + width);
            MaterialUi.Line(new Vector2(caretX, field.Y + 20f),
                new Vector2(caretX, field.Bottom - 20f), 2.5f, palette.Primary);
        }
        MaterialTextInputFocus.SetTextInputRectangle(field);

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
            MaterialUiKit.Text(UiText.Get("microblocks_qol_text_entry_field_hint",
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
}
