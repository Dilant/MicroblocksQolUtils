using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private void RenderLevelSets(
        MaterialPalette palette,
        ChapterLayout layout,
        float alpha
    ) {
        MaterialSplitPageChrome.RenderNavigationSurface(layout.Sidebar, palette, alpha);
        MaterialUiKit.Text(UiText.Get("microblocks_qol_chapter_level_sets", "地图集"),
            new Vector2(layout.SidebarItems.X + 8f,
                layout.Sidebar.Y + ChapterLayout.SidebarHeaderHeight / 2f),
            new Vector2(0f, 0.5f), MaterialTextRole.Label, palette.Primary, alpha,
            scaleOverride: 0.26f);
        levelSetViewport.Render(layout.SidebarItems, () => {
            for (int index = 0; index < levelSets.Count; index++) {
                string key = $"chapter.levelset.{levelSets[index].Id}";
                MaterialRect item = layout.SidebarItem(index, levelSetScroll.Offset);
                if (item.Bottom < layout.SidebarItems.Y || item.Y > layout.SidebarItems.Bottom) continue;
                bool selected = index == selectedLevelSet;
                MaterialSplitPageChrome.RenderSimpleTab(motion, key, item, "folder_open",
                    levelSets[index].Title, selected, palette.Primary, palette, alpha);
            }
        });
    }

    private void RenderCards(
        MaterialPalette palette,
        ChapterLayout layout,
        float alpha
    ) {
        cardViewport.Render(layout.Cards, () => {
            ChapterContentLayout content = BuildContentLayout(layout, cardScroll.Offset);
            foreach (SectionPlacement placement in content.Sections) {
                if (placement.Rect.Bottom < layout.Cards.Y || placement.Rect.Y > layout.Cards.Bottom) continue;
                ChapterSection section = sections[placement.SectionIndex];
                string key = $"chapter.section.{section.Id}";
                MaterialRect header = placement.Rect;
                RenderSectionHeader(section, header,
                    collapsedSections.GetValueOrDefault(section.Id), palette, alpha, key);
            }
            foreach (CardPlacement placement in content.Cards) {
                int index = placement.EntryIndex;
                string key = $"chapter.card.{entries[index].Sid}";
                MaterialRect card = placement.Rect;
                if (card.Bottom < layout.Cards.Y || card.Y > layout.Cards.Bottom) continue;
                bool selected = index == selectedIndex;
                Color surface = selected ? palette.SurfaceHighest : palette.SurfaceHigh;
                MaterialUiKit.Card(card,
                    palette with { SurfaceHigh = surface * (selected ? 0.98f : 0.85f) }, selected, alpha);
                motion.RenderStateLayer(key, card, 30f,
                    selected ? palette.Primary : palette.OnSurface, alpha);
                RenderCard(entries[index], card, selected, palette, alpha);
            }
            if (entries.Count == 0 && sections.Count == 0) {
                string emptyText = levelSets.Count > 0 && levelSets[selectedLevelSet].Id == RecentGroupId
                    ? UiText.Get("microblocks_qol_chapter_recent_empty", "还没有最近游玩的章节")
                    : UiText.Get("microblocks_qol_chapter_empty", "这个地图集中没有可选章节");
                SystemTtfFont.DrawVisual(emptyText,
                    layout.Cards.Center, new Vector2(0.5f), 0.56f, palette.OnSurfaceVariant * alpha);
            }
        });
    }

    private void RenderSectionHeader(
        ChapterSection section,
        MaterialRect header,
        bool collapsed,
        MaterialPalette palette,
        float alpha,
        string key
    ) {
        MaterialUi.RoundedRect(header.X, header.Y, header.Width, header.Height, 20f,
            palette.SurfaceHighest * 0.78f * alpha);
        MaterialUi.RoundedOutline(header.X, header.Y, header.Width, header.Height, 20f, 1f,
            palette.Outline * 0.72f * alpha);
        motion.RenderStateLayer(key, header, 20f, palette.Primary, alpha);

        float iconSize = 34f;
        Vector2 iconCenter = new(header.X + 28f, header.Center.Y);
        if (!string.IsNullOrWhiteSpace(section.Lobby.Area.Icon) && GFX.Gui.Has(section.Lobby.Area.Icon)) {
            MTexture icon = GFX.Gui[section.Lobby.Area.Icon];
            float scale = Math.Min(1f, iconSize / Math.Max(icon.Width, icon.Height));
            icon.DrawCentered(iconCenter, Color.White * alpha, scale);
        } else {
            MaterialUi.RoundedRect(iconCenter.X - iconSize / 2f, iconCenter.Y - iconSize / 2f,
                iconSize, iconSize, 12f, palette.Primary * 0.42f * alpha);
        }

        string count = section.TotalMapCount + " "
            + UiText.Get("microblocks_qol_chapter_group_maps", "张地图");
        float countWidth = SystemTtfFont.MeasureVisible(count, 0.29f).X;
        float titleWidth = Math.Max(0f, header.Width - countWidth - 128f);
        SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(
                section.Lobby.Title, titleWidth, 0.39f, UiFontWeight.Bold),
            new Vector2(header.X + 54f, header.Center.Y), new Vector2(0f, 0.5f), 0.39f,
            palette.OnSurface * alpha, weight: UiFontWeight.Bold);
        SystemTtfFont.DrawVisual(count, new Vector2(header.Right - 54f, header.Center.Y),
            new Vector2(1f, 0.5f), 0.29f, palette.OnSurfaceVariant * alpha);

        Vector2 arrow = new(header.Right - 25f, header.Center.Y);
        if (collapsed) {
            MaterialUi.Line(arrow + new Vector2(-4f, -7f), arrow + new Vector2(4f, 0f),
                2.5f, palette.Primary * alpha);
            MaterialUi.Line(arrow + new Vector2(4f, 0f), arrow + new Vector2(-4f, 7f),
                2.5f, palette.Primary * alpha);
        } else {
            MaterialUi.Line(arrow + new Vector2(-7f, -4f), arrow + new Vector2(0f, 4f),
                2.5f, palette.Primary * alpha);
            MaterialUi.Line(arrow + new Vector2(0f, 4f), arrow + new Vector2(7f, -4f),
                2.5f, palette.Primary * alpha);
        }
    }

    private static void RenderCard(
        ChapterEntry entry,
        MaterialRect card,
        bool selected,
        MaterialPalette palette,
        float alpha
    ) {
        MaterialRect content = card.Inset(20f, 18f);
        float iconSize = 48f;
        if (!string.IsNullOrWhiteSpace(entry.Area.Icon) && GFX.Gui.Has(entry.Area.Icon)) {
            MTexture icon = GFX.Gui[entry.Area.Icon];
            float scale = Math.Min(1f, iconSize / Math.Max(icon.Width, icon.Height));
            icon.DrawCentered(new Vector2(content.X + iconSize / 2f, content.Y + iconSize / 2f),
                Color.White * alpha, scale);
        } else {
            MaterialUi.RoundedRect(content.X, content.Y, iconSize, iconSize, 17f,
                palette.Primary * 0.42f * alpha);
        }
        float textX = content.X + iconSize + 14f;
        float primaryTextWidth = content.Right - textX;
        SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(
                entry.Title, primaryTextWidth, 0.40f, UiFontWeight.Bold), new Vector2(textX, content.Y),
            Vector2.Zero, 0.40f, palette.OnSurface * alpha, weight: UiFontWeight.Bold);
        string subtitle = entry.Author.Length > 0 ? entry.Author : entry.LevelSetTitle;
        SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(subtitle, primaryTextWidth, 0.27f),
            new Vector2(textX, content.Y + 34f),
            Vector2.Zero, 0.27f, palette.OnSurfaceVariant * alpha);
        if (entry.Tags.Count > 0) {
            string tagSummary = string.Join(" · ", entry.Tags.Select(tag => tag.Text));
            SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(tagSummary, content.Width, 0.24f,
                    UiFontWeight.Bold), new Vector2(content.X, content.Y + 68f),
                Vector2.Zero, 0.24f, palette.Primary * alpha, weight: UiFontWeight.Bold);
        }

        AreaStats? stats = SaveData.Instance?.GetAreaStatsFor(entry.Area.ToKey());
        AreaModeStats? mode = stats?.Modes is { Length: > 0 } ? stats.Modes[0] : null;
        const float bottomRowHeight = 32f;
        float bottomRowY = card.Bottom - 48f;
        string state = mode is null
            ? UiText.Get("microblocks_qol_chapter_never_entered", "尚未游玩")
            : UiText.Get(mode.Completed ? "microblocks_qol_chapter_cleared" : "microblocks_qol_chapter_uncleared",
                mode.Completed ? "已完成" : "进行中");
        RenderStatusPill(state, mode, new MaterialRect(content.X, bottomRowY, 86f, bottomRowHeight),
            palette, alpha);
        if (mode is not null) {
            DrawStat("collectables/strawberry", mode.TotalStrawberries,
                new Vector2(content.X + 112f, bottomRowY + bottomRowHeight / 2f),
                palette.OnSurfaceVariant, alpha);
            DrawStat("collectables/skullBlue", mode.Deaths,
                new Vector2(content.X + 180f, bottomRowY + bottomRowHeight / 2f),
                palette.OnSurfaceVariant, alpha);
        }

        MaterialUiKit.Chip(entry.Badge,
            new Vector2(card.Right - 16f, bottomRowY), palette, selected, alpha);
    }

    private static void RenderSelectedMetadata(
        MaterialPalette palette,
        ChapterEntry? selected,
        ChapterLayout layout,
        float alpha
    ) {
        MaterialUiKit.Surface(layout.Details, 24f,
            palette with { SurfaceHigh = palette.SurfaceHigh * 0.82f }, alpha);
        MaterialRect content = layout.Details.Inset(22f, 14f);
        if (selected is null) {
            SystemTtfFont.DrawVisual(UiText.Get("microblocks_qol_chapter_no_available", "没有可用章节"),
                content.Center, new Vector2(0.5f), 0.38f, palette.OnSurfaceVariant * alpha);
            return;
        }

        const float identityWidth = 360f;
        SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(
                selected.Title, identityWidth, 0.38f, UiFontWeight.Bold),
            new Vector2(content.X, content.Y), Vector2.Zero, 0.38f, palette.OnSurface * alpha,
            weight: UiFontWeight.Bold);
        SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(selected.LevelSetTitle, identityWidth, 0.27f),
            new Vector2(content.X, content.Y + 34f), Vector2.Zero, 0.27f,
            palette.OnSurfaceVariant * alpha);
        if (selected.Author.Length > 0) {
            string author = string.Format(UiText.Format("microblocks_qol_chapter_author", "作者：{0}"), selected.Author);
            SystemTtfFont.DrawVisual(MaterialTextUtil.Ellipsize(author, identityWidth, 0.27f),
                new Vector2(content.X, content.Y + 64f), Vector2.Zero, 0.27f,
                palette.Primary * alpha, weight: UiFontWeight.Bold);
        }

        MaterialRect metadata = new(
            content.X + identityWidth + 28f,
            content.Y,
            content.Width - identityWidth - 28f,
            content.Height
        );
        float descriptionY = metadata.Y;
        if (selected.Tags.Count > 0) {
            descriptionY = RenderMetadataTags(selected.Tags,
                new MaterialRect(metadata.X, metadata.Y, metadata.Width, MetadataTagHeight * 2f + 8f),
                palette, alpha) + 8f;
        }
        string description = selected.Description.Length > 0
            ? selected.Description
            : UiText.Get("microblocks_qol_chapter_no_description", "此地图没有提供描述");
        int maxLines = descriptionY > metadata.Y + MetadataTagHeight ? 2 : 3;
        List<string> lines = WrapText(description, metadata.Width, 0.25f, maxLines);
        for (int index = 0; index < lines.Count; index++) {
            SystemTtfFont.DrawVisual(lines[index], new Vector2(metadata.X, descriptionY + index * 25f),
                Vector2.Zero, 0.25f, palette.OnSurfaceVariant * alpha);
        }
    }

    private static float RenderMetadataTags(
        IReadOnlyList<ChapterMetadataTag> tags,
        MaterialRect bounds,
        MaterialPalette palette,
        float alpha
    ) {
        const float scale = 0.25f;
        const float gap = 8f;
        float x = bounds.X;
        float y = bounds.Y;
        float lastBottom = y;
        foreach (ChapterMetadataTag tag in tags) {
            string text = MaterialTextUtil.Ellipsize(
                tag.Text, Math.Min(280f, bounds.Width), scale, UiFontWeight.Bold);
            float width = Math.Min(bounds.Width,
                SystemTtfFont.MeasureVisible(text, scale, UiFontWeight.Bold).X + 24f);
            if (x > bounds.X && x + width > bounds.Right) {
                x = bounds.X;
                y += MetadataTagHeight + gap;
            }
            if (y + MetadataTagHeight > bounds.Bottom) break;

            Color fill = tag.FillColor ?? palette.Primary;
            Color foreground = tag.TextColor ?? ContrastColor(fill);
            Color border = tag.BorderColor ?? fill;
            MaterialUi.RoundedRect(x, y, width, MetadataTagHeight, MetadataTagHeight / 2f,
                fill * 0.92f * alpha);
            MaterialUi.RoundedOutline(x, y, width, MetadataTagHeight, MetadataTagHeight / 2f, 1f,
                border * alpha);
            SystemTtfFont.DrawVisual(text, new Vector2(x + width / 2f, y + MetadataTagHeight / 2f),
                new Vector2(0.5f), scale, foreground * alpha, weight: UiFontWeight.Bold);
            x += width + gap;
            lastBottom = y + MetadataTagHeight;
        }
        return lastBottom;
    }

    private static void RenderStatusPill(
        string text,
        AreaModeStats? mode,
        MaterialRect rect,
        MaterialPalette palette,
        float alpha
    ) {
        bool completed = mode?.Completed == true;
        bool inProgress = mode is not null && !completed;
        Color fill = completed
            ? palette.Primary
            : inProgress ? palette.SurfaceHighest : palette.SurfaceHigh;
        Color foreground = completed
            ? palette.OnPrimary
            : inProgress ? palette.Primary : palette.OnSurfaceVariant;
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, rect.Height / 2f,
            fill * (completed ? 0.96f : 0.82f) * alpha);
        if (!completed) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, rect.Height / 2f,
                inProgress ? 2f : 1f, (inProgress ? palette.Primary : palette.Outline) * alpha);
        }
        SystemTtfFont.DrawVisual(text, rect.Center, new Vector2(0.5f), 0.29f, foreground * alpha,
            weight: completed || inProgress ? UiFontWeight.Bold : UiFontWeight.Regular);
    }

    private static void DrawStat(string texture, int value, Vector2 position, Color color, float alpha) {
        MTexture icon = GFX.Gui[texture];
        float scale = 20f / Math.Max(icon.Width, icon.Height);
        icon.DrawCentered(position, Color.White * alpha, scale);
        SystemTtfFont.DrawVisual(value.ToString(), position + new Vector2(16f, 0f), new Vector2(0f, 0.5f), 0.27f,
            color * alpha);
    }

    private static void RenderFooter(
        MaterialPalette palette,
        ChapterEntry? selected,
        ChapterLayout layout,
        float alpha
    ) {
        string detail = selected is null
            ? UiText.Get("microblocks_qol_chapter_no_available", "没有可用章节")
            : selected.Sid;
        string shownDetail = MaterialTextUtil.Ellipsize(
            detail, layout.Footer.Width, 0.31f);
        SystemTtfFont.DrawVisual(shownDetail, new Vector2(layout.Footer.X, layout.Footer.Center.Y),
            new Vector2(0f, 0.5f), 0.31f,
            palette.OnSurfaceVariant * alpha);
    }

    private static void RenderMouseCursor(MaterialPalette palette, float alpha) {
        Vector2 mouse = MaterialTouch.Position;
        MaterialUiKit.Cursor(mouse, palette, alpha);
    }

    private void RenderSearchBox(MaterialPalette palette, ChapterLayout layout, float alpha) {
        MaterialRect search = layout.Search;
        Color fill = searchFocused ? palette.SurfaceHighest : palette.SurfaceHigh;
        MaterialUi.RoundedRect(search.X, search.Y, search.Width, search.Height,
            search.Height / 2f, fill * alpha);
        motion.RenderStateLayer("chapter.search", search, search.Height / 2f, palette.Primary, alpha);
        if (searchFocused) {
            MaterialUi.RoundedOutline(search.X, search.Y, search.Width, search.Height,
                search.Height / 2f, 2f, palette.Primary * (0.88f * alpha));
        }
        MaterialUiKit.Icon("search", new Vector2(search.X + 28f, search.Center.Y), 23f,
            searchFocused ? palette.Primary : palette.OnSurfaceVariant, alpha);
        string shown = searchText + (searchFocused ? imeText : "");
        string text = shown.Length == 0 ? "搜索地图、地图集或 SID…" : shown;
        Color color = shown.Length == 0 ? palette.OnSurfaceVariant * 0.68f : palette.OnSurface;
        Vector2 textPosition = new(search.X + 56f, search.Center.Y);
        // Advance measuring and pen-aligned drawing keep spaces counted and the caret in place.
        SystemTtfFont.DrawAdvance(
            MaterialTextUtil.Ellipsize(text, search.Width - 78f, 0.36f, byAdvance: true),
            textPosition, new Vector2(0f, 0.5f), 0.36f, color * alpha);
        if (searchFocused && searchBlink.Visible) {
            string visibleInput = MaterialTextUtil.Ellipsize(shown, search.Width - 78f, 0.36f,
                byAdvance: true);
            float caretX = textPosition.X + SystemTtfFont.MeasureAdvance(visibleInput, 0.36f) + 2f;
            MaterialUi.Line(new Vector2(caretX, search.Y + 11f),
                new Vector2(caretX, search.Bottom - 11f), 2f, palette.Primary * alpha);
        }
        float xScale = Engine.ViewWidth / ScreenWidth;
        float yScale = Engine.ViewHeight / ScreenHeight;
        TextInputEXT.SetInputRectangle(new Rectangle(
            (int)(layout.Search.X * xScale),
            (int)(layout.Search.Y * yScale),
            Math.Max(1, (int)(layout.Search.Width * xScale)),
            Math.Max(1, (int)(layout.Search.Height * yScale))
        ));
    }
}
