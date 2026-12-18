using Celeste;
using Celeste.Mod;
using Celeste.Mod.MicroblocksQolUtils;
using Monocle;

int checks=0;
void Check(bool pass,string message) {checks++;if(!pass)throw new Exception(message);}
string root=Path.GetFullPath(args.Length>0 ? args[0] : ".work/recorder-tests");
Directory.CreateDirectory(root);
(Level level, Player player, Strawberry berry) Begin(AutoRecordingMode mode, GoldenRecordingDeath death=GoldenRecordingDeath.Discard, GoldenRecordingEnd end=GoldenRecordingEnd.BerryCollected, bool replay=false) {
    AutoRecorder.Unload();
    NativeRoomRecording.Started.Clear(); NativeRecordingFinalizer.Jobs.Clear();
    MicroblocksQolUtilsModule.Settings=new(){AutomaticRecording=mode,GoldenRecordingDeath=death,GoldenRecordingEnd=end,DeathReplayEnabled=replay,RecordingDirectory=root};
    AutoRecorder.Load("");
    var level=new Level(); Engine.Scene=level; SpeedrunToolAutoSave.ManualOperationActive=false;
    var player=new Player{Scene=level}; level.Tracker.Player=player;
    var berry=new Strawberry{Golden=true,Scene=level}; berry.Follower.Entity=berry;
    return(level,player,berry);
}
void Pickup(Player p,Strawberry b){b.Follower.Leader=p.Leader;p.Leader.Followers.Add(b.Follower);}
void Tick(Level level) { AutoRecorder.Update(level); AutoRecorder.AfterEngineUpdate(); }
void Advance(double seconds) { foreach(var r in NativeRoomRecording.Started.Where(r=>!r.Stopped)) r.MediaTimeSeconds+=seconds; }

// Real orchestrator: stop cannot relabel or re-arm automatic sessions.
foreach(bool save in new[]{false,true}) {
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(5);
    Check(AutoRecorder.IsRecording && !AutoRecorder.ManualMode,"chapter starts automatic");
    AutoRecorder.StartManual();
    Check(!AutoRecorder.ManualMode,"start during auto must be a no-op");
    AutoRecorder.StopManual(l,save);
    Check(!NativeRoomRecording.Started[0].Stopped,"stop must defer DSP teardown");
    Tick(l); for(int i=0;i<5;i++)Tick(l);
    Check(!AutoRecorder.IsRecording && !AutoRecorder.ManualMode,"stop must remain stopped");
    Check(AutoRecorder.IsDeathReplayRecording,"auto stop must not stop death replay");
    Check(NativeRecordingFinalizer.Jobs.Count==(save?1:0),"save/discard behavior");
    if(save) Check(RecordingLibrary.KindOf(root,NativeRecordingFinalizer.Jobs[0].Output)==RecordingLibraryKind.Automatic,"auto output directory");
    Pickup(p,b);Tick(l);
    Check(!AutoRecorder.IsRecording,"pickup must not re-arm a stopped chapter recording");
    AutoRecorder.StartManual();Tick(l);Advance(2);AutoRecorder.StopManual(l,true);Tick(l);
    Check(RecordingLibrary.KindOf(root,NativeRecordingFinalizer.Jobs.Last().Output)==RecordingLibraryKind.Full,"explicit manual goes to full");
    Check(!AutoRecorder.ManualMode && !AutoRecorder.IsRecording,"manual stop must not fall back to auto");
}

// Golden success boundaries remain latched after the follower detaches.
foreach(var end in Enum.GetValues<GoldenRecordingEnd>()) {
    var(l,p,b)=Begin(AutoRecordingMode.Golden,end:end);Tick(l);
    Check(!AutoRecorder.IsRecording,"golden mode waits for pickup");
    Pickup(p,b);Tick(l);Advance(8);
    On.Celeste.Strawberry.Raise(b); Tick(l);
    Check(AutoRecorder.IsRecording==(end==GoldenRecordingEnd.ChapterComplete),"golden collection end policy");
    if(end==GoldenRecordingEnd.ChapterComplete) {
        l.Completed=true;Tick(l); // Banking chapter stats is not the actual exit.
        Check(AutoRecorder.IsRecording,"RegisterAreaComplete must not stop chapter-end mode");
        Advance(4);On.Celeste.Level.Complete(l);Tick(l);
        Check(AutoRecorder.IsRecording && NativeRecordingFinalizer.Jobs.Count==0,"chapter completion retains the active golden recording");
        Advance(2); Everest.Events.Level.End(l,new Scene());
    }
    for(int i=0;i<5;i++)Tick(l);
    Check(!AutoRecorder.IsRecording && !AutoRecorder.ManualMode,"successful golden must not restart");
    Check(NativeRecordingFinalizer.Jobs.Count==1,"success saves exactly once");
    Check(Math.Abs(NativeRecordingFinalizer.Jobs[0].Clips.Sum(c=>c.DurationSeconds)-(end==GoldenRecordingEnd.ChapterComplete?14:8))<0.01,"correct success timeline endpoint");
}

// Timer-stop/heart cutscenes and CompleteArea's wipe all belong to one source
// and one output, including a tail with no Player entity left in the Level.
foreach(bool manual in new[]{false,true}) foreach(bool completeHook in new[]{false,true}) {
    var(l,p,b)=Begin(manual?AutoRecordingMode.Off:AutoRecordingMode.Chapter);
    if(manual)AutoRecorder.StartManual(); Tick(l); Advance(5);
    var source=NativeRoomRecording.Started.Single();
    l.Completed=true; Tick(l); Advance(3);
    if(completeHook)On.Celeste.Level.Complete(l);
    Tick(l); Advance(2);
    Check(AutoRecorder.IsRecording && !source.Stopped && NativeRecordingFinalizer.Jobs.Count==0,
        "completion finalized before the in-level tail");
    l.Tracker.Player=null; Tick(l); Advance(1);
    Check(NativeRoomRecording.Started.Count==1,"completion split the capture source");
    Everest.Events.Level.End(l,new Scene());
    Check(!AutoRecorder.IsRecording && source.Stopped,"level exit did not stop completed capture");
    var job=NativeRecordingFinalizer.Jobs.Single();
    Check(job.Clips.Count==1 && job.Clips[0].DurationSeconds==11,"completion lost or split the epilogue");
    Check(RecordingLibrary.KindOf(root,job.Output)==(manual?RecordingLibraryKind.Full:RecordingLibraryKind.Automatic),
        "completion changed recording ownership");
    Everest.Events.Level.End(l,new Scene());
    Check(NativeRecordingFinalizer.Jobs.Count==1,"repeated level end saved twice");
}
// An explicit stop during the epilogue still wins and cannot be restarted by
// completion, even if the automatic setting is toggled afterwards.
foreach(bool save in new[]{false,true}) {
    var(l,p,b)=Begin(AutoRecordingMode.Chapter); Tick(l); Advance(5);
    On.Celeste.Level.Complete(l); Tick(l); Advance(2);
    AutoRecorder.StopManual(l,save); Tick(l); Advance(3);
    MicroblocksQolUtilsModule.Settings.AutomaticRecording=AutoRecordingMode.Off; Tick(l);
    MicroblocksQolUtilsModule.Settings.AutomaticRecording=AutoRecordingMode.Chapter; Tick(l);
    Check(!AutoRecorder.IsRecording,"explicit tail stop restarted automatic capture");
    Everest.Events.Level.End(l,new Scene());
    Check(NativeRecordingFinalizer.Jobs.Count==(save?1:0),"exit ignored explicit tail save/discard");
    if(save)Check(NativeRecordingFinalizer.Jobs.Single().Clips.Sum(c=>c.DurationSeconds)==7,
        "explicit stop included time after the stop request");
}

