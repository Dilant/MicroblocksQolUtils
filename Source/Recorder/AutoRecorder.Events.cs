using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {
    private static PlayerDeadBody? PlayerDie(
        On.Celeste.Player.orig_Die orig,
        Player self,
        Vector2 direction,
        bool evenIfInvincible,
        bool registerDeathInStats
    ) {
        PlayerDeadBody? body = orig(self, direction, evenIfInvincible, registerDeathInStats);
        if (body is null) return body;
        RecordingTransitionAutoSave.Cancel();
        // Every real death is registered; the lifecycle owns the phase from here.
        PlayerLifecycle.NotifyDeath(self.Scene as Level);

        if (deathReplayCurrent is { } deathReplay) {
            // ESC -> retry kills the player while paused, so reopen the branch here,
            // or the death cutscene is never captured.
            if (!deathReplayBranchActive) StartDeathReplayBranchAtCurrentTime(seamlessFromPrevious: false);
            double bufferSeconds = Math.Clamp(MicroblocksQolUtilsModule.Settings.DeathReplayBufferSeconds, 10, 60);
            deathReplayClipStartSeconds = Math.Max(0, deathReplay.TimelineTimeSeconds - bufferSeconds);
            deathReplayDeathRoom = (self.Scene as Level)?.Session.Level ?? recordingRoomName ?? "room";
            deathReplayPauseSuspended = false;
        }

        if (current is null || pendingRecordingStop is not null) return body;
        RecordingDeathAction action = SessionState.Die();
        if (action is RecordingDeathAction.Save or RecordingDeathAction.Discard) {
            RequestStop(self.Scene as Level, save: action == RecordingDeathAction.Save);
            return body;
        }
        // Continuing a failed golden attempt is intentionally uncut: keep the death
        // and respawn, and stay latched even after the berry leaves the followers.
        if (action == RecordingDeathAction.Continue || MicroblocksQolUtilsModule.Settings.RecordingKeepFailedAttempts) {
            RecordingTransitionAutoSave.Reset();
            return body;
        }
        // Retain the old prefix until the actual load succeeds. Normal respawn
        // fallback resolves this pending cut when its playable branch starts.
        pendingDeathBranch = true;
        resumeFromSavedState = false;
        branchActive = false;
        branchSeamlessFromPrevious = false;
        waitingForStablePlayer = true;
        pauseSuspended = false;
        return body;
    }

    private static void LevelTransitionTo(
        On.Celeste.Level.orig_TransitionTo orig,
        Level self,
        LevelData next,
        Vector2 direction
    ) {
        orig(self, next, direction);
        if (current is not null) {
            transitioningRoom = true;
            RecordingTransitionAutoSave.Queue(self, next.Name);
        }
    }

    private static void StrawberryOnCollect(On.Celeste.Strawberry.orig_OnCollect orig, Strawberry self) {
        bool golden = self.Golden && self.Follower.Leader is not null;
        Level? level = self.Scene as Level;
        orig(self);
        if (golden && level is not null && SessionState.CollectGolden()) RequestStop(level, save: true);
    }

    private static ScreenWipe CompleteArea(On.Celeste.Level.orig_CompleteArea_bool_bool_bool orig,
        Level self, bool spotlightWipe, bool skipScreenWipe, bool skipCompleteScreen) {
        // RegisterAreaComplete can bank collectibles before the chapter ends.
        // Latch completion here, but keep the active session/branch through the
        // in-level epilogue and wipe. LevelEnd saves the entire timeline once.
        SessionState.CompleteChapter();
        return orig(self, spotlightWipe, skipScreenWipe, skipCompleteScreen);
    }

    private static void LevelExitStarted(Level level, LevelExit exit, LevelExit.Mode mode,
        Session session, HiresSnow snow) {
        // Golden deaths rebuild the entire Level, unlike ordinary room respawns.
        // Carry only the explicitly continued recording through that exact exit.
        continuingGoldenExit = mode == LevelExit.Mode.GoldenBerryRestart
            && SessionState.ContinuingAfterDeath ? exit : null;
    }

    private static void LevelEnd(
        Level level,
        Scene nextScene,
        ref bool shouldReloadPortraits,
        ref bool shouldDissociateEntities
    ) {
        if (current is not null && ReferenceEquals(nextScene, continuingGoldenExit)) {
            continuingGoldenExit = null;
            RecordingTransitionAutoSave.Reset();
            FinalizeDeathReplayCapture();
            respawnAnchor = null;
            observedRespawnPoint = null;
            transitioningRoom = false;
            return;
        }
        // Some modded exits bypass CompleteArea; do not lose an already completed run.
        if (current is not null && (SessionState.ChapterCompleted || level.Completed))
            RequestStop(level, save: true);
        FlushPendingRecordingStop();
        _ = nextScene;
        _ = shouldReloadPortraits;
        _ = shouldDissociateEntities;
        if (current is not null || deathReplayCurrent is not null || runKey.Length > 0) {
            // Every other exit (save & quit, overworld, PICO8, mod teleports, a crashed
            // level) closes the capture and keeps its source + manifest for a later
            // export from the recording library. Death replays are still discarded.
            SealPendingAndReset();
        }
    }

    private static bool CarriesGolden(Player? player) => player?.Leader.Followers
        .Any(follower => follower.Entity is Strawberry { Golden: true }) == true;

    private static bool HasUncollectedGolden(Level level) {
        if (level.Session.MapData is not MapData map) return false;
        return MapCollectibleCache.Get(map).Any(collectible =>
            collectible.Kind == MiniMapCollectibleKind.GoldenBerry
            && string.Equals(collectible.Room, level.Session.Level, StringComparison.Ordinal)
            && !collectible.IsCollected(level.Session));
    }

    private static bool PauseOverlayCleared(Level level) {
        return !level.Paused
            && QolSettingsOverlay.ActivePage is null
            && level.Entities.FindFirst<TextMenu>() is null
            && level.Entities.FindFirst<MaterialModOptions>() is null;
    }
}
