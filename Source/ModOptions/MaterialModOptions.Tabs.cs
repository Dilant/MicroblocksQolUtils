using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private void RestoreTab(bool restoreSaved) {
        int restored = restoreSaved && savedTabId is not null
            ? tabs.FindIndex(tab => tab.Id == savedTabId)
            : -1;
        selectedTab = restored >= 0 ? restored : 0;
        if (restoreSaved && savedItemOrdinal >= 0 && savedItemOrdinal < tabs[selectedTab].Items.Count) {
            tabs[selectedTab].Selection = menu?.IndexOf(tabs[selectedTab].Items[savedItemOrdinal]) ?? -1;
        }
        ApplyTabVisibility();
        EnsureTabVisible(ModOptionsLayout.Create(0f));
    }

    private void SelectTab(int index, bool playSound = true) {
        if (tabs.Count == 0) return;
        CloseDropdown(playSound: false);
        CloseDescriptionOverlay(playSound: false);
        CloseSubpage(playSound: false);
        SaveTabState();
        selectedTab = Math.Clamp(index, 0, tabs.Count - 1);
        rowScroll.Reset();
        ApplyTabVisibility();
        EnsureTabVisible(ModOptionsLayout.Create(0f));
        if (playSound) Audio.Play("event:/ui/main/rollover_down");
    }

    private void MoveTab(int direction) {
        List<int> visible = FilteredTabIndices();
        if (visible.Count == 0) return;
        int position = visible.IndexOf(selectedTab);
        if (position < 0) position = 0;
        int nextPosition = (position + Math.Sign(direction) + visible.Count) % visible.Count;
        SelectTab(visible[nextPosition], playSound: false);
        Audio.Play(direction < 0 ? "event:/ui/main/rollover_up" : "event:/ui/main/rollover_down");
    }

    private void SaveTabState() {
        if (menu is null || tabs.Count == 0) return;
        CaptureNaturalVisibility();
        ModTab tab = tabs[Math.Clamp(selectedTab, 0, tabs.Count - 1)];
        savedTabId = tab.Id;
        tab.Selection = menu.Selection;
        savedItemOrdinal = menu.Current is { } current ? tab.Items.IndexOf(current) : -1;
    }

    private void ApplyTabVisibility(bool invokeSelectionCallbacks = true) {
        if (menu is null || tabs.Count == 0) return;
        if (invokeSelectionCallbacks) menu.Current?.OnLeave?.Invoke();
        ModTab tab = tabs[selectedTab];
        HashSet<TextMenu.Item> active = tab.Items.ToHashSet();
        bool tabVisible = FilteredTabIndices().Contains(selectedTab);
        foreach (TextMenu.Item item in menu.Items) {
            bool visible = tabVisible && active.Contains(item) && naturalVisibility.GetValueOrDefault(item);
            if (visible && !IsDescriptionItem(item))
                visible = MatchesSettingSearch(SourceTabFor(item, tab), item);
            item.Visible = visible;
        }
        menu.MinWidth = Math.Max(600f, ModOptionsLayout.Create(0f).Rows.Width - 54f);
        menu.RecalculateSize();
        // Preserve TextMenu's live selection instead of restoring the tab's previous one.
        int selection = invokeSelectionCallbacks ? tab.Selection : menu.Selection;
        if ((selection < 0 || selection >= menu.Items.Count || !CanSelect(menu.Items[selection]))
            && tab.Selection >= 0 && tab.Selection < menu.Items.Count
            && CanSelect(menu.Items[tab.Selection])) {
            selection = tab.Selection;
        }
        if (selection < 0 || selection >= menu.Items.Count || !CanSelect(menu.Items[selection])) {
            selection = menu.Items.FindIndex(CanSelect);
        }
        menu.Selection = selection;
        tab.Selection = selection;
        if (invokeSelectionCallbacks && selection >= 0) menu.Items[selection].OnEnter?.Invoke();
    }

    private void CaptureNaturalVisibility() {
        if (menu is null || tabs.Count == 0) return;
        ModTab tab = tabs[selectedTab];
        foreach (TextMenu.Item item in tab.Items) {
            if (!IsDescriptionItem(item)
                && !MatchesSettingSearch(SourceTabFor(item, tab), item)) continue;
            naturalVisibility[item] = item.Visible;
        }
    }

    private static string TabPinKey(ModTab tab) => $"mod-options.tab-pin.{tab.Id}";

    private static string FavoriteKey(TextMenu.Item item) =>
        $"mod-options.favorite.{RuntimeHelpers.GetHashCode(item)}";

    private static bool CanSelect(TextMenu.Item item) => item.Visible && item.Selectable;

    private static TabVisual TabVisualFor(ModTab tab, MaterialPalette palette) {
        Color seeded = MaterialPalette.FromSeed(TabAccentSeeds[tab.AccentIndex]).Primary;
        return new TabVisual(tab.Icon, Color.Lerp(palette.Primary, seeded, 0.72f));
    }

    private static string ResolveTabIcon(string id, string title) {
        if (id == "__favorites") return "star";
        if (id is "__status" or "__empty") return "info";
        string value = title.ToLowerInvariant();
        if (ContainsAny(value, "achievement", "成就")) return "dashboard";
        if (ContainsAny(value, "everest", "core", "settings", "config", "设置", "配置")) return "settings";
        if (ContainsAny(value, "boss", "death", "skull", "死亡", "首领", "bosses")) return "skull";
        if (ContainsAny(value, "map", "collab", "lobby", "地图", "大厅")) return "map";
        if (ContainsAny(value, "route", "path", "路线")) return "route";
        if (ContainsAny(value, "bounce", "dash", "ultra", "speed", "movement", "移动", "加速"))
            return "speed";
        if (ContainsAny(value, "record", "video", "movie", "录像", "录制")) return "movie";
        if (ContainsAny(value, "discord", "chat", "social", "聊天")) return "group";
        if (ContainsAny(value, "font", "text", "language", "字体", "语言")) return "font_download";
        if (ContainsAny(value, "key", "input", "keyboard", "按键", "输入")) return "keyboard";
        if (ContainsAny(value, "mirror", "database", "镜像", "数据库")) return "deployed_code";
        if (ContainsAny(value, "berry", "gem", "refill", "草莓", "水晶")) return "blur_on";
        if (ContainsAny(value, "bolt", "电气", "螺栓")) return "bolt";
        return TabIconPool[(int)(StableHash(id + "|" + title) % (uint)TabIconPool.Length)];
    }

    private static bool ContainsAny(string value, params string[] fragments) =>
        fragments.Any(fragment => value.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static uint StableHash(string value) {
        uint hash = 2166136261;
        foreach (char character in value) {
            hash ^= character;
            hash *= 16777619;
        }
        return hash;
    }
}