// All six golden policy combinations, including real LevelExit golden restarts.
foreach(var death in Enum.GetValues<GoldenRecordingDeath>()) foreach(var end in Enum.GetValues<GoldenRecordingEnd>()) {
    var(l,p,b)=Begin(AutoRecordingMode.Golden,death,end,replay:true);Pickup(p,b);Tick(l);Advance(7);
    On.Celeste.Player.Raise(p,false);Tick(l);Check(AutoRecorder.IsRecording,"invincible hit isn't death");
    On.Celeste.Player.Raise(p);Check(!NativeRoomRecording.Started[0].Stopped,"death hook must defer native stop");
    Tick(l);
    Check(AutoRecorder.IsRecording==(death==GoldenRecordingDeath.Continue),"golden death choice");
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="自动录像")== (death==GoldenRecordingDeath.Save?1:0),"save failed attempt only when requested");
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"death replay waits for the whole death sequence");
    var exit=new LevelExit(); Everest.Events.Level.Exit(l,exit,LevelExit.Mode.GoldenBerryRestart); Everest.Events.Level.End(l,exit);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==1,"death replay independently saves");
    var resumed=new Level(); var respawned=new Player{Scene=resumed}; resumed.Tracker.Player=respawned;
    Tick(resumed);Advance(3);Tick(resumed);
    Check(AutoRecorder.IsRecording==(death==GoldenRecordingDeath.Continue),"continue survives golden LevelExit without pickup");
    if(death==GoldenRecordingDeath.Continue) {
        Check(AutoRecorder.ContinuingAfterGoldenDeath,"continued run status");
        Check(!AutoRecorder.CanSaveTransitionTimeline,"uncut failed golden run must not arm recovery rewinds");
        On.Celeste.Player.Raise(respawned);Tick(resumed);respawned.Dead=false;Advance(2);Tick(resumed);
        On.Celeste.Level.Complete(resumed); Tick(resumed);
        Everest.Events.Level.End(resumed,new Scene());
        var job=NativeRecordingFinalizer.Jobs.Single(j=>j.Description=="自动录像");
        Check(Math.Abs(job.Clips.Sum(c=>c.DurationSeconds)-12)<0.01,"continue retains failures instead of trimming to respawn");
        Check(!AutoRecorder.ManualMode && !AutoRecorder.IsRecording,"continued run ends once");
    } else {
        var nextBerry=new Strawberry{Golden=true,Scene=resumed};nextBerry.Follower.Entity=nextBerry;Pickup(respawned,nextBerry);Tick(resumed);
        Check(AutoRecorder.IsRecording,"next golden challenge starts after failure");
    }
}

// Manual SL only edits video: respect all of SRT's Waiting/wipe time, and open
// on its first presented playable frame without our game-freeze/auto-save gate.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(3);
    AutoRecorder.SuspendForManualSl();
    var saved=AutoRecorder.CaptureTimeline(l)!;
    Check(saved.Clips.Sum(c=>c.DurationSeconds)==3,"manual save snapshot did not retain the exact prefix");
    SpeedrunToolAutoSave.ManualOperationActive=true;
    Advance(10); Tick(l); AutoRecorder.ManualSlPresented(100);
    Check(AutoRecorder.CaptureTimeline(l)!.Clips.SequenceEqual(saved.Clips),"SRT save wait leaked into video");
    SpeedrunToolAutoSave.ManualOperationActive=false;
    using (CapturePresentationGate.Auxiliary()) {
        AutoRecorder.SuspendForExternalOperation();
        AutoRecorder.ManualSlPresented(999);
        Check(AutoRecorder.CaptureTimeline(l)!.Clips.SequenceEqual(saved.Clips), "progress reopened manual wait");
    }
    l.Wipe = new(); AutoRecorder.ManualSlPresented(998);
    Check(AutoRecorder.CaptureTimeline(l)!.Clips.SequenceEqual(saved.Clips), "wipe reopened manual wait");
    l.Wipe = null;
    AutoRecorder.ManualSlPresented(101); Advance(2); Tick(l);
    var full=NativeRoomRecording.Started.First();
    Check(full.RequestedFrame==101,"manual save resume did not request a boundary keyframe");
    AutoRecorder.SuspendForManualSl(loading:true);
    AutoRecorder.RestoreTimeline(l,saved);
    SpeedrunToolAutoSave.ManualOperationActive=true; Advance(20); Tick(l); AutoRecorder.ManualSlPresented(200);
    Check(AutoRecorder.CaptureTimeline(l)!.Clips.SequenceEqual(saved.Clips),"manual load wait reopened the abandoned branch");
    SpeedrunToolAutoSave.ManualOperationActive=false;
    using (CapturePresentationGate.Auxiliary()) {
        AutoRecorder.SuspendForExternalOperation(); AutoRecorder.ManualSlPresented(999);
    }
    AutoRecorder.ManualSlPresented(201); Advance(2); AutoRecorder.StopManual(l,true); Tick(l);
    var clips=NativeRecordingFinalizer.Jobs.Last().Clips;
    Check(clips.Count==2 && clips[0].DurationSeconds==3 && clips[1].StartSeconds==35
        && clips[1].DurationSeconds==2 && clips[1].SeamlessFromPrevious,"manual SL retained waits, failed gameplay or crossfade");
}

// Clear/GC progress has no save/load callback. Exclude its time in both sinks.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(3);
    using (CapturePresentationGate.Auxiliary()) {
        AutoRecorder.SuspendForExternalOperation(); Advance(5);
        AutoRecorder.SuspendForExternalOperation(); AutoRecorder.ManualSlPresented(400);
        Check(AutoRecorder.CaptureTimeline(l)!.Clips.Sum(c=>c.DurationSeconds)==3,
            "clear/GC progress time entered the prefix");
    }
    AutoRecorder.ManualSlPresented(401); Advance(2); AutoRecorder.StopManual(l,true); Tick(l);
    var clips=NativeRecordingFinalizer.Jobs.Last().Clips;
    Check(clips.Count==2 && clips[0].DurationSeconds==3 && clips[1].StartSeconds==8
        && clips[1].DurationSeconds==2 && clips[1].SeamlessFromPrevious,
        "clear/GC exclusion retained a frozen hold or added a crossfade");
}

{
    var(l,p,b)=Begin(AutoRecordingMode.Off); Tick(l);
    AutoRecorder.SuspendForManualSl(); // A manual save made before recording.
    AutoRecorder.StartManual(); Tick(l);
    Check(AutoRecorder.IsRecording,"pre-existing manual SL blocked starting a recording with no capture callbacks");
}

{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter); Tick(l); Advance(1);
    l.Transitioning=true; On.Celeste.Level.Transition(l); AutoRecorder.Update(l);
    Check(!AutoRecorder.CanSaveTransitionTimeline,"save armed before transition coroutine finished");
    l.Transitioning=false; // Finishes AFTER the QolHud update in the same tick.
    AutoRecorder.AfterEngineUpdate();
    Check(AutoRecorder.CanSaveTransitionTimeline,"transition save waited for an unnecessary next physics update");
}

