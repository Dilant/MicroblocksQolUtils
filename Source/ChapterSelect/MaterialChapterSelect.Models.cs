using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private readonly record struct ChapterLayout(
        MaterialRect Frame,
        MaterialRect Header,
        MaterialRect Search,
        MaterialRect Sidebar,
        MaterialRect SidebarItems,
        MaterialRect Content,
        MaterialRect ContentHeader,
        MaterialRect Cards,
        MaterialRect Details,
        MaterialRect Footer
    ) {
        public const float SidebarHeaderHeight = 64f;
        public const float SidebarItemHeight = MaterialSplitPageLayout.TabHeight;
        public const float SidebarItemGap = MaterialSplitPageLayout.TabGap;

        public static ChapterLayout Create(float transition) {
            MaterialSplitPageLayout page = MaterialSplitPageLayout.Create(transition);
            MaterialRect[] content = MaterialLayout.Split(
                page.ContentBody,
                MaterialAxis.Vertical,
                14f,
                MaterialTrack.Flex(),
                MaterialTrack.Fixed(146f),
                MaterialTrack.Fixed(44f)
            );
            MaterialRect search = new(page.Header.Right - 620f, page.Header.Center.Y - 27f, 620f, 54f);
            return new ChapterLayout(page.Frame, page.Header, search, page.Navigation,
                page.NavigationItems(SidebarHeaderHeight), page.Content, page.ContentHeader,
                content[0], content[1], content[2]);
        }

        public MaterialRect SidebarItem(int index, float scrollOffset) =>
            MaterialSplitPageLayout.Tab(SidebarItems, index, scrollOffset);

        public MaterialRect Card(int index, float scrollOffset) {
            float width = (Cards.Width - CardHorizontalGap * (Columns - 1)) / Columns;
            int column = index % Columns;
            int row = index / Columns;
            return new MaterialRect(
                Cards.X + column * (width + CardHorizontalGap),
                Cards.Y + row * (CardHeight + CardVerticalGap) - scrollOffset,
                width,
                CardHeight
            );
        }
    }

    private sealed record ChapterEntry(
        AreaData Area,
        string Sid,
        string LevelSet,
        string GroupId,
        string Title,
        string LevelSetTitle,
        string Badge,
        bool CollabLobby,
        string? LobbySid,
        string Author,
        string Description,
        List<ChapterMetadataTag> Tags
    );

    private sealed record ChapterMetadata(
        string Author,
        string Description,
        List<ChapterMetadataTag> Tags
    );

    private sealed record ChapterMetadataTag(
        string Text,
        Color? TextColor,
        Color? BorderColor,
        Color? FillColor
    );

    private sealed record ChapterSection(
        string Id,
        ChapterEntry Lobby,
        List<ChapterEntry> Entries,
        int TotalMapCount
    ) {
        public int VisibleStart { get; set; }
        public int VisibleCount { get; set; }
    }

    private sealed record CardPlacement(int EntryIndex, MaterialRect Rect);
    private sealed record SectionPlacement(int SectionIndex, MaterialRect Rect);
    private sealed record ChapterContentLayout(
        List<CardPlacement> Cards,
        List<SectionPlacement> Sections,
        float ContentHeight
    );

    private sealed record LevelSetEntry(string Id, string Title);
}
