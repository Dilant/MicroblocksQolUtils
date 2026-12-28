namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed class DescriptionVisibilityTracker<TCandidate> where TCandidate : class {
    internal const long WarningProbeIntervalMs = 500;
    private bool seeded;
    private bool deferredProbe;
    private long nextProbeMs;

    internal readonly HashSet<TCandidate> Active = [];
    internal TCandidate? Sticky { get; private set; }

    internal void Reset() {
        seeded = false;
        deferredProbe = false;
        nextProbeMs = 0;
        Active.Clear();
        Sticky = null;
    }

    internal bool ShouldProbe(bool hasEnter, bool ownerSelected, bool controlsWarning,
        bool controlsRegular, long now) {
        if (!hasEnter || (!controlsWarning && !controlsRegular)) return false;
        if (!seeded) {
            seeded = true;
            deferredProbe = !ownerSelected;
            nextProbeMs = now + WarningProbeIntervalMs;
            return false;
        }
        if (ownerSelected) return false;
        if (deferredProbe) {
            deferredProbe = false;
            nextProbeMs = now + WarningProbeIntervalMs;
            return true;
        }
        if (controlsWarning && now >= nextProbeMs) {
            nextProbeMs = now + WarningProbeIntervalMs;
            return true;
        }
        return false;
    }

    internal void Observe(IReadOnlyList<TCandidate> candidates, bool ownerSelected, bool probed,
        Func<TCandidate, bool> controlled, Func<TCandidate, bool> isWarning,
        Func<TCandidate, bool> isSticky, Func<TCandidate, bool> fadeVisible) {
        TCandidate? visibleRegular = null;
        foreach (TCandidate candidate in candidates) {
            if (!controlled(candidate)) continue;
            if (isWarning(candidate)) {
                if (fadeVisible(candidate)) Active.Add(candidate);
                else if (probed || ownerSelected) Active.Remove(candidate);
            } else if (visibleRegular is null && isSticky(candidate) && fadeVisible(candidate)) {
                visibleRegular = candidate;
            }
        }
        if (visibleRegular is not null) Sticky = visibleRegular;
        else if (ownerSelected || probed) Sticky = null;
        if (Sticky is not null && !Contains(candidates, Sticky)) Sticky = null;
    }

    private static bool Contains(IReadOnlyList<TCandidate> candidates, TCandidate candidate) {
        for (int index = 0; index < candidates.Count; index++) {
            if (ReferenceEquals(candidates[index], candidate)) return true;
        }
        return false;
    }
}
