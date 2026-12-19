using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private void EnsureSelectionVisible() {
        if (entries.Count == 0) return;
        ChapterLayout layout = ChapterLayout.Create(0f);
        ChapterContentLayout content = BuildContentLayout(layout, 0f);
        CardPlacement? placement = content.Cards.FirstOrDefault(item => item.EntryIndex == selectedIndex);
        if (placement is null) return;
        float top = placement.Rect.Y - layout.Cards.Y;
        cardScroll.EnsureVisible(top, top + placement.Rect.Height,
            layout.Cards.Height, MaxCardScroll(layout));
    }

    private void EnsureLevelSetVisible() {
        ChapterLayout layout = ChapterLayout.Create(0f);
        float top = selectedLevelSet * (ChapterLayout.SidebarItemHeight + ChapterLayout.SidebarItemGap);
        levelSetScroll.EnsureVisible(top, top + ChapterLayout.SidebarItemHeight,
            layout.SidebarItems.Height, MaxLevelSetScroll(layout));
    }

    private int SidebarIndexAt(Vector2 mouse, ChapterLayout layout) {
        if (!layout.SidebarItems.Contains(mouse)) return -1;
        for (int index = 0; index < levelSets.Count; index++) {
            if (layout.SidebarItem(index, levelSetScroll.Offset).Contains(mouse)) return index;
        }
        return -1;
    }

    private int CardIndexAt(Vector2 mouse, ChapterLayout layout) {
        if (!layout.Cards.Contains(mouse)) return -1;
        foreach (CardPlacement placement in BuildContentLayout(layout, cardScroll.Offset).Cards) {
            if (placement.Rect.Contains(mouse)) return placement.EntryIndex;
        }
        return -1;
    }

    private int SectionHeaderIndexAt(Vector2 mouse, ChapterLayout layout) {
        if (!layout.Cards.Contains(mouse) || !string.IsNullOrWhiteSpace(searchText)) return -1;
        foreach (SectionPlacement placement in BuildContentLayout(layout, cardScroll.Offset).Sections) {
            if (placement.Rect.Contains(mouse)) return placement.SectionIndex;
        }
        return -1;
    }

    private ChapterContentLayout BuildContentLayout(ChapterLayout layout, float scrollOffset) {
        List<CardPlacement> cards = [];
        List<SectionPlacement> headers = [];
        float cardWidth = (layout.Cards.Width - CardHorizontalGap * (Columns - 1)) / Columns;
        float y = layout.Cards.Y - scrollOffset;

        AddCardGrid(0, ungroupedEntries.Count);
        if (ungroupedEntries.Count > 0 && sections.Count > 0) y += GroupVerticalGap;

        for (int sectionIndex = 0; sectionIndex < sections.Count; sectionIndex++) {
            ChapterSection section = sections[sectionIndex];
            headers.Add(new SectionPlacement(sectionIndex,
                new MaterialRect(layout.Cards.X, y, layout.Cards.Width, GroupHeaderHeight)));
            y += GroupHeaderHeight + GroupHeaderGap;
            AddCardGrid(section.VisibleStart, section.VisibleCount);
            if (sectionIndex < sections.Count - 1) y += GroupVerticalGap;
        }

        float contentHeight = Math.Max(0f, y - (layout.Cards.Y - scrollOffset));
        return new ChapterContentLayout(cards, headers, contentHeight);

        void AddCardGrid(int start, int count) {
            if (count <= 0) return;
            int rows = (count + Columns - 1) / Columns;
            for (int localIndex = 0; localIndex < count; localIndex++) {
                int column = localIndex % Columns;
                int row = localIndex / Columns;
                cards.Add(new CardPlacement(start + localIndex, new MaterialRect(
                    layout.Cards.X + column * (cardWidth + CardHorizontalGap),
                    y + row * (CardHeight + CardVerticalGap),
                    cardWidth,
                    CardHeight
                )));
            }
            y += rows * CardHeight + (rows - 1) * CardVerticalGap;
        }
    }

    private float MaxCardScroll(ChapterLayout layout) {
        return Math.Max(0f, BuildContentLayout(layout, 0f).ContentHeight - layout.Cards.Height);
    }

    private float MaxLevelSetScroll(ChapterLayout layout) {
        float contentHeight = levelSets.Count == 0
            ? 0f
            : levelSets.Count * ChapterLayout.SidebarItemHeight
                + (levelSets.Count - 1) * ChapterLayout.SidebarItemGap;
        return Math.Max(0f, contentHeight - layout.SidebarItems.Height);
    }
}
