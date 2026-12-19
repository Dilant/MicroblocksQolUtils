using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private static MaterialRect TextControlRect(MaterialRect rect) => new(
        rect.Right - 504f,
        rect.Center.Y - 24f,
        480f,
        48f
    );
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
}
