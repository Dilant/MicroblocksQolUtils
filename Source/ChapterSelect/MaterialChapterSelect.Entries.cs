using System.Collections;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private void RebuildEntries() {
        allEntries.Clear();
        levelSets.Clear();
        levelSets.Add(new LevelSetEntry(RecentGroupId,
            UiText.Get("microblocks_qol_chapter_recent", "最近游玩")));
        levelSets.Add(new LevelSetEntry("", UiText.Get("microblocks_qol_chapter_all_maps", "全部地图")));
        bool showCollabMaps = MicroblocksQolUtilsModule.Settings.ChapterSelectShowCollabMaps;
        SaveData? save = SaveData.Instance;
        foreach (AreaData area in AreaData.Areas) {
            if (area.Mode is null || area.Mode.Length == 0 || area.Mode[0] is null) continue;
            string sid = area.SID ?? area.ID.ToString();
            bool collabMap = CollabUtils2Bridge.IsCollabMap(sid);
            bool collabGym = CollabUtils2Bridge.IsCollabGym(sid);
            bool collabLobby = CollabUtils2Bridge.IsCollabLobby(sid);
            if (!showCollabMaps && (collabMap || collabGym)) continue;
            if (save is not null
                && area.LevelSet == "Celeste"
                && area.ID > save.UnlockedAreas
                && !(save.AssistMode && area.ID <= save.MaxAssistArea)) continue;

            string levelSet = area.LevelSet ?? "Celeste";
            string title = UiText.Get(area.Name, sid);
            string levelSetTitle = levelSet == "Celeste" ? "Celeste" : Dialog.CleanLevelSet(levelSet);
            // Group special collab SIDs by their collab root.
            string? collabName = CollabUtils2Bridge.GetCollabName(sid);
            string groupId = string.IsNullOrWhiteSpace(collabName) ? levelSet : collabName;
            string groupTitle = string.IsNullOrWhiteSpace(collabName)
                ? levelSetTitle
                : CleanGroupTitle(collabName, levelSetTitle);
            string badge = collabLobby ? "LOBBY"
                : collabGym ? "GYM"
                : collabMap ? "COLLAB"
                : levelSet == "Celeste" ? UiText.Get("microblocks_qol_chapter_official", "官方") : "MOD";
            string? lobbySid = collabLobby ? sid : CollabUtils2Bridge.GetLobbyForMap(sid);
            if (string.IsNullOrWhiteSpace(lobbySid)) lobbySid = null;
            ChapterMetadata metadata = ResolveMetadata(area);
            allEntries.Add(new ChapterEntry(
                area, sid, levelSet, groupId, title, levelSetTitle, badge, collabLobby, lobbySid,
                metadata.Author, metadata.Description, metadata.Tags
            ));
            if (levelSets.All(item => !string.Equals(item.Id, groupId, StringComparison.Ordinal)))
                levelSets.Add(new LevelSetEntry(groupId, groupTitle));
        }

        string currentSid = save?.LastArea_Safe.SID ?? "";
        string currentGroup = allEntries.FirstOrDefault(entry => entry.Sid == currentSid)?.GroupId ?? "";
        selectedLevelSet = Math.Max(0, levelSets.FindIndex(item => item.Id == currentGroup));
        FilterEntries(keepArea: true);
    }

    private void FilterEntries(bool keepArea) {
        string? previousSid = keepArea && entries.Count > 0 && selectedIndex < entries.Count
            ? entries[selectedIndex].Sid
            : SaveData.Instance?.LastArea_Safe.SID;
        string group = levelSets.Count == 0 ? "" : levelSets[selectedLevelSet].Id;
        IEnumerable<ChapterEntry> filtered;
        if (group == RecentGroupId) {
            Dictionary<string, int> recentOrder = RecentChapterHistory.Entries
                .Select((sid, index) => (sid, index))
                .GroupBy(item => item.sid, StringComparer.Ordinal)
                .ToDictionary(items => items.Key, items => items.First().index, StringComparer.Ordinal);
            filtered = allEntries
                .Where(entry => recentOrder.ContainsKey(entry.Sid))
                .OrderBy(entry => recentOrder[entry.Sid]);
        } else {
            filtered = group.Length == 0
                ? allEntries
                : allEntries.Where(entry => entry.GroupId == group);
        }
        if (!string.IsNullOrWhiteSpace(searchText)) {
            string search = searchText.Trim();
            filtered = filtered.Where(entry =>
                entry.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || entry.LevelSetTitle.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || entry.Sid.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.Author.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || entry.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || entry.Tags.Any(tag => tag.Text.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            );
        }
        BuildSections(group, filtered.ToList());
        RebuildVisibleEntries(previousSid, resetScroll: true);
    }

    private void BuildSections(string group, List<ChapterEntry> filtered) {
        sections.Clear();
        ungroupedEntries.Clear();

        List<ChapterEntry> groupEntries = group.Length == 0
            ? []
            : allEntries.Where(entry => entry.GroupId == group).ToList();
        List<ChapterEntry> lobbies = groupEntries.Where(entry => entry.CollabLobby).ToList();
        HashSet<string> lobbySids = lobbies.Select(entry => entry.Sid).ToHashSet(StringComparer.Ordinal);
        bool hasGroupedMaps = group.Length > 0
            && lobbies.Count >= 2
            && groupEntries.Any(entry => entry.LobbySid is { } lobbySid
                && lobbySids.Contains(lobbySid)
                && !entry.CollabLobby);

        if (!hasGroupedMaps) {
            ungroupedEntries.AddRange(filtered);
            return;
        }

        ungroupedEntries.AddRange(filtered.Where(entry => entry.LobbySid is not { } lobbySid
            || !lobbySids.Contains(lobbySid)));
        string currentSid = SaveData.Instance?.LastArea_Safe.SID ?? "";
        string? currentLobbySid = allEntries.FirstOrDefault(entry => entry.Sid == currentSid)?.LobbySid;
        foreach (ChapterEntry lobby in lobbies) {
            List<ChapterEntry> sectionEntries = filtered
                .Where(entry => string.Equals(entry.LobbySid, lobby.Sid, StringComparison.Ordinal))
                .ToList();
            if (sectionEntries.Count == 0) continue;
            if (!collapsedSections.ContainsKey(lobby.Sid))
                collapsedSections[lobby.Sid] = !string.Equals(lobby.Sid, currentLobbySid, StringComparison.Ordinal);
            int totalMapCount = Math.Max(0, groupEntries.Count(entry =>
                string.Equals(entry.LobbySid, lobby.Sid, StringComparison.Ordinal)) - 1);
            sections.Add(new ChapterSection(lobby.Sid, lobby, sectionEntries, totalMapCount));
        }
    }

    private void RebuildVisibleEntries(string? previousSid, bool resetScroll) {
        entries.Clear();
        entries.AddRange(ungroupedEntries);
        bool searching = !string.IsNullOrWhiteSpace(searchText);
        foreach (ChapterSection section in sections) {
            section.VisibleStart = entries.Count;
            bool collapsed = !searching && collapsedSections.GetValueOrDefault(section.Id);
            if (!collapsed) entries.AddRange(section.Entries);
            section.VisibleCount = entries.Count - section.VisibleStart;
        }

        selectedIndex = entries.FindIndex(entry => entry.Sid == previousSid);
        selectedIndex = Math.Max(0, selectedIndex);
        if (entries.Count == 0) selectedIndex = 0;
        if (resetScroll) cardScroll.Reset();
        EnsureSelectionVisible();
        EnsureLevelSetVisible();
    }

    private void SelectLevelSet(int index) {
        if (levelSets.Count == 0) return;
        index = (index % levelSets.Count + levelSets.Count) % levelSets.Count;
        if (index == selectedLevelSet) return;
        selectedLevelSet = index;
        Audio.Play("event:/ui/world_map/icon/roll_right");
        FilterEntries(keepArea: false);
    }

    private static void AlignSelectedAreaStats(SaveData save, AreaKey area) {
        if (area.ID < 0 || area.ID >= save.Areas_Safe.Count || area.GetLevelSet() == "Celeste") return;

        AreaStats? persisted = save.GetAreaStatsFor(area);
        if (persisted is null || ReferenceEquals(save.Areas_Safe[area.ID], persisted)) return;

        // Rebind the slot by SID before OuiChapterPanel and Session read it.
        save.Areas_Safe[area.ID] = persisted;
        Logger.Log(LogLevel.Info, "MicroblocksQolUtils/ChapterSelect",
            $"Rebound saved stats for {area.SID} at area={area.ID}");
    }

    private IEnumerator ResumeSavedCollabSession(ChapterEntry entry) {
        Overworld.Maddy.Hide(down: false);
        entry.Area.Wipe(Overworld, false, null);
        Audio.SetMusic(null);
        Audio.SetAmbience(null);
        yield return 0.5f;
        if (!CollabUtils2Bridge.ContinueSavedState(entry.Sid))
            LevelEnter.Go(new Session(entry.Area.ToKey()), fromSaveData: false);
    }

    private void ToggleSection(int sectionIndex) {
        if (sectionIndex < 0 || sectionIndex >= sections.Count
            || !string.IsNullOrWhiteSpace(searchText)) return;
        string? previousSid = entries.Count == 0 ? null : entries[selectedIndex].Sid;
        ChapterSection section = sections[sectionIndex];
        SetSectionCollapsed(sectionIndex, !collapsedSections.GetValueOrDefault(section.Id),
            previousSid);
    }

    private void SetSectionCollapsed(
        int sectionIndex,
        bool collapsed,
        string? previousSid
    ) {
        ChapterSection section = sections[sectionIndex];
        collapsedSections[section.Id] = collapsed;
        Audio.Play(collapsed
            ? "event:/ui/world_map/icon/roll_left"
            : "event:/ui/world_map/icon/roll_right");
        RebuildVisibleEntries(previousSid, resetScroll: false);
    }
}