// Default manual/chapter editing still removes failed branches.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter); Tick(l); Advance(3);
    var saved = AutoRecorder.CaptureTimeline(l)!;
    Advance(4); On.Celeste.Player.Raise(p); Tick(l);
    p.Dead=false; AutoRecorder.RestoreTimeline(l,saved); Tick(l); Advance(2);
    AutoRecorder.StopManual(l,true); Tick(l);
    var clips=NativeRecordingFinalizer.Jobs.Single().Clips;
    Check(clips.Count==2 && clips[1].SeamlessFromPrevious,"validated saved-state recovery still crossfades");
    Check(clips.Sum(c=>c.DurationSeconds)==5,"seamless recovery kept failed gameplay");
}
// An internal recovery reopens the full recording from its accepted source frame
// (not the later wall clock / first QolHud.Update).
// A death replay keeps recording until the death sequence settles,
// so it is never closed mid-cutscene.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(3);
    AutoRecorder.SuspendForInternalSave(100);
    var saved=AutoRecorder.CaptureTimeline(l)!;
    Advance(1); AutoRecorder.ResumeAfterInternalSave(200); Advance(2);
    On.Celeste.Player.Raise(p); AutoRecorder.AfterEngineUpdate();
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,
        "death replay closed inside the death sequence");
    var full=NativeRoomRecording.Started.First();
    p.Dead=false; AutoRecorder.RestoreTimeline(l,saved);
    AutoRecorder.StageInternalRecoveryResume();
    var death=NativeRoomRecording.Started.Last();
    Check(!ReferenceEquals(full,death) && !death.Stopped,"recovery disturbed the death sink mid-cutscene");
    full.ResumeFrameTimestamp=0; full.MediaTimeSeconds=10; death.MediaTimeSeconds=1;
    AutoRecorder.PrepareInternalSaveResume(1000);
    Check(full.RequestedFrame==1000,"recovery did not request a GOP boundary from the full sink");
    Advance(0.5);
    Check(!AutoRecorder.TryResumeAfterInternalSave(),"full sink reopened without an accepted frame");
    Check(AutoRecorder.CaptureTimeline(l)!.Clips.SequenceEqual(saved.Clips),"GPU wait entered the saved prefix");
    full.ResumeFrameTimestamp=1001; full.AcceptedFrameTime=10;
    Check(AutoRecorder.TryResumeAfterInternalSave(),"accepted full frame did not resume recovery");
    Advance(2);
    Check(AutoRecorder.IsDeathReplayRecording,"death replay ended before the scene settled");
    AutoRecorder.AfterEngineUpdate();
    var replay=NativeRecordingFinalizer.Jobs.Last(j=>j.Description=="死亡回放");
    Check(replay.PreferVideoCopy,"recovery regressed death replay to mandatory full video transcode");
    Check(replay.Clips.Count>0 && replay.Clips.Sum(c=>c.DurationSeconds)>0,"recovery dropped the death replay");
    p.Dead=false; AutoRecorder.RestoreTimeline(l,saved); AutoRecorder.StageInternalRecoveryResume();
    full.AcceptedFrameTime=20; full.MediaTimeSeconds=20.3;
    AutoRecorder.PrepareInternalSaveResume(2000);
    Check(AutoRecorder.TryResumeAfterInternalSave(),"repeated recovery could not resume");
    Advance(2); AutoRecorder.StopManual(l,true); AutoRecorder.AfterEngineUpdate();
    var clips=NativeRecordingFinalizer.Jobs.Last(j=>j.Description!="死亡回放").Clips;
    Check(clips.Count==2 && clips[0].DurationSeconds==3 && clips[1].StartSeconds==20
        && clips[1].SeamlessFromPrevious,"repeated recovery retained failed gameplay or used resume wall time/crossfade");
}
// A death replay carries the whole death cutscene and ends on the black frame
// where the respawn wipe appears, and the next replay begins on that same frame.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(4);
    On.Celeste.Player.Raise(p); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"death replay closed at the death moment");
    l.Entities.DeadBody=new PlayerDeadBody();
    for(int i=0;i<3;i++){Advance(0.2);Tick(l);}
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"death replay closed during the death cutscene");
    l.Wipe=new(){WipeIn=false,Percent=0.5f}; Advance(0.3); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"death replay closed on the wipe-out");
    l.Wipe.Percent=1f; Advance(0.2); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"death replay closed before the respawn wipe");
    // The reload replaces the room and the respawn wipe appears while the screen is black.
    l.Entities.DeadBody=null; p.Dead=false; l.Wipe=new(){WipeIn=true,Percent=0.0f}; Advance(0.1); Tick(l);
    var replay=NativeRecordingFinalizer.Jobs.Last(j=>j.Description=="死亡回放");
    Check(replay.Clips[0].StartSeconds==0 && Math.Abs(replay.Clips.Sum(c=>c.DurationSeconds)-5.2)<0.01,
        "death replay did not run from the pre-death buffer to the black frame");
    Check(AutoRecorder.IsDeathReplayRecording,"next death replay did not begin on the black frame");
}
// ESC -> retry kills the player while still paused,
// and pausing had closed the retained death branch.
// The death cutscene and its wipe must still be recorded.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(3);
    l.Paused=true; Tick(l); Advance(5);
    On.Celeste.Player.Raise(p); Tick(l);
    l.Paused=false;
    l.Entities.DeadBody=new PlayerDeadBody(); Advance(0.4); Tick(l);
    l.Wipe=new(){WipeIn=false,Percent=0.5f}; Advance(0.3); Tick(l);
    l.Entities.DeadBody=null; p.Dead=false; l.Wipe=new(){WipeIn=true,Percent=0f}; Advance(0.1); Tick(l);
    var replay=NativeRecordingFinalizer.Jobs.Last(j=>j.Description=="死亡回放");
    Check(replay.Clips.Any(c=>c.StartSeconds>7.9 && c.DurationSeconds>0.5),
        "pause→retry death cutscene and wipe were not recorded");
}
// A golden death replaces the whole Level.
// The next replay must still begin on the restart's fade-in.
{
    var(l,p,b)=Begin(AutoRecordingMode.Golden,GoldenRecordingDeath.Discard,replay:true); Pickup(p,b); Tick(l); Advance(4);
    On.Celeste.Player.Raise(p); Tick(l);
    var exit=new LevelExit(); Everest.Events.Level.Exit(l,exit,LevelExit.Mode.GoldenBerryRestart); Everest.Events.Level.End(l,exit);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==1,"golden death replay not saved");
    var resumed=new Level(); var respawned=new Player{Scene=resumed};
    respawned.StateMachine.State=Player.StIntroRespawn;
    resumed.Tracker.Player=respawned; resumed.Wipe=new(){WipeIn=true,Percent=0.0f};
    Tick(resumed);
    Check(AutoRecorder.IsDeathReplayRecording,"next replay missed the golden restart fade-in");
}
// Saved branches contain immutable edit references to one append-only source.
// Loading/clearing game slots must not recycle the source backing older routes.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter); Tick(l); Advance(2);
    var shared=AutoRecorder.CaptureTimeline(l)!;
    var source=NativeRoomRecording.Started.Single();
    Check(shared.RecordingSource==source.Path,"snapshot omitted its source identity");
    Check(shared.Clips is System.Collections.Generic.ICollection<RecordingClip> { IsReadOnly:true },"captured prefix is mutable");
    Advance(3); var x=AutoRecorder.CaptureTimeline(l)!;
    Check(AutoRecorder.TryRestoreTimeline(l,shared),"shared branch restore failed"); Tick(l); Advance(4);
    var y=AutoRecorder.CaptureTimeline(l)!;
    Check(x.Clips.Sum(c=>c.DurationSeconds)==5 && y.Clips.Sum(c=>c.DurationSeconds)==6,
        "branch creation mutated the previous saved prefix");
    Check(NativeRoomRecording.Started.Count==1 && !source.Stopped
        && y.Clips.All(c=>c.Source==source.Path),"branching duplicated/stopped the footage source");
    Check(AutoRecorder.TryRestoreTimeline(l,x),"older X prefix was discarded by Y"); Tick(l); Advance(1);
    AutoRecorder.StopManual(l,true); Tick(l);
    var clips=NativeRecordingFinalizer.Jobs.Single().Clips;
    Check(clips.Sum(c=>c.DurationSeconds)==6 && clips.All(c=>c.Source==source.Path),"export selected Y instead of restored X");
    Check(clips.Last().SeamlessFromPrevious,"restored branch lost its hard-cut boundary");
}
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter); Tick(l); Advance(2);
    var saved=AutoRecorder.CaptureTimeline(l)!;
    Check(!AutoRecorder.TryRestoreTimeline(l,new([],RecordingSource:"previous-run.mkv")),"empty old-session prefix accepted");
    Check(!AutoRecorder.TryRestoreTimeline(l,new([])),"unidentified empty prefix accepted");
    Check(!AutoRecorder.TryRestoreTimeline(l,saved with { RespawnAnchorClips=[new("other.mkv",0,1,"",0)] }),
        "foreign respawn prefix accepted");
    Check(AutoRecorder.CaptureTimeline(l)!.Clips.SequenceEqual(saved.Clips),"invalid load changed the live prefix");
    AutoRecorder.BreakForUntrackedLoad(l); Tick(l); Advance(1);
    var fresh=AutoRecorder.CaptureTimeline(l)!;
    Check(fresh.Clips.Count==1 && fresh.Clips[0].DurationSeconds==1 && !fresh.Clips[0].SeamlessFromPrevious,
        "unknown load fabricated continuity with unrelated gameplay");
}
// Stop while still dead must not export the temporarily retained failed route.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter); Tick(l); Advance(2);
    AutoRecorder.SuspendForInternalSave(100); Advance(1); AutoRecorder.ResumeAfterInternalSave(200);
    Advance(4); AutoRecorder.SuspendForManualSl(); AutoRecorder.ManualSlPresented(300);
    Advance(1); On.Celeste.Player.Raise(p);
    AutoRecorder.StopManual(l,true); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Single().Clips.Sum(c=>c.DurationSeconds)==2,
        "stop during pending death exported a failed branch");
}
// Copies isolate both the successful-prefix and normal-respawn-prefix arrays.
{
    var clips=new List<RecordingClip>{new("source",0,1,"",0)};
    var copy=new RecordingTimelineSnapshot(clips,clips,"auto-version","source").Copy();
    clips.Clear();
    Check(copy.Clips.Count==1 && copy.RespawnAnchorClips!.Count==1 && copy.RecoveryVersionId=="auto-version"
        && copy.RecordingSource=="source","snapshot copy aliased a mutable list or lost context");
}
foreach(var mode in new[]{AutoRecordingMode.Off,AutoRecordingMode.Chapter}) {
    var(l,p,b)=Begin(mode);if(mode==AutoRecordingMode.Off)AutoRecorder.StartManual();Tick(l);Advance(5);
    On.Celeste.Player.Raise(p);Tick(l);p.Dead=false;Tick(l);Advance(2);AutoRecorder.StopManual(l,true);Tick(l);
    Check(Math.Abs(NativeRecordingFinalizer.Jobs.Single().Clips.Sum(c=>c.DurationSeconds)-2)<0.01,"legacy success-only editing preserved");
}

