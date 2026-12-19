using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class TextEntryOverlay {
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
}
