namespace Celeste.Mod.MicroblocksQolUtils;

internal static class OptionDescriptionCandidates {
    internal static List<TDescription> Following<TItem, TDescription>(
        IReadOnlyList<TItem> items,
        TItem owner,
        Func<TItem, TDescription?> descriptionOf,
        Func<TDescription, string> titleOf
    ) where TItem : class where TDescription : class {
        List<TDescription> result = [];
        int index = IndexOf(items, owner);
        for (int next = index + 1; next < items.Count; next++) {
            TDescription? description = descriptionOf(items[next]);
            if (description is null) break;
            if (!string.IsNullOrWhiteSpace(titleOf(description))) result.Add(description);
        }
        return result;
    }

    internal static int IndexOf<TItem>(IReadOnlyList<TItem> items, TItem owner) where TItem : class {
        for (int index = 0; index < items.Count; index++) {
            if (ReferenceEquals(items[index], owner)) return index;
        }
        return -1;
    }
}
