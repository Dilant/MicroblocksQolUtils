using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private void RenderTabs(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        MaterialSplitPageChrome.RenderNavigationSurface(layout.Navigation, palette, alpha);
        RenderSearchBox(layout.TabSearch, tabSearch, searchTarget == SearchTarget.Tabs,
            UiText.Get("microblocks_qol_modoptions_search_tabs", "搜索模组…"), "mod-options.search.tabs",
            palette, alpha);
        MaterialUiKit.Text(UiText.Get("microblocks_qol_modoptions_mods", "模组与分类"),
            new Vector2(layout.NavigationItems.X + 8f, layout.Navigation.Y + 91f),
            new Vector2(0f, 0.5f), MaterialTextRole.Label, palette.Primary, alpha,
            scaleOverride: 0.26f);

        tabViewport.Render(layout.NavigationItems, () => {
            List<int> visibleTabs = FilteredTabIndices();
            for (int position = 0; position < visibleTabs.Count; position++) {
                int index = visibleTabs[position];
                ModTab tab = tabs[index];
                MaterialRect rect = layout.Tab(position, tabScroll.Offset);
                if (rect.Bottom < layout.NavigationItems.Y || rect.Y > layout.NavigationItems.Bottom) continue;
                bool selected = index == selectedTab;
                TabVisual visual = TabVisualFor(tab, palette);
                MaterialSplitPageChrome.RenderTabLead(motion, $"mod-options.tab.{tab.Id}", rect,
                    visual.Icon, selected, palette.Primary, palette, alpha);
                float titleWidth = rect.Width - (tab.Pinnable ? 122f : 78f);
                string title = MaterialTextUtil.Ellipsize(tab.Title, titleWidth, 0.29f, UiFontWeight.Bold);
                float titleY = tab.Version.Length == 0 ? rect.Center.Y : rect.Center.Y - 9f;
                MaterialUiKit.Text(title, new Vector2(rect.X + 58f, titleY), new Vector2(0f, 0.5f),
                    MaterialTextRole.Label, selected ? palette.OnSurface : palette.OnSurfaceVariant,
                    alpha, scaleOverride: 0.29f);
                if (tab.Version.Length > 0) {
                    string version = MaterialTextUtil.Ellipsize(tab.Version, titleWidth, 0.21f);
                    MaterialUiKit.Text(version, new Vector2(rect.X + 58f, rect.Center.Y + 14f),
                        new Vector2(0f, 0.5f), MaterialTextRole.Caption,
                        palette.OnSurfaceVariant * 0.78f, alpha, scaleOverride: 0.21f);
                }
                if (tab.Pinnable) {
                    MaterialRect pin = TabPinRect(rect);
                    motion.RenderStateLayer(TabPinKey(tab), pin, pin.Width / 2f,
                        visual.Accent, alpha);
                    MaterialUiKit.Icon("push_pin", pin.Center, 19f,
                        visual.Accent, alpha, filled: IsPinned(tab));
                }
            }
            if (visibleTabs.Count == 0) {
                MaterialUiKit.Text(UiText.Get("microblocks_qol_modoptions_no_tabs", "没有匹配的模组"),
                    layout.NavigationItems.Center, new Vector2(0.5f), MaterialTextRole.Caption,
                    palette.OnSurfaceVariant, alpha, scaleOverride: 0.29f);
            }
        });
    }

    private void RenderRows(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        ModTab tab = tabs[selectedTab];
        TabVisual visual = TabVisualFor(tab, palette);
        MaterialSplitPageChrome.RenderContentSurface(layout.Content, palette, alpha);
        float titleWidth = Math.Max(140f, layout.SettingSearch.X - layout.ContentHeader.X - 210f);
        MaterialSplitPageChrome.RenderContentHeading(layout.ContentHeader, visual.Icon, tab.Title,
            titleWidth, visual.Accent, palette, alpha);
        if (tab.Version.Length > 0) {
            MaterialUiKit.Chip(tab.Version, new Vector2(layout.SettingSearch.X - 16f, layout.ContentHeader.Y + 13f),
                palette, selected: false, alpha);
        }
        RenderSearchBox(layout.SettingSearch, settingSearch, searchTarget == SearchTarget.Settings,
            UiText.Get("microblocks_qol_modoptions_search_settings", "搜索当前设置…"),
            "mod-options.search.settings", palette, alpha);

        PrepareMenuChrome(layout, visual, alpha);
        rowViewport.Render(layout.Rows, () => {
            RenderRowPlacements(layout, palette, alpha, visual.Accent, menu?.Current,
                allowFavorites: true, out bool renderedAny);
            if (!renderedAny) {
                string empty = FilteredTabIndices().Count == 0
                    ? UiText.Get("microblocks_qol_modoptions_no_tabs", "没有匹配的模组")
                    : string.IsNullOrWhiteSpace(settingSearch.Text)
                    ? UiText.Get("microblocks_qol_modoptions_empty", "没有可用设置")
                    : UiText.Get("microblocks_qol_modoptions_no_settings", "没有匹配的设置");
                MaterialUiKit.Text(empty,
                    layout.Rows.Center, new Vector2(0.5f), MaterialTextRole.Body,
                    palette.OnSurfaceVariant, alpha, scaleOverride: 0.36f);
            }
        });
        RenderRowScrollbar(layout, rowScroll, MaxRowScroll(layout), palette, alpha);
    }

    private void RenderSubpage(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        if (subpageStack.Count == 0 || menu is null) return;
        SubpageEntry entry = subpageStack[^1];
        ModOptionsLayout contentLayout = SubpageContentLayout(layout, out var description,
            out var descriptionLines, out float descriptionHeight, out bool descriptionTruncated);
        TabVisual visual = TabVisualFor(tabs[selectedTab], palette);
        MaterialSplitPageChrome.RenderContentSurface(layout.Content, palette, alpha);
        RenderSubpageNav(layout, entry, visual, palette, alpha);
        PrepareMenuChrome(contentLayout, visual, alpha);
        TextMenu.Item? selected = SelectedSubpageItem(entry);
        subpageViewport.Render(contentLayout.Rows, () => {
            RenderRowPlacements(contentLayout, palette, alpha, visual.Accent, selected,
                allowFavorites: false, out bool renderedAny);
            if (!renderedAny) {
                string empty = string.IsNullOrWhiteSpace(entry.Search.Text)
                    ? UiText.Get("microblocks_qol_modoptions_empty", "没有可用设置")
                    : UiText.Get("microblocks_qol_modoptions_no_settings", "没有匹配的设置");
                MaterialUiKit.Text(empty,
                    contentLayout.Rows.Center, new Vector2(0.5f), MaterialTextRole.Body,
                    palette.OnSurfaceVariant, alpha, scaleOverride: 0.36f);
            }
        });
        if (description is not null && descriptionLines is not null) {
            RenderDescription(description,
                SubpageDescriptionRect(layout, descriptionHeight),
                palette, alpha, embedded: false, listRow: true, lines: descriptionLines);
            if (descriptionTruncated) {
                RenderDescriptionDetailsButton(
                    SubpageDescriptionDetailsRect(layout, descriptionLines, descriptionHeight),
                    entry.Container, visual.Accent, palette, alpha);
            }
        }
        RenderRowScrollbar(contentLayout, entry.Scroll, MaxRowScroll(contentLayout), palette, alpha);
    }

    private void PrepareMenuChrome(ModOptionsLayout layout, TabVisual visual, float alpha) {
        if (menu is null) return;
        menu.Alpha = alpha;
        menu.HighlightColor = visual.Accent;
        menu.MinWidth = Math.Max(600f, layout.Rows.Width - 54f);
    }

    private void RenderRowPlacements(ModOptionsLayout layout, MaterialPalette palette, float alpha,
        Color accent, TextMenu.Item? selectedItem, bool allowFavorites, out bool renderedAny) {
        renderedAny = false;
        foreach (RowPlacement placement in RowPlacements(layout)) {
            TextMenu.Item item = placement.Item;
            MaterialRect rect = placement.Rect;
            if (rect.Bottom < layout.Rows.Y || rect.Y > layout.Rows.Bottom) continue;
            renderedAny = true;
            bool selected = selectedItem == item && item.Hoverable;
            if (placement.Description is null
                && TryGetDescriptionItem(item, out TextMenuExt.SubHeaderExt? standalone)) {
                List<string> standaloneLines = DescriptionLines(standalone.Title, rect.Width,
                    embedded: false, listRow: true, out bool standaloneTruncated);
                RenderDescription(standalone, rect, palette, alpha, embedded: false, listRow: true,
                    lines: standaloneLines);
                if (standaloneTruncated) {
                    RenderDescriptionDetailsButton(
                        DescriptionDetailsRect(rect, embedded: false, standaloneLines.Count),
                        item, accent, palette, alpha);
                }
                continue;
            }
            if (item is TextMenu.SubHeader header) {
                string title = MaterialTextUtil.Ellipsize(header.Title, rect.Width - 16f,
                    0.34f, UiFontWeight.Bold);
                MaterialUiKit.Text(title, new Vector2(rect.X + 8f, rect.Center.Y),
                    new Vector2(0f, 0.5f), MaterialTextRole.Section,
                    palette.Primary, alpha, scaleOverride: 0.34f);
                continue;
            }
            Color rowFill = selected
                ? Color.Lerp(palette.SurfaceHighest, accent, 0.10f)
                : palette.SurfaceHigh;
            MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 18f,
                rowFill * ((selected ? 0.96f : 0.48f) * alpha));
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 18f, 1f,
                (selected ? accent : palette.Outline) * ((selected ? 0.34f : 0.12f) * alpha));
            motion.RenderStateLayer(ItemKey(item), rect, 18f, accent, alpha);
            MaterialRect primary = PrimaryRect(placement);
            bool hasDescription = placement.Description is not null;
            if (allowFavorites && CanFavorite(item)) {
                MaterialRect favorite = FavoriteRect(primary);
                motion.RenderStateLayer(FavoriteKey(item), favorite, favorite.Width / 2f,
                    accent, alpha);
                MaterialUiKit.Icon("star", favorite.Center, 21f, accent, alpha,
                    filled: IsFavorite(item));
            }
            if (!RenderStandardItem(item, primary, palette, alpha, selected, hasDescription)) {
                item.Render(new Vector2(primary.X + 60f,
                    hasDescription ? primary.Y + DescribedTitleHeight / 2f : primary.Center.Y), selected);
            }
            if (placement.Description is { } description) {
                List<string> descriptionLines = DescriptionLines(description.Title, rect.Width,
                    embedded: true, listRow: false, out bool descriptionTruncated);
                RenderDescription(description,
                    new MaterialRect(rect.X, rect.Y + DescribedTitleHeight,
                        rect.Width, rect.Bottom - rect.Y - DescribedTitleHeight),
                    palette, alpha, embedded: true, lines: descriptionLines);
                if (descriptionTruncated) {
                    RenderDescriptionDetailsButton(
                        DescriptionDetailsRect(rect, embedded: true, descriptionLines.Count),
                        item, accent, palette, alpha);
                }
            }
        }
    }

    private static void RenderRowScrollbar(ModOptionsLayout layout, MaterialScrollController scroll,
        float maximum, MaterialPalette palette, float alpha) {
        if (maximum <= 0f) return;
        float ratio = layout.Rows.Height / (layout.Rows.Height + maximum);
        float thumbHeight = Math.Max(52f, layout.Rows.Height * ratio);
        float travel = layout.Rows.Height - thumbHeight;
        float y = layout.Rows.Y + scroll.Offset / maximum * travel;
        MaterialUi.RoundedRect(layout.Rows.Right + 8f, layout.Rows.Y, 5f, layout.Rows.Height, 2.5f,
            palette.Outline * (0.20f * alpha));
        MaterialUi.RoundedRect(layout.Rows.Right + 8f, y, 5f, thumbHeight, 2.5f,
            palette.Primary * (0.72f * alpha));
    }

    private void RenderSubpageNav(ModOptionsLayout layout, SubpageEntry entry, TabVisual visual,
        MaterialPalette palette, float alpha) {
        MaterialRect nav = layout.ContentHeader;
        MaterialRect back = layout.SubpageBack;
        MaterialUi.RoundedRect(back.X, back.Y, back.Width, back.Height, back.Height / 2f,
            palette.SurfaceHighest * (0.88f * alpha));
        motion.RenderStateLayer("mod-options.subpage.back", back, back.Height / 2f, visual.Accent,
            alpha);
        MaterialUiKit.Icon("arrow_back", new Vector2(back.X + 26f, back.Center.Y), 20f,
            palette.OnSurfaceVariant, alpha);
        MaterialUiKit.Text(UiText.Get("microblocks_qol_modoptions_back", "返回"),
            new Vector2(back.X + 48f, back.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, palette.OnSurface, alpha, scaleOverride: 0.27f);

        bool variantPage = HasSubpageVariants(entry);
        MaterialRect search = layout.SubpageSearch(variantPage);
        float titleRight = search.X - 18f;
        string path = SubpagePathLabel();
        float titleWidth = Math.Max(120f, titleRight - (back.Right + 18f));
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(path, titleWidth, 0.40f, UiFontWeight.Bold),
            new Vector2(back.Right + 18f, nav.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Title, palette.OnSurface, alpha, scaleOverride: 0.40f);
        RenderSearchBox(search, entry.Search, searchTarget == SearchTarget.Subpage,
            UiText.Get("microblocks_qol_modoptions_search_subpage", "搜索当前页面…"),
            "mod-options.subpage.search", palette, alpha);

        if (variantPage && entry.Container is TextMenuExt.OptionSubMenu optionSubMenu)
            RenderSubpageVariant(layout, entry, optionSubMenu, visual.Accent, palette, alpha);
    }

    private void RenderSubpageVariant(ModOptionsLayout layout, SubpageEntry entry,
        TextMenuExt.OptionSubMenu optionSubMenu, Color accent, MaterialPalette palette, float alpha) {
        MaterialRect control = layout.SubpageVariant;
        bool headerFocused = entry.Selection == -1;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 18f,
            palette.SurfaceHighest * (0.88f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 18f,
            headerFocused ? 2f : 1f,
            (headerFocused ? palette.Primary : palette.Outline)
            * (alpha * (headerFocused ? 1f : 0.52f)));
        motion.RenderStateLayer("mod-options.subpage.variant", control, 18f, accent, alpha);

        bool canGoLeft = optionSubMenu.MenuIndex > 0;
        bool canGoRight = optionSubMenu.MenuIndex < optionSubMenu.Menus.Count - 1;
        MaterialUiKit.Icon("arrow_back", layout.SubpageVariantArrow(left: true).Center, 18f,
            canGoLeft ? palette.OnSurfaceVariant : palette.OnSurfaceVariant * 0.35f, alpha);
        MaterialUiKit.Icon("arrow_forward", layout.SubpageVariantArrow(left: false).Center, 18f,
            canGoRight ? palette.OnSurfaceVariant : palette.OnSurfaceVariant * 0.35f, alpha);
        int variantIndex = Math.Clamp(optionSubMenu.MenuIndex, 0, optionSubMenu.Menus.Count - 1);
        string variant = optionSubMenu.Menus[variantIndex].Item1;
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(variant, control.Width - 124f, 0.28f,
                UiFontWeight.Bold),
            control.Center, new Vector2(0.5f, 0.5f), MaterialTextRole.Label, palette.OnSurface,
            alpha, scaleOverride: 0.28f);
    }

    private bool RenderStandardItem(TextMenu.Item item, MaterialRect rect, MaterialPalette palette,
        float alpha, bool selected, bool hasDescription) {
        bool enabled = !item.Disabled;
        Color labelColor = enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f;
        if (TryGetOption(item, out OptionSnapshot option)) {
            MaterialRect control = option.Kind switch {
                OptionKind.Switch => SwitchControlArea(rect),
                _ => OptionControlRect(rect)
            };
            RenderItemLabel(option.Label, rect, control.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            if (option.Kind == OptionKind.Switch) {
                RenderSwitch(option, rect, palette, alpha, enabled);
            } else if (option.Kind == OptionKind.Dropdown) {
                RenderOptionControl(item, option, rect, palette, alpha, enabled);
            } else {
                RenderOptionSlider(option, rect, palette, alpha, enabled);
            }
            return true;
        }
        if (TryGetIntSlider(item, out IntSliderSnapshot slider)) {
            MaterialRect control = OptionControlRect(rect);
            RenderItemLabel(slider.Label, rect, control.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderIntSlider(slider, rect, palette, alpha, enabled);
            return true;
        }
        if (TryGetStringSetting(item, out StringSettingEntry? stringSetting)) {
            MaterialRect control = TextControlRect(rect);
            float labelWidth = control.X - rect.X - 62f;
            if (ReferenceEquals(stringSetting, inlineEditing) && InlineErrorMessage() is { } reason) {
                // Reserve room for the error reason.
                float errorWidth = SystemTtfFont.MeasureAdvance(reason, 0.24f) + 24f;
                labelWidth = Math.Max(80f, labelWidth - errorWidth);
            }
            RenderItemLabel(stringSetting!.DisplayName, rect, labelWidth, labelColor,
                alpha, hasDescription);
            RenderStringControl(stringSetting, control, palette, alpha, enabled);
            return true;
        }
        if (item is TextMenu.Button button) {
            MaterialRect action = ActionControlRect(rect);
            RenderItemLabel(button.Label, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderActionControl(action, UiText.Get("microblocks_qol_modoptions_open", "打开"),
                palette, alpha, enabled);
            return true;
        }
        if (item is TextMenu.Setting setting) {
            MaterialRect action = ActionControlRect(rect);
            RenderItemLabel(setting.Label, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            string value = setting.Values.Count == 0
                ? UiText.Get("microblocks_qol_modoptions_unbound", "未绑定")
                : string.Format(UiText.Format("microblocks_qol_modoptions_bound", "已绑定 {0} 项"), setting.Values.Count);
            RenderActionControl(action, value, palette, alpha, enabled);
            return true;
        }
        if (IsCompositeMenu(item)) {
            MaterialRect action = ActionControlRect(rect);
            string label = TryGetLabel(item, out string compositeLabel) ? compositeLabel : "";
            RenderItemLabel(label, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderActionControl(action, UiText.Get("microblocks_qol_modoptions_details", "详细设置"),
                palette, alpha, enabled);
            return true;
        }
        if (TryGetLabel(item, out string genericLabel)) {
            MaterialRect action = ActionControlRect(rect);
            RenderItemLabel(genericLabel, rect, action.X - rect.X - 62f, labelColor, alpha,
                hasDescription);
            RenderActionControl(action, UiText.Get("microblocks_qol_modoptions_open", "打开"),
                palette, alpha, enabled);
            return true;
        }
        return false;
    }

    private static void RenderItemLabel(string label, MaterialRect rect, float maximumWidth,
        Color color, float alpha, bool hasDescription) {
        string shown = MaterialTextUtil.Ellipsize(label, Math.Max(80f, maximumWidth),
            0.34f, UiFontWeight.Bold);
        float y = hasDescription ? rect.Y + DescribedTitleHeight / 2f : rect.Center.Y;
        MaterialUiKit.Text(shown,
            new Vector2(rect.X + RowTextOffset, y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, color, alpha, scaleOverride: 0.34f);
    }

    private static void RenderSwitch(OptionSnapshot option, MaterialRect rect, MaterialPalette palette,
        float alpha, bool enabled) {
        bool on = option.Index > 0;
        MaterialRect track = SwitchRect(rect);
        Color trackColor = on ? palette.Primary : palette.Outline * 0.52f;
        MaterialUi.RoundedRect(track.X, track.Y, track.Width, track.Height, track.Height / 2f,
            trackColor * (alpha * (enabled ? 1f : 0.45f)));
        float knobX = on ? track.Right - 15f : track.X + 15f;
        MaterialUi.Circle(new Vector2(knobX, track.Center.Y), 11f,
            (on ? palette.OnPrimary : palette.OnSurfaceVariant) * alpha);
        string current = option.Options.Count == 0
            ? ""
            : option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)];
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(current, 250f, 0.29f, UiFontWeight.Bold),
            new Vector2(track.X - 18f, track.Center.Y), new Vector2(1f, 0.5f),
            MaterialTextRole.Label, enabled ? palette.OnSurfaceVariant : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.29f);
    }

    private void RenderOptionControl(TextMenu.Item item, OptionSnapshot option, MaterialRect rect,
        MaterialPalette palette, float alpha, bool enabled) {
        MaterialRect control = OptionControlRect(rect);
        bool open = dropdownItem == item;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f,
            open ? 2f : 1f, (open ? palette.Primary : palette.Outline) * (alpha * (open ? 1f : 0.52f)));
        string current = option.Options.Count == 0
            ? ""
            : option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)];
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(current, control.Width - 52f, 0.28f, UiFontWeight.Bold),
            new Vector2(control.X + 15f, control.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.28f);
        MaterialUiKit.Text(open ? "▲" : "▼", new Vector2(control.Right - 16f, control.Center.Y),
            new Vector2(1f, 0.5f), MaterialTextRole.Label, palette.OnSurfaceVariant,
            alpha, scaleOverride: 0.20f);
    }

    private static void RenderOptionSlider(OptionSnapshot option, MaterialRect rect,
        MaterialPalette palette, float alpha, bool enabled) {
        MaterialRect control = OptionControlRect(rect);
        RenderSliderBackground(control, palette, alpha);
        MaterialRect track = SliderControlRect(rect);
        float amount = option.Options.Count <= 1 ? 0f : option.Index / (float)(option.Options.Count - 1);
        RenderSliderTrack(track, amount, palette, alpha, enabled);
        string value = option.Options.Count == 0
            ? ""
            : option.Options[Math.Clamp(option.Index, 0, option.Options.Count - 1)];
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(value, control.Width - 30f, 0.27f, UiFontWeight.Bold),
            new Vector2(track.Center.X, track.Y - 5f), new Vector2(0.5f, 1f),
            MaterialTextRole.Label, enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.27f);
    }

    private static void RenderSliderBackground(MaterialRect control, MaterialPalette palette,
        float alpha) {
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f, 1f,
            palette.Outline * (0.52f * alpha));
    }

    private static void RenderIntSlider(IntSliderSnapshot slider, MaterialRect rect,
        MaterialPalette palette, float alpha, bool enabled) {
        MaterialRect control = OptionControlRect(rect);
        RenderSliderBackground(control, palette, alpha);
        MaterialRect track = SliderControlRect(rect);
        float amount = slider.Maximum == slider.Minimum
            ? 0f
            : (slider.Value - slider.Minimum) / (float)(slider.Maximum - slider.Minimum);
        RenderSliderTrack(track, amount, palette, alpha, enabled);
        MaterialUiKit.Text(slider.Value.ToString(),
            new Vector2(track.Center.X, track.Y - 5f),
            new Vector2(0.5f, 1f), MaterialTextRole.Label,
            enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.27f);
    }

    private static void RenderSliderTrack(MaterialRect track, float amount, MaterialPalette palette,
        float alpha, bool enabled) {
        amount = Math.Clamp(amount, 0f, 1f);
        MaterialUi.RoundedRect(track.X, track.Y, track.Width, track.Height, track.Height / 2f,
            palette.Outline * (0.34f * alpha));
        float fill = Math.Max(track.Height, track.Width * amount);
        MaterialUi.RoundedRect(track.X, track.Y, fill, track.Height, track.Height / 2f,
            palette.Primary * (alpha * (enabled ? 1f : 0.45f)));
        MaterialUi.Circle(new Vector2(track.X + track.Width * amount, track.Center.Y), 10f,
            palette.Primary * (alpha * (enabled ? 1f : 0.45f)));
    }

    private void RenderStringControl(StringSettingEntry setting, MaterialRect control,
        MaterialPalette palette, float alpha, bool enabled) {
        bool editing = ReferenceEquals(setting, inlineEditing);
        bool invalid = editing && inlineError is not null;
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Surface * (0.76f * alpha));
        MaterialUi.RoundedOutline(control.X, control.Y, control.Width, control.Height, 16f,
            editing ? 2f : 1f,
            (editing ? (invalid ? Color.OrangeRed : palette.Primary) : palette.Outline)
            * (editing ? alpha : alpha * 0.52f));
        if (invalid) {
            // The reason sits left of the field.
            MaterialUiKit.Text(InlineErrorMessage() ?? "",
                new Vector2(control.X - 18f, control.Center.Y), new Vector2(1f, 0.5f),
                MaterialTextRole.Caption, ErrorTextColor, alpha, scaleOverride: 0.24f);
        }
        float textWidth = control.Width - 62f;
        string shown;
        bool empty;
        Color textColor;
        if (editing && inlineText is not null) {
            TextEditGeometry.TextWindow window = TextEditGeometry.Window(inlineText, textWidth,
                0.27f, UiFontWeight.Bold);
            int caret = Math.Clamp(window.CaretOffset, 0, window.Text.Length);
            string before = window.Text[..caret];
            string after = window.Text[caret..];
            RenderTextSelection(inlineText, window, control.X + 15f, control.Center.Y, palette,
                alpha, 0.27f, UiFontWeight.Bold);
            shown = before + inlineIme + after;
            empty = shown.Length == 0;
            textColor = palette.OnSurface;
            if (inlineBlink.Visible) {
                float caretWidth = SystemTtfFont.MeasureAdvance(before + inlineIme, 0.27f,
                    UiFontWeight.Bold);
                float caretX = Math.Min(control.Right - 36f, control.X + 15f + caretWidth);
                MaterialUi.Line(new Vector2(caretX, control.Y + 8f),
                    new Vector2(caretX, control.Bottom - 8f), 2f, palette.Primary);
            }
            MaterialTextInputFocus.SetTextInputRectangle(control);
        } else {
            shown = setting.Value();
            empty = shown.Length == 0;
            textColor = empty ? palette.OnSurfaceVariant * 0.72f : palette.OnSurface;
            MaterialUiKit.Icon("edit", new Vector2(control.Right - 26f, control.Center.Y), 20f,
                enabled ? palette.Primary : palette.OnSurfaceVariant * 0.5f, alpha);
        }
        // Draw by advance so leading and trailing spaces keep their width.
        SystemTtfFont.DrawAdvance(MaterialTextUtil.Ellipsize(
                empty ? UiText.Get("microblocks_qol_modoptions_text_placeholder", "点击输入") : shown,
                textWidth, 0.27f, UiFontWeight.Bold, byAdvance: true),
            new Vector2(control.X + 15f, control.Center.Y), new Vector2(0f, 0.5f), 0.27f,
            (enabled ? textColor : textColor * 0.45f) * alpha, UiFontWeight.Bold);
    }

    private static void RenderActionControl(MaterialRect control, string value, MaterialPalette palette,
        float alpha, bool enabled) {
        MaterialUi.RoundedRect(control.X, control.Y, control.Width, control.Height, 16f,
            palette.Primary * (0.26f * alpha));
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(value, control.Width - 48f, 0.27f, UiFontWeight.Bold),
            new Vector2(control.X + 14f, control.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f,
            alpha, scaleOverride: 0.27f);
        MaterialUiKit.Icon("arrow_forward", new Vector2(control.Right - 18f, control.Center.Y), 18f,
            enabled ? palette.OnSurface : palette.OnSurfaceVariant * 0.5f, alpha);
    }

    private static void RenderDescription(TextMenuExt.SubHeaderExt description,
        MaterialRect rect, MaterialPalette palette, float alpha, bool embedded = false,
        bool listRow = false, List<string>? lines = null) {
        bool regular = description.TextColor == Color.Gray;
        float descriptionAlpha = embedded ? alpha : alpha * Math.Clamp(description.Alpha, 0f, 1f);
        if (!embedded && descriptionAlpha <= 0.001f) return;
        Color accent = regular ? palette.Primary : Color.Lerp(description.TextColor, Color.White, 0.2f);
        Color textColor = regular ? palette.OnSurfaceVariant : accent;
        float inset = embedded ? 24f : listRow ? 0f : 12f;
        float panelX = rect.X + inset;
        float panelWidth = rect.Width - inset * 2f;
        if (!embedded) MaterialUi.RoundedRect(panelX, rect.Y, panelWidth, rect.Height,
            listRow ? 14f : 18f, accent * (0.13f * descriptionAlpha));
        float textX = embedded ? rect.X + RowTextOffset : panelX + 42f;
        if (!embedded) {
            float iconY = rect.Y + DescriptionTopPadding + DescriptionLineHeight * 0.5f;
            MaterialUiKit.Icon("info", new Vector2(panelX + 22f, iconY), 20f,
                accent, descriptionAlpha, filled: true);
        }
        List<string> renderedLines = lines ?? DescriptionLines(description.Title, rect.Width, embedded, listRow);
        float y = rect.Y + DescriptionTopPadding;
        foreach (string line in renderedLines) {
            float lineCenterY = y + DescriptionLineHeight * 0.5f;
            MaterialUiKit.Text(line, new Vector2(textX, lineCenterY), new Vector2(0f, 0.5f),
                MaterialTextRole.Caption, textColor, descriptionAlpha, scaleOverride: DescriptionScale);
            y += DescriptionLineHeight;
        }
    }

    private void RenderSearchBox(MaterialRect rect, TextEditBuffer buffer, bool focused,
        string placeholder, string interactionKey, MaterialPalette palette, float alpha) {
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, rect.Height / 2f,
            (focused ? palette.SurfaceHighest : palette.SurfaceHigh) * (0.96f * alpha));
        motion.RenderStateLayer(interactionKey, rect, rect.Height / 2f, palette.Primary, alpha);
        if (focused) {
            MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, rect.Height / 2f,
                2f, palette.Primary * (alpha * 0.88f));
        }
        MaterialUiKit.Icon("search", new Vector2(rect.X + 27f, rect.Center.Y), 22f,
            focused ? palette.Primary : palette.OnSurfaceVariant, alpha);
        float textWidth = rect.Width - 74f;
        Vector2 textPosition = new(rect.X + 54f, rect.Center.Y);
        string before = "";
        string after = buffer.Text;
        if (focused) {
            TextEditGeometry.TextWindow window = TextEditGeometry.Window(buffer, textWidth, 0.28f,
                UiFontWeight.Regular);
            int caret = Math.Clamp(window.CaretOffset, 0, window.Text.Length);
            before = window.Text[..caret];
            after = window.Text[caret..];
            RenderTextSelection(buffer, window, textPosition.X, rect.Center.Y, palette, alpha,
                0.28f, UiFontWeight.Regular);
        }
        string shown = before + (focused ? imeText : "") + after;
        bool empty = shown.Length == 0;
        string text = empty ? placeholder : shown;
        Color color = empty ? palette.OnSurfaceVariant * 0.64f : palette.OnSurface;
        // Same origin as the caret, so spaces do not shift the run.
        SystemTtfFont.DrawAdvance(
            MaterialTextUtil.Ellipsize(text, textWidth, 0.28f, byAdvance: true), textPosition,
            new Vector2(0f, 0.5f), 0.28f, color * alpha);
        if (focused && searchBlink.Visible) {
            float caretX = Math.Min(rect.Right - 12f, textPosition.X
                + SystemTtfFont.MeasureAdvance(before + imeText, 0.28f) + 2f);
            MaterialUi.Line(new Vector2(caretX, rect.Y + 9f), new Vector2(caretX, rect.Bottom - 9f),
                2f, palette.Primary * alpha);
        }
        if (!focused) return;
        MaterialTextInputFocus.SetTextInputRectangle(rect);
    }

    /// <summary>
    /// Draws the selection highlight behind a text run, clipped to the visible window.
    /// </summary>
    private static void RenderTextSelection(TextEditBuffer buffer, TextEditGeometry.TextWindow window,
        float textX, float centerY, MaterialPalette palette, float alpha, float scale,
        UiFontWeight weight) {
        if (!buffer.HasSelection) return;
        int from = Math.Clamp(buffer.SelectionStart - window.Start, 0, window.Text.Length);
        int to = Math.Clamp(buffer.SelectionStart + buffer.SelectionLength - window.Start, 0,
            window.Text.Length);
        if (to <= from) return;
        float left = textX + SystemTtfFont.MeasureAdvance(window.Text[..from], scale, weight);
        float right = textX + SystemTtfFont.MeasureAdvance(window.Text[..to], scale, weight);
        if (right - left <= 0.5f) return;
        MaterialUi.RoundedRect(left, centerY - 11f, right - left, 22f, 4f,
            palette.Primary * (alpha * 0.30f));
    }

    private void RenderDropdown(ModOptionsLayout layout, MaterialPalette palette, float alpha) {
        TextMenu.Item? item = dropdownItem;
        if (item is null || !TryGetOption(item, out OptionSnapshot option)) return;
        if (subpageStack.Count > 0)
            layout = SubpageContentLayout(layout, out _, out _, out _, out _);
        MaterialRect dropdown = DropdownRect(layout, item, option.Options.Count);
        MaterialUi.RoundedRect(dropdown.X, dropdown.Y + 5f, dropdown.Width, dropdown.Height, 18f,
            Color.Black * (0.24f * alpha));
        MaterialUi.RoundedRect(dropdown.X, dropdown.Y, dropdown.Width, dropdown.Height, 18f,
            palette.SurfaceHighest * alpha);
        MaterialUi.RoundedOutline(dropdown.X, dropdown.Y, dropdown.Width, dropdown.Height, 18f,
            1f, palette.Outline * (0.62f * alpha));

        int visibleCount = DropdownVisibleCount(option.Options.Count);
        for (int visibleIndex = 0; visibleIndex < visibleCount; visibleIndex++) {
            int optionIndex = dropdownFirstVisible + visibleIndex;
            MaterialRect row = DropdownItemRect(dropdown, visibleIndex);
            bool highlighted = optionIndex == dropdownHighlight;
            bool current = optionIndex == option.Index;
            if (highlighted) {
                MaterialUi.RoundedRect(row.X, row.Y, row.Width, row.Height, 13f,
                    palette.Primary * (0.90f * alpha));
            }
            MaterialUiKit.Text(MaterialTextUtil.Ellipsize(option.Options[optionIndex], row.Width - 52f,
                    0.28f, UiFontWeight.Bold),
                new Vector2(row.X + 14f, row.Center.Y), new Vector2(0f, 0.5f),
                MaterialTextRole.Label, highlighted ? palette.OnPrimary : palette.OnSurface,
                alpha, scaleOverride: 0.28f);
            if (current) {
                MaterialUiKit.Icon("check", new Vector2(row.Right - 20f, row.Center.Y), 19f,
                    highlighted ? palette.OnPrimary : palette.Primary, alpha, filled: true);
            }
        }

        if (option.Options.Count > visibleCount) {
            float trackHeight = dropdown.Height - 16f;
            float thumbHeight = Math.Max(28f, trackHeight * visibleCount / option.Options.Count);
            float maximum = option.Options.Count - visibleCount;
            float thumbY = dropdown.Y + 8f
                + (trackHeight - thumbHeight) * dropdownFirstVisible / maximum;
            MaterialUi.RoundedRect(dropdown.Right - 5f, dropdown.Y + 8f, 3f, trackHeight, 1.5f,
                palette.Outline * (0.28f * alpha));
            MaterialUi.RoundedRect(dropdown.Right - 5f, thumbY, 3f, thumbHeight, 1.5f,
                palette.Primary * (0.84f * alpha));
        }
    }
}