{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter);Tick(l);Advance(3);
    l.Paused=true;Tick(l);Advance(10);AutoRecorder.StopManual(l,true);Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Single().Clips.Sum(c=>c.DurationSeconds)==3,"stop during pause excludes overlay");
    l.Paused=false;Tick(l);Check(!AutoRecorder.IsRecording,"unpause doesn't restart stopped auto");
    MicroblocksQolUtilsModule.Settings.AutomaticRecording=AutoRecordingMode.Off;Tick(l);
    MicroblocksQolUtilsModule.Settings.AutomaticRecording=AutoRecordingMode.Chapter;Tick(l);
    Check(AutoRecorder.IsRecording,"deliberate off/on re-arms auto");
    Advance(1);MicroblocksQolUtilsModule.Settings.AutomaticRecording=AutoRecordingMode.Off;Tick(l);
    Check(!AutoRecorder.IsRecording && NativeRecordingFinalizer.Jobs.Count==2,"disabling auto saves the active session");
}
{
    var(l,p,b)=Begin(AutoRecordingMode.Golden,GoldenRecordingDeath.Continue);Pickup(p,b);Tick(l);Advance(3);
    On.Celeste.Player.Raise(p);Tick(l);var exit=new LevelExit();Everest.Events.Level.Exit(l,exit,LevelExit.Mode.GiveUp);Everest.Events.Level.End(l,exit);
    Check(!AutoRecorder.IsRecording,"give-up must not leak a continued recording");
}
{
    var(l,p,b)=Begin(AutoRecordingMode.Golden,GoldenRecordingDeath.Save);Pickup(p,b);Tick(l);Advance(1);
    MicroblocksQolUtilsModule.Settings.GoldenRecordingDeath=GoldenRecordingDeath.Discard;
    On.Celeste.Player.Raise(p);Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count==1,"policy snapshot isn't changed halfway through a run");
    var job=NativeRecordingFinalizer.Jobs.Single();
    Check(job.Clips.Sum(c=>c.DurationSeconds)==1,"death save retains failed branch");
}
{
    var(l,p,b)=Begin(AutoRecordingMode.Off);AutoRecorder.StartManual();NativeRoomRecording.FailNextStart=true;Tick(l);
    Check(AutoRecorder.ManualMode && !AutoRecorder.IsRecording,"failed encoder start keeps explicit pending request");
    Tick(l);Advance(1);On.Celeste.Level.Complete(l);Tick(l);Tick(l);
    Everest.Events.Level.End(l,new Scene());
    Check(!AutoRecorder.ManualMode && !AutoRecorder.IsRecording,"manual completion clears the request");
    AutoRecorder.StartManual();Tick(l);Check(AutoRecorder.ManualMode && AutoRecorder.IsRecording,"explicit manual can start after a previous completion");
}
Check(RecordingLibrary.KindOf(root,Path.Combine(root,"auto","map","a.mp4"))==RecordingLibraryKind.Automatic,"classify automatic");
Check(RecordingLibrary.KindOf(root,Path.Combine(root,"autonomous","a.mp4"))==RecordingLibraryKind.Full,"directory boundary must be exact");
Check(RecordingLibrary.KindOf(root,Path.Combine(root,"deaths","map","a.mp4"))==RecordingLibraryKind.DeathReplay,"classify deaths");
Check(RecordingLibrary.KindOf(root,Path.Combine(root,"legacy-map","a.mp4"))==RecordingLibraryKind.Full,"legacy output preserved");
// A manual load during the death cutscene
// ends the replay on the load frame and starts the next one there.
// It must never splice the cutscene into the restored state,
// even when the loaded level still reports a cutscene/transition.
foreach(bool deepCutscene in new[]{false,true}) {
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:true); Tick(l); Advance(4);
    On.Celeste.Player.Raise(p); Tick(l);
    l.Entities.DeadBody=new PlayerDeadBody(); Advance(0.6); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"load replay ended before the load");
    AutoRecorder.SuspendForManualSl(loading:true);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==1,"manual load did not end the death replay");
    var loaded=NativeRecordingFinalizer.Jobs.Last(j=>j.Description=="死亡回放");
    Check(loaded.Clips.Count==1 && loaded.Clips[0].StartSeconds==0
        && Math.Abs(loaded.Clips.Sum(c=>c.DurationSeconds)-4.6)<0.01,"manual load did not stop the replay on the load frame");
    Check(AutoRecorder.IsDeathReplayRecording,"next replay did not start at the load");
    // The restored save fades in; ManualSlPresented reopens the new recording.
    l.Entities.DeadBody=null; p.Dead=false; l.InCutscene=deepCutscene; l.Wipe=new(){WipeIn=true,Percent=0f};
    Advance(0.5); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==1,"loaded level produced a spliced replay");
    l.Wipe=null;
    AutoRecorder.ManualSlPresented(1000); Advance(1); Tick(l);
    l.InCutscene=false; Advance(0.2); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==1,"manual-sl resume reproduced the spliced replay");
    Check(AutoRecorder.IsDeathReplayRecording,"death replay stopped after the load");
}
// PlayerLifecycle owns the player live-state phases.
{
    var l=new Level(); var p=new Player{Scene=l}; l.Tracker.Player=p;
    PlayerLifecycle.ResetRun();
    Check(PlayerLifecycle.State==PlayerLiveState.EnteringLevel,"run starts in EnteringLevel");
    Check(PlayerLifecycle.AdvanceOnce(l).EnteredAlive,"level entry settles to Alive");
    Check(!PlayerLifecycle.AdvanceOnce(l).EnteredAlive && PlayerLifecycle.State==PlayerLiveState.Alive,"Alive is stable");
    Check(PlayerLifecycle.NotifyDeath().EnteredDying && PlayerLifecycle.InDeathSequence,"death latches Dying");
    l.Entities.DeadBody=new PlayerDeadBody();
    Check(!PlayerLifecycle.AdvanceOnce(l).LeftDying,"dead body keeps Dying");
    l.Entities.DeadBody=null; p.Dead=false; l.Wipe=new(){WipeIn=true,Percent=0f};
    var respawn=PlayerLifecycle.AdvanceOnce(l);
    Check(respawn.LeftDying && respawn.EnteredRespawning,"respawn wipe starts the next segment");
    l.Wipe=null;
    Check(PlayerLifecycle.AdvanceOnce(l).EnteredAlive,"respawn settles to Alive");
    PlayerLifecycle.NotifyDeath();
    Check(PlayerLifecycle.Rewind().LeftDying && PlayerLifecycle.State==PlayerLiveState.Alive,"manual load rewinds the death");
}
// A death that happened with no replay open must never be exported by a later recording.
{
    var(l,p,b)=Begin(AutoRecordingMode.Chapter,replay:false); Tick(l); Advance(3);
    On.Celeste.Player.Raise(p); Tick(l);
    MicroblocksQolUtilsModule.Settings.DeathReplayEnabled=true;
    l.Entities.DeadBody=null; p.Dead=false; l.Wipe=new(){WipeIn=true,Percent=0f}; Advance(0.1); Tick(l);
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"a death with no open replay was exported");
    Advance(3); Everest.Events.Level.End(l,new Scene());
    Check(NativeRecordingFinalizer.Jobs.Count(j=>j.Description=="死亡回放")==0,"a later recording exported the earlier death");
}
// Capture-time freeze markers: the whole-file scan cannot tell which room froze,
// so a rhythm room must be able to keep its frozen phase.
{
    var log = new RecordingFreezeMarkers(60);
    // Two 60-Hz frames in a row: ordinary pacing, never a freeze.
    log.Observe(1_000_000_000, 0.0, () => ("a", false, "stall"));
    log.Observe(1_016_666_667, 1 / 60d, () => ("a", false, "stall"));
    Check(log.Markers.Count == 0, "ordinary frame pacing was marked as a freeze");
    // A 1.5 s gap while loading: the frozen span starts at the next missing frame.
    log.Observe(2_516_666_667, 1.5166667, () => ("b", true, "loading"));
    Check(log.Markers.Count == 1, "a presented-frame gap was not marked");
    var marker = log.Markers[0];
    Check(Math.Abs(marker.StartSeconds - (1.5166667 - 1.5 + 1 / 60d)) < 1e-5
        && Math.Abs(marker.EndSeconds - 1.5166667) < 1e-4, "frozen span does not match the frame gap");
    Check(marker.Room == "b" && marker.RhythmSensitive && marker.Reason == "loading",
        "marker lost the room, the music policy or the reason");

    var ordinary = new RecordingClip("run.mkv", 0, 10, "", 0, false, false, "a", false);
    var rhythm = new RecordingClip("run.mkv", 10, 10, "", 0, false, true, "b", true);
    var clips = new[] { ordinary, rhythm };
    // A window entirely inside the rhythm room is dropped.
    var inside = new RecordingFreezeMarkers.Marker(12, 14, "b", "loading", true);
    Check(RecordingFreezeMarkers.ForExport([inside], clips).Count == 0,
        "a rhythm room's frozen span would still be cut");
    // A window spanning the boundary keeps only the ordinary-room side.
    var spanning = new RecordingFreezeMarkers.Marker(8, 12, "a", "stall", false);
    var windows = RecordingFreezeMarkers.ForExport([spanning], clips);
    Check(windows.Count == 1 && Math.Abs(windows[0].Start - 8) < 1e-9 && Math.Abs(windows[0].End - 10) < 1e-9,
        "a cut window crossing a rhythm room was not clipped to the ordinary side");
    // Markers recorded in a rhythm room stay out even if the clip is not flagged.
    Check(RecordingFreezeMarkers.ForExport([new RecordingFreezeMarkers.Marker(1, 2, "b", "loading", true)],
        [ordinary]).Count == 0, "a rhythm-room marker was exported after all");

    // Round-trip through the sidecar the finalizer reads.
    string directory = Path.Combine(root, "freeze-markers");
    Directory.CreateDirectory(directory);
    string recording = Path.Combine(directory, "run.mkv");
    log.Write(recording);
    var reread = RecordingFreezeMarkers.Read(recording);
    Check(reread is { Count: 1 } && reread[0] == marker, "freeze markers did not survive the sidecar");
    File.WriteAllText(RecordingFreezeMarkers.PathFor(recording), "{not json}\n");
    Check(RecordingFreezeMarkers.Read(recording) is null, "a corrupt sidecar was treated as authoritative");
    File.Delete(RecordingFreezeMarkers.PathFor(recording));
    Check(RecordingFreezeMarkers.Read(recording) is null, "a missing sidecar must fall back to the scan");
}
// Continuous music bridges a cut with a short parameter ramp; the live mix does not.
{
    string directory = Path.Combine(root, "music-seam");
    Directory.CreateDirectory(directory);
    string journal = Path.Combine(directory, "run.mkv.music.jsonl");
    string Sidecar(params (double Time, float Value)[] rows) {
        using var writer = new StreamWriter(journal);
        writer.WriteLine("{\"type\":\"header\",\"version\":1}");
        foreach (var (time, value) in rows)
            writer.WriteLine($"{{\"type\":\"event\",\"time_nanos\":{(long)(time * 1e9)},\"kind\":\"parameter\",\"track\":\"main\",\"event\":\"event:/music/game\",\"timeline_milliseconds\":{(int)(time * 1000)},\"paused\":false,\"playback_state\":\"PLAYING\",\"parameters\":{{\"fade\":{value}}}}}");
        writer.WriteLine("{\"type\":\"end\",\"complete\":true}");
        return journal;
    }
    // fade rises 0 -> 1 across the removed interval; the cut sees 1.0 at clip 2.
    Sidecar((0.0, 0f), (0.5, 0.5f), (4.0, 1f));
    var clips = new List<RecordingClip> {
        new RecordingClip("run.mkv", 0, 1, "", 0, false, false, "a", false),
        new RecordingClip("run.mkv", 4, 1, "", 0, false, false, "a", false)
    };
    var commands = MusicEventReplayRenderer.Plan(journal, clips, reconstruct: true);
    var fade = commands.Where(command => command.Parameter == "fade" && command.Bus == "music"
        && command.TimestampNanos >= 1_000_000_000).ToList();
    Check(fade.Count >= 3, "the cut snapped the music parameter instead of ramping it");
    Check(fade.Any(command => command.TimestampNanos > 1_000_000_000
            && command.TimestampNanos < 1_000_000_000 + (ulong)(MusicEventReplayRenderer.SeamRampSeconds * 0.8 * 1e9))
        && Math.Abs(fade.Max(command => command.Value ?? 0f) - 1f) < 1e-6,
        "the seam ramp did not reach the target value");
    // A clip shorter than the ramp window keeps its own duration as the ramp length,
    // so no command lands past the clip it belongs to.
    var shortClips = new List<RecordingClip> {
        new RecordingClip("run.mkv", 0, 1, "", 0, false, false, "a", false),
        new RecordingClip("run.mkv", 4, 0.04, "", 0, false, false, "a", false)
    };
    var shortCommands = MusicEventReplayRenderer.Plan(journal, shortClips, reconstruct: true);
    double shortEnd = 1.0 + 0.04;
    Check(shortCommands.All(command => command.TimestampNanos <= (ulong)(shortEnd * 1e9 + 1)),
        "a seam ramp overshot a short clip");
    // Live-mix clips keep the source value: no ramp.
    var live = new List<RecordingClip> {
        new RecordingClip("run.mkv", 0, 1, "", 0, false, true, "a", false),
        new RecordingClip("run.mkv", 4, 1, "", 0, false, true, "a", false)
    };
    var liveCommands = MusicEventReplayRenderer.Plan(journal, live, reconstruct: false);
    var liveSecond = liveCommands.Where(command => command.Operation == "start" && command.Bus == "music"
        && command.TimestampNanos >= 1_000_000_000).ToList();
    Check(liveSecond.Count == 1
        && Math.Abs(liveSecond[0].State!.Parameters["fade"] - 1f) < 1e-6,
        "the live mix must restart on the source value instead of ramping");
}
// A section parameter is set once and resyncs the position; never ramped.
{
    string directory = Path.Combine(root, "music-section");
    Directory.CreateDirectory(directory);
    string journal = Path.Combine(directory, "run.mkv.music.jsonl");
    void Sections(params (double Time, int Progress)[] rows) {
        using var writer = new StreamWriter(journal);
        writer.WriteLine("{\"type\":\"header\",\"version\":1}");
        foreach (var (time, progress) in rows)
            writer.WriteLine($"{{\"type\":\"event\",\"time_nanos\":{(long)(time * 1e9)},\"kind\":\"parameter\",\"track\":\"main\",\"event\":\"event:/music/game\",\"timeline_milliseconds\":{(int)(time * 1000) + 500},\"paused\":false,\"playback_state\":\"PLAYING\",\"parameters\":{{\"progress\":{progress}}}}}");
        writer.WriteLine("{\"type\":\"end\",\"complete\":true}");
    }
    Sections((0.0, 1), (0.5, 2));
    var inside = MusicEventReplayRenderer.Plan(journal,
        [new RecordingClip("run.mkv", 0, 1, "", 0, false, false, "a", false)], reconstruct: true);
    var insideProgress = inside.Where(command => command.Parameter == "progress" && command.Bus == "music").ToList();
    var insideSeek = inside.Where(command => command.Operation == "setTimelinePosition" && command.Bus == "music").ToList();
    Check(insideSeek.Count == 1 && Math.Abs((insideSeek[0].Value ?? 0f) - 1000f) < 1e-3,
        "an in-clip section change did not resync the captured position");
    Check(insideProgress.Count == 1 && Math.Abs((insideProgress[0].Value ?? 0f) - 2f) < 1e-6,
        "an in-clip section value was ramped instead of set once");
    // Across a removed interval: the next clip start resyncs and sets it once.
    Sections((0.0, 1), (4.0, 2));
    var across = MusicEventReplayRenderer.Plan(journal, [
        new RecordingClip("run.mkv", 0, 1, "", 0, false, false, "a", false),
        new RecordingClip("run.mkv", 4, 1, "", 0, false, false, "a", false)
    ], reconstruct: true);
    var acrossProgress = across.Where(command => command.Parameter == "progress" && command.Bus == "music"
        && command.TimestampNanos >= 1_000_000_000).ToList();
    var acrossSeek = across.Where(command => command.Operation == "setTimelinePosition" && command.Bus == "music"
        && command.TimestampNanos >= 1_000_000_000).ToList();
    Check(acrossSeek.Count == 1 && Math.Abs((acrossSeek[0].Value ?? 0f) - 4500f) < 1e-3,
        "a section change across a cut did not resync the captured position");
    Check(acrossProgress.Count == 1 && Math.Abs((acrossProgress[0].Value ?? 0f) - 2f) < 1e-6,
        "a section value across a cut was ramped instead of set once");
}
// Standalone music and snapshot tracks are replayed alongside main/alt.
{
    string directory = Path.Combine(root, "music-tracks");
    Directory.CreateDirectory(directory);
    string journal = Path.Combine(directory, "run.mkv.music.jsonl");
    using (var writer = new StreamWriter(journal)) {
        writer.WriteLine("{\"type\":\"header\",\"version\":1}");
        void Row(string track, string path, double time) =>
            writer.WriteLine($"{{\"type\":\"event\",\"time_nanos\":{(long)(time * 1e9)},\"kind\":\"start\",\"track\":\"{track}\",\"event\":\"{path}\",\"timeline_milliseconds\":0,\"paused\":false,\"playback_state\":\"PLAYING\",\"parameters\":{{}}}}");
        Row("main", "event:/music/lvl3/explore", 0.0);
        Row("music:42", "event:/music/cassette/03_resort", 0.2);
        Row("snapshot:7", "snapshot:/music_mains_mute", 0.2);
        writer.WriteLine("{\"type\":\"end\",\"complete\":true}");
    }
    var clips = new List<RecordingClip> { new("run.mkv", 0, 1, "", 0, false, false, "a", false) };
    var starts = MusicEventReplayRenderer.Plan(journal, clips, reconstruct: true)
        .Where(command => command.Operation == "start" && command.Bus == "music")
        .Select(command => command.EventPath).ToHashSet();
    Check(starts.Contains("event:/music/lvl3/explore"), "the main track was not replayed");
    Check(starts.Contains("event:/music/cassette/03_resort"), "the standalone cassette track was not replayed");
    Check(starts.Contains("snapshot:/music_mains_mute"), "the snapshot track was not replayed");
}
// A stopped instance releases its track id so a reused native pointer starts a new one.
{
    MusicTrackIds.Reset();
    ulong live = MusicTrackIds.For(0xABC, stop: false);
    Check(MusicTrackIds.For(0xABC, stop: false) == live, "a live instance changed track id");
    Check(MusicTrackIds.For(0xABC, stop: true) == live, "a stop used a different track id");
    Check(MusicTrackIds.For(0xABC, stop: false) != live, "a reused instance pointer shared the stopped track id");
}
// Non-completed level exits keep the finished source as a pending export instead of
// discarding it; the library lists it and exports it on demand.
string IsolatedRoot(string name) {
    string isolated = Path.Combine(root, name);
    if (Directory.Exists(isolated)) Directory.Delete(isolated, true);
    Directory.CreateDirectory(isolated);
    return isolated;
}
void WaitFinalizing() { for (int i = 0; i < 400 && AutoRecorder.IsFinalizing; i++) Thread.Sleep(10); }
string MakeSource(NativeRoomRecording recording) {
    Directory.CreateDirectory(Path.GetDirectoryName(recording.Path)!);
    File.WriteAllText(recording.Path, "mkv");
    File.WriteAllText(recording.Path + ".sfxevents", "{}");
    return Path.GetFullPath(recording.Path);
}
foreach (bool completed in new[] { false, true }) {
    string r = IsolatedRoot(completed ? "exit-complete" : "exit-pending");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(6);
    var source = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(source);
    if (completed) { l.Completed = true; Tick(l); }
    Everest.Events.Level.End(l, new Scene());
    if (completed) {
        Check(NativeRecordingFinalizer.Jobs.Count == 1, "completed chapter must export immediately");
        WaitFinalizing();
        Check(RecordingPending.List(r).Count == 0 && !File.Exists(sourcePath),
            "completed chapter left a pending source behind");
    } else {
        Check(NativeRecordingFinalizer.Jobs.Count == 0, "plain level exit must not export");
        Check(!AutoRecorder.IsRecording && source.Stopped, "level exit did not close the capture");
        var pending = RecordingPending.List(r);
        Check(pending.Count == 1 && pending[0].Source == sourcePath, "level exit did not keep a pending manifest");
        RecordingManifest manifest = pending[0].Manifest;
        Check(manifest.Sealed && manifest.Kind == "auto" && manifest.Output.EndsWith(".mp4")
            && manifest.Clips is { Length: 1 } && Math.Abs(manifest.Clips.Sum(c => c.DurationSeconds) - 6) < 0.01,
            "sealed manifest lost the timeline or output");
        var scan = RecordingLibrary.Scan();
        Check(scan.Count == 1 && scan[0].Pending && !scan[0].Recovered
            && scan[0].Kind == RecordingLibraryKind.Automatic && scan[0].Source == sourcePath
            && scan[0].Path == Path.GetFullPath(manifest.Output), "library did not list the pending row");
        Check(AutoRecorder.ExportPending(scan[0].Source, out string exportError),
            "pending export did not start: " + exportError);
        WaitFinalizing();
        var job = NativeRecordingFinalizer.Jobs.Single();
        Check(job.Output == manifest.Output && job.Clips.Count == 1, "pending export target/timeline");
        Check(RecordingPending.List(r).Count == 0 && !File.Exists(sourcePath)
            && !File.Exists(RecordingPending.ManifestPath(sourcePath)), "pending export did not clean its source");
        Check(RecordingLibrary.Scan().Count == 0, "exported recording lingered as a pending row");
    }
}
// Stop & save immediately exports; explicit discard leaves nothing pending.
foreach (bool save in new[] { false, true }) {
    string r = IsolatedRoot(save ? "manual-save" : "manual-discard");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(5);
    var source = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(source);
    AutoRecorder.StopManual(l, save); Tick(l);
    if (save) {
        Check(NativeRecordingFinalizer.Jobs.Count == 1, "manual stop & save must export immediately");
        WaitFinalizing();
        Check(!File.Exists(sourcePath) && RecordingPending.List(r).Count == 0,
            "manual save kept the source or manifest");
    } else {
        Check(NativeRecordingFinalizer.Jobs.Count == 0, "discard must not export");
        Check(RecordingPending.List(r).Count == 0 && !File.Exists(RecordingPending.ManifestPath(sourcePath)),
            "discard left a pending manifest behind");
    }
}
// A crash while recording leaves an unsealed manifest; the library offers it as a
// recovered pending row and exports the full checkpointed range.
{
    string r = IsolatedRoot("crash-recover");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    string folder = Path.Combine(r, ".working", "test_chapter|0");
    Directory.CreateDirectory(folder);
    string src = Path.Combine(folder, "full-20260101-000000-000-crash.mkv");
    File.WriteAllText(src, "mkv");
    RecordingPending.Register(src, new RecordingManifest {
        Kind = "full", Output = Path.Combine(r, "full", "test_chapter", "out.mp4"),
        CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    });
    RecordingPending.Checkpoint(src, 5);
    RecordingPending.Release(src);
    var pending = RecordingPending.List(r);
    Check(pending.Count == 1 && !pending[0].Manifest.Sealed && Math.Abs(pending[0].Manifest.Seconds - 5) < 0.001,
        "crash manifest did not keep the checkpointed position");
    var scan = RecordingLibrary.Scan();
    Check(scan.Count == 1 && scan[0].Pending && scan[0].Recovered, "crash row was not marked recovered");
    int before = NativeRecordingFinalizer.Jobs.Count;
    Check(AutoRecorder.ExportPending(src, out string crashError), "crash export did not start: " + crashError);
    WaitFinalizing();
    var job = NativeRecordingFinalizer.Jobs[before];
    Check(job.Clips.Count == 1 && Math.Abs(job.Clips[0].DurationSeconds - 5) < 0.001
        && job.Clips[0].BgmFollowsVideo && job.PreferVideoCopy, "crash export did not rebuild its full range");
    Check(!File.Exists(src) && RecordingPending.List(r).Count == 0, "crash export left the source behind");
}
// A successful pending export keeps the recording's original timestamp.
{
    string r = IsolatedRoot("pending-timestamp");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    string folder = Path.Combine(r, ".working", "test_chapter|0");
    Directory.CreateDirectory(folder);
    string src = Path.Combine(folder, "full-20250102-030405-678-timestamp.mkv");
    File.WriteAllText(src, "mkv");
    long created = new DateTimeOffset(2025, 1, 2, 3, 4, 5, 123, TimeSpan.Zero).ToUnixTimeMilliseconds();
    string output = Path.Combine(r, "full", "test_chapter", "timestamp.mp4");
    RecordingPending.Register(src, new RecordingManifest {
        Kind = "full", Output = output, CreatedAtUnixMs = created
    });
    RecordingPending.Seal(src, [new RecordingClip(src, 0, 3, "", 0, BgmFollowsVideo: true)], output,
        false, false, false, RecordingExportOptions.FromSettings());
    RecordingPending.Release(src);
    NativeRecordingFinalizer.CreateOutput = true;
    try {
        Check(AutoRecorder.ExportPending(src, out string timestampError),
            "timestamp export did not start: " + timestampError);
        WaitFinalizing();
        Check(File.Exists(output)
            && File.GetLastWriteTimeUtc(output) == DateTimeOffset.FromUnixTimeMilliseconds(created).UtcDateTime,
            "successful export lost its recorded timestamp");
        Check(!File.Exists(src), "timestamp export left its source behind");
    } finally {
        NativeRecordingFinalizer.CreateOutput = false;
    }
}
// A version-1 manifest from an older build still lists as a recovered pending row.
{
    string r = IsolatedRoot("legacy-recover");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    string folder = Path.Combine(r, ".working", "test_chapter|0");
    Directory.CreateDirectory(folder);
    string src = Path.Combine(folder, "full-20250102-030405-678-legacy.mkv");
    File.WriteAllText(src, "mkv");
    File.WriteAllText(RecordingPending.ManifestPath(src), "{\"Version\":1,\"Seconds\":7}");
    var pending = RecordingPending.List(r);
    long startedAt = new DateTimeOffset(2025, 1, 2, 3, 4, 5, 678, TimeSpan.Zero).ToUnixTimeMilliseconds();
    Check(pending.Count == 1 && pending[0].Manifest.Seconds == 7 && !pending[0].Manifest.Sealed
        && pending[0].Manifest.Unedited && pending[0].Manifest.CreatedAtUnixMs == startedAt
        && pending[0].Manifest.Output.EndsWith("recovered/full-20250102-030405-678-legacy.mp4"),
        "legacy manifest was not upgraded into a pending row");
    Check(RecordingLibrary.Scan().Count(entry => entry.Recovered) == 1, "legacy manifest not listed");
    Check(RecordingLibrary.DeletePending(src, out string deleteError),
        "legacy pending row could not be deleted: " + deleteError);
    Check(!File.Exists(src) && RecordingPending.List(r).Count == 0, "pending delete kept its files");
}
// Window close / quit finalizes the active source and keeps it pending; death replays are discarded.
{
    string r = IsolatedRoot("window-close");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter, replay: true);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(4);
    var full = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(full);
    Everest.Events.Celeste.Exiting();
    Check(!AutoRecorder.IsRecording && !AutoRecorder.IsDeathReplayRecording, "window close did not stop captures");
    var pending = RecordingPending.List(r);
    Check(pending.Count == 1 && pending[0].Source == sourcePath && pending[0].Manifest.Sealed,
        "window close did not keep the recording pending");
    Check(NativeRecordingFinalizer.Jobs.Count == 0, "window close must not export");
}
// An in-game crash closes the capture immediately and does not restart it in the same run.
{
    string r = IsolatedRoot("critical-error");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(3);
    var source = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(source);
    Everest.Events.CriticalError();
    Check(!AutoRecorder.IsRecording, "critical error did not close the capture");
    Check(RecordingPending.List(r).Count == 1 && RecordingPending.List(r)[0].Source == sourcePath,
        "critical error did not keep the recording pending");
    Advance(2); Tick(l);
    Check(!AutoRecorder.IsRecording, "crash overlay restarted capture in the same run");
}
// A same-scene teleport (run key change) finalizes the previous area's source instead of deleting it.
{
    string r = IsolatedRoot("teleport-pending");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(3);
    var source = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(source);
    l.Session.Area.SID = "other/chapter";
    Tick(l);
    var pending = RecordingPending.List(r);
    Check(pending.Count == 1 && pending[0].Source == sourcePath && pending[0].Manifest.Sealed,
        "teleport did not keep the finished source pending");
    Check(AutoRecorder.IsRecording && NativeRoomRecording.Started.Count == 2, "new area did not start a fresh recording");
}
// Pending operations only accept sources under the output root's .working directory.
{
    string r = IsolatedRoot("pending-confinement");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    string outside = Path.Combine(r, "outside.mkv");
    File.WriteAllText(outside, "mkv");
    RecordingPending.Register(outside, new RecordingManifest {
        Kind = "full", Output = Path.Combine(r, "full", "test_chapter", "outside.mp4"),
        CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    });
    RecordingPending.Checkpoint(outside, 4);
    RecordingPending.Release(outside);
    Check(!AutoRecorder.ExportPending(outside, out _), "export accepted a pending source outside .working");
    Check(!RecordingLibrary.DeletePending(outside, out _), "delete accepted a pending source outside .working");
    Check(File.Exists(outside), "rejected pending delete removed its source");
}
// A live export missing gameplay SFX keeps its source as a retryable pending row and
// removes the incomplete output instead of leaving a completed MP4 that prunes the source.
{
    string r = IsolatedRoot("missing-sfx");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(4);
    var source = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(source);
    NativeCaptureBridge.LastFinalizeMissingSfx = true;
    NativeRecordingFinalizer.CreateOutput = true;
    try {
        AutoRecorder.StopManual(l, true); Tick(l);
        WaitFinalizing();
        for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
        var pending = RecordingPending.List(r);
        Check(pending.Count == 1 && pending[0].Source == sourcePath && File.Exists(sourcePath),
            "missing-SFX export did not keep its source pending");
        string output = pending[0].Manifest.Output;
        Check(!File.Exists(output) && !File.Exists(output + ".timeline.json"),
            "missing-SFX export left its incomplete output behind");
        Check(RecordingLibrary.Scan().Count(entry => entry.Pending) == 1,
            "missing-SFX source was not listed as a pending row");
    } finally {
        NativeCaptureBridge.LastFinalizeMissingSfx = false;
        NativeRecordingFinalizer.CreateOutput = false;
    }
}
// Cleanup drops a stale pending source whose export already produced its MP4 and timeline,
// and an abandoned manifest that can never become an exportable pending row.
{
    string r = IsolatedRoot("stale-pending");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    string folder = Path.Combine(r, ".working", "test_chapter|0");
    Directory.CreateDirectory(folder);
    string src = Path.Combine(folder, "full-stale.mkv");
    File.WriteAllText(src, "mkv");
    string output = Path.Combine(r, "full", "test_chapter", "stale.mp4");
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    File.WriteAllText(output, "mp4");
    File.WriteAllText(output + ".timeline.json", "{}");
    RecordingPending.Register(src, new RecordingManifest {
        Kind = "full", Output = output, CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    });
    RecordingPending.Seal(src, [new RecordingClip(src, 0, 3, "", 0, BgmFollowsVideo: true)], output,
        false, false, false, RecordingExportOptions.FromSettings());
    RecordingPending.Release(src);
    string orphan = Path.Combine(folder, "full-zero.mkv");
    File.WriteAllText(orphan, "mkv");
    string orphanManifest = RecordingPending.ManifestPath(orphan);
    File.WriteAllText(orphanManifest, "{\"Version\":2,\"Seconds\":0}");
    File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddHours(-2));
    File.SetLastWriteTimeUtc(orphanManifest, DateTime.UtcNow.AddHours(-2));
    Check(RecordingLibrary.Scan().Count(entry => entry.Pending) == 0, "completed output listed a stale pending row");
    AutoRecorder.CleanupRecordings();
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    Check(!File.Exists(src) && !File.Exists(orphan) && RecordingPending.List(r).Count == 0,
        "cleanup kept a stale or unexportable pending source");
}
// A failed export keeps the source and its manifest, so the library can retry it.
{
    string r = IsolatedRoot("export-retry");
    var(l, p, b) = Begin(AutoRecordingMode.Chapter);
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    Tick(l); Advance(4);
    var source = NativeRoomRecording.Started[0];
    string sourcePath = MakeSource(source);
    Everest.Events.Level.End(l, new Scene());
    Check(RecordingLibrary.Scan().Count(entry => entry.Pending) == 1, "retry setup missing pending row");
    NativeRecordingFinalizer.FailNext = true;
    Check(AutoRecorder.ExportPending(sourcePath, out string failError), "failed export did not start: " + failError);
    WaitFinalizing();
    var afterFail = RecordingLibrary.Scan();
    Check(afterFail.Count == 1 && afterFail[0].Pending && !afterFail[0].Recovered && File.Exists(sourcePath),
        "failed export did not keep a retryable pending row");
    Check(AutoRecorder.ExportPending(sourcePath, out string retryError), "retry export did not start: " + retryError);
    WaitFinalizing();
    Check(RecordingPending.List(r).Count == 0 && !File.Exists(sourcePath), "retry export left the source behind");
}
// Un-exported sources have their own retention limit (default 10), separate from the
// finished-video counts; the oldest pending source is removed first.
{
    string r = IsolatedRoot("pending-retention");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r;
    MicroblocksQolUtilsModule.Settings.AutoRecordingRetentionCount = 0;
    MicroblocksQolUtilsModule.Settings.RecordingRetentionCount = 0;
    MicroblocksQolUtilsModule.Settings.DeathReplayRetentionCount = 0;
    MicroblocksQolUtilsModule.Settings.PendingRecordingRetentionCount = 1;
    void AddPending(int index, string kind, DateTime createdUtc, string target = "") {
        string dir = target.Length > 0 ? target : r;
        string src = Path.Combine(dir, ".working", "test_chapter|0", $"full-old-{index}.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        File.WriteAllText(src, "mkv");
        string output = Path.Combine(dir, "auto", "test_chapter", $"old-{index}.mp4");
        RecordingPending.Register(src, new RecordingManifest {
            Kind = kind, Output = output,
            CreatedAtUnixMs = new DateTimeOffset(createdUtc).ToUnixTimeMilliseconds()
        });
        RecordingPending.Seal(src, [new RecordingClip(src, 0, 3, "", 0, BgmFollowsVideo: true)], output,
            false, false, false, RecordingExportOptions.FromSettings());
        RecordingPending.Release(src);
    }
    AddPending(0, "auto", DateTime.UtcNow.AddMinutes(-10));
    AddPending(1, "auto", DateTime.UtcNow.AddMinutes(-5));
    AddPending(2, "full", DateTime.UtcNow.AddMinutes(-1));
    Check(RecordingPending.List(r).Count == 3, "retention setup lost a pending source");
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    AutoRecorder.CleanupRecordings();
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    var retained = RecordingPending.List(r);
    Check(retained.Count == 1 && retained[0].Source.EndsWith("full-old-2.mkv"),
        "pending retention did not delete the oldest sources");
    // 0 disables the pending limit even when the finished-video limits are off.
    MicroblocksQolUtilsModule.Settings.PendingRecordingRetentionCount = 0;
    AddPending(3, "auto", DateTime.UtcNow.AddMinutes(-20));
    AddPending(4, "auto", DateTime.UtcNow.AddMinutes(-15));
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    AutoRecorder.CleanupRecordings();
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    Check(RecordingPending.List(r).Count == 3, "a zero pending limit still deleted sources");
    // Default is 10 un-exported sources, independent of the finished-video counts.
    string r2 = IsolatedRoot("pending-default-limit");
    MicroblocksQolUtilsModule.Settings.RecordingDirectory = r2;
    MicroblocksQolUtilsModule.Settings.PendingRecordingRetentionCount = 10;
    for (int i = 0; i < 12; i++) AddPending(i, "full", DateTime.UtcNow.AddMinutes(-60 + i), r2);
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    AutoRecorder.CleanupRecordings();
    for (int i = 0; i < 400 && AutoRecorder.IsCleaning; i++) Thread.Sleep(10);
    var kept = RecordingPending.List(r2);
    Check(kept.Count == 10 && kept.All(entry => !entry.Source.EndsWith("full-old-0.mkv")
            && !entry.Source.EndsWith("full-old-1.mkv")),
        "the default pending limit did not keep the ten newest sources");
}
AutoRecorder.Unload();
Console.WriteLine($"Recorder regression checks passed: {checks}");
