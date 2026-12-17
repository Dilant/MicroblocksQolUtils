using System.Reflection;
using Celeste.Mod.MicroblocksQolUtils;

internal static class AudioReplayTests {
    private static void Check(bool condition, string message) {
        if (!condition) throw new Exception(message);
    }
    private static void Ok(FMOD.RESULT result) => Check(result == FMOD.RESULT.OK, result.ToString());

    internal static void Run(FMOD.Studio.System studio, string output) {
        string journalPath = Path.Combine(output, "music-start.music.jsonl");
        using (var journal = new MusicJournal(journalPath)) {
            using var subscription = CaptureSource.Subscribe(music: journal.Accept);
            journal.Start(SdlFrameSource.ClockNanos());
            Ok(studio.getEvent("event:/music/lvl1/main", out var description));
            Ok(description.createInstance(out var song));
            // Match Audio.SetMusic: start is issued before the new instance is assigned.
            Ok(song.start());
            typeof(Celeste.Audio).GetField("currentMusicEvent", BindingFlags.Static | BindingFlags.NonPublic)!
                .SetValue(null, song);
            CaptureSource.Update();
            for (int i = 0; i < 40; i++) {
                Ok(studio.update()); Thread.Sleep(10); CaptureSource.Update();
            }
            subscription.Complete(); subscription.Completion.GetAwaiter().GetResult();
            Check(CaptureSource.MusicError is null, "Music capture failed: " + CaptureSource.MusicError);
            journal.Finish(true);
            Ok(song.stop(FMOD.Studio.STOP_MODE.IMMEDIATE)); Ok(song.release());
        }
        RecordingClip[] clips = [new("run.mkv", 0, 8, "", 0)];
        var commands = MusicEventReplayRenderer.Plan(journalPath, clips, true);
        Check(commands.Any(c => c.Operation == "start"), "A newly started song produced no replay start command");
        string sidecar = Path.Combine(output, "music-start.bgmchunks");
        Check(MusicEventReplayRenderer.RenderToSidecar(journalPath, sidecar, clips, true), "Music render failed");
        var samples = ReadSamples(sidecar);
        for (int second = 1; second < 7; second++) {
            double rms = Rms(samples, second, 1);
            Console.WriteLine($"BGM second {second}: RMS {rms:F6}");
            Check(rms > 0.0001, $"BGM second {second} is silent");
        }
        // Recorded STOPPED -> PLAYING races must not leave an entire take silent.
        string delayedPath = Path.Combine(output, "delayed.music.jsonl");
        using (var journal = new MusicJournal(delayedPath)) {
            journal.Start(0);
            journal.Accept(new(0, 1, "switch", "main", "event:/music/lvl1/main", 1, 0, false, "STOPPED", new Dictionary<string, float>()));
            journal.Accept(new(10_000_000, 2, "playback", "main", "event:/music/lvl1/main", 1, 0, false, "PLAYING", new Dictionary<string, float>()));
            journal.Finish(true);
        }
        Check(MusicEventReplayRenderer.Plan(delayedPath, clips, true).Count(c => c.Operation == "start") == 1,
            "Delayed playback was never started");
        using (var journal = new MusicJournal(delayedPath)) {
            journal.Start(0);
            journal.Accept(new(0, 1, "start", "main", "event:/music/lvl1/main", 1, 0, false, "STOPPED", new Dictionary<string, float>()));
            journal.Accept(new(10_000_000, 2, "stop-IMMEDIATE", "main", "event:/music/lvl1/main", 1, 0, false, "PLAYING", new Dictionary<string, float>()));
            journal.Accept(new(20_000_000, 3, "stop-IMMEDIATE", "main", "event:/music/lvl1/main", 1, 0, false, "PLAYING", new Dictionary<string, float>()));
            journal.Finish(true);
        }
        var delayedCommands = MusicEventReplayRenderer.Plan(delayedPath, clips, true);
        Check(delayedCommands.Count(c => c.Operation == "start") == 1 && delayedCommands.Count(c => c.Operation == "stop") == 1,
            "Asynchronous start/stop commands were lost or restarted stopped music");
        Ok(studio.getEvent("event:/music/lvl1/main", out var vanilla));
        Ok(vanilla.getID(out Guid vanillaId));
        var musicProgress = new List<double>();
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar(
            [new(0, 1, "guid://" + vanillaId, "start", Bus: "music")], sidecar, 3, musicProgress.Add),
            "GUID music render failed");
        Check(Rms(ReadSamples(sidecar), 1, 1) > 0.0001, "GUID music is silent");
        Check(musicProgress.Count > 1 && musicProgress[^1] == 1d
            && musicProgress.Zip(musicProgress.Skip(1)).All(pair => pair.First <= pair.Second),
            "offline audio render progress was not monotonic or never completed");
        Check(!AudioEventReplayRenderer.RenderCommandsToSidecar(
            [new(0, 1, "event:/missing/replay-regression", "start", Bus: "music")], sidecar, 1),
            "Missing music event was reported as success");
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar(
            [new(0, 1, "event:/new_content/music/missing-dup-test", "start", Bus: "sfx")], sidecar, 0.1),
            "SFX replay tried to play music from a legacy SFX journal");
        TestStreamPrime(studio, output);
        TestStreamSeams(studio, output);
        TestLongStream(studio, output);
        TestModBank(studio, output);
        TestSfx(studio, output);
    }

    private static void TestStreamPrime(FMOD.Studio.System studio, string output) {
        // Streamed music decodes on FMOD's wall-clock stream thread. Offline replay
        // runs far faster than real time and must not record its buffering gap.
        const string remix = "event:/music/remix/04_cliffside";
        Ok(studio.getEvent(remix, out var description));
        Ok(description.isStream(out bool stream)); Check(stream, "Test music is not streamed");
        string sidecar = Path.Combine(output, "stream-prime.bgmchunks");
        AudioInstanceState At(int timeline) => new(new Dictionary<string, float>(), 1, 1, false, timeline, null);
        // Studio schedules every new event a few mixer blocks ahead; that latency is
        // also present live. Only silence beyond a sample-loaded event's start is a gap.
        double Lead(string path, int timeline, double restartAt) {
            // IMMEDIATE stop, so the restart measures a stream opened mid-render.
            AudioCommand[] commands = [
                new(0, 1, path, "start", Bus: "music", State: At(timeline)),
                new((ulong)((restartAt - 0.5) * 1e9), 1, path, "stop", Bus: "music", Value: 1),
                new((ulong)(restartAt * 1e9), 2, path, "start", Bus: "music", State: At(timeline + 3000))];
            Check(AudioEventReplayRenderer.RenderCommandsToSidecar(commands, sidecar, restartAt + 3), "Stream render failed");
            float[] samples = ReadSamples(sidecar);
            return Math.Max(LeadingSilence(samples, 0), LeadingSilence(samples, restartAt));
        }
        double reference = Lead("event:/music/lvl1/main", 0, 3);
        Console.WriteLine($"Sample-loaded music start latency: {reference * 1000:F1}ms");
        foreach (int timeline in new[] { 40_000, 0 }) {
            for (int attempt = 0; attempt < 3; attempt++) {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double lead = Lead(remix, timeline, 3);
                Console.WriteLine($"Stream @{timeline}ms try {attempt}: worst start silence {lead * 1000:F1}ms, " +
                    $"render {clock.ElapsedMilliseconds}ms");
                Check(lead < reference + 0.03, $"Streamed BGM started with {lead:F3}s of silence");
            }
        }
    }

    private static void TestStreamSeams(FMOD.Studio.System studio, string output) {
        // A streamed loop restarts the streaming sound at every loop point, and a seek
        // drops its buffer. FMOD decodes the next data on its wall-clock stream thread,
        // so a render that runs flat out mixes those blocks as silence — and
        // getOpenState never reports starving there. The renderer pauses the virtual
        // timeline for a few milliseconds at those two boundaries instead.
        const string looping = "event:/music/lvl3/explore";
        Ok(studio.getEvent(looping, out var description));
        Ok(description.isStream(out bool stream)); Check(stream, "Test loop is not streamed");
        string sidecar = Path.Combine(output, "stream-seams.bgmchunks");
        // The event loops every ~9 s; 22 s crosses the loop point twice.
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar(
            [new(0, 1, looping, "start", Bus: "music")], sidecar, 22), "Loop seam render failed");
        double loopSilence = LongestSilence(ReadSamples(sidecar), 0.2, 21.9);
        Console.WriteLine($"Streamed loop longest silence after the opening: {loopSilence * 1000:F1}ms");
        Check(loopSilence < 0.02, $"Streamed loop mixed {loopSilence:F3}s of silence at its loop point");
        string seekSidecar = Path.Combine(output, "stream-seek.bgmchunks");
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar([
            new(0, 1, looping, "start", Bus: "music"),
            new(4_000_000_000UL, 1, looping, "setTimelinePosition", Bus: "music", Value: 6000)
        ], seekSidecar, 12), "Stream seek render failed");
        double seekSilence = LongestSilence(ReadSamples(seekSidecar), 0.2, 11.9);
        Console.WriteLine($"Streamed seek longest silence: {seekSilence * 1000:F1}ms");
        Check(seekSilence < 0.02, $"Streamed seek mixed {seekSilence:F3}s of silence");
        // A long streamed event (263 s) seeks like a fresh stream: right after
        // setTimelinePosition FMOD reports PLAYING again while the new data is still
        // being decoded, so a pause that does not pump the studio leaves a gap here.
        const string longEvent = "event:/music/remix/04_cliffside";
        Ok(studio.getEvent(longEvent, out var longDescription));
        Ok(longDescription.isStream(out bool longStream)); Check(longStream, "Test event is not streamed");
        string longSeekSidecar = Path.Combine(output, "stream-long-seek.bgmchunks");
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar([
            new(0, 1, longEvent, "start", Bus: "music"),
            new(5_000_000_000UL, 1, longEvent, "setTimelinePosition", Bus: "music", Value: 6000)
        ], longSeekSidecar, 9), "Stream long seek render failed");
        double longSeekSilence = LongestSilence(ReadSamples(longSeekSidecar), 0.2, 8.9);
        Console.WriteLine($"Long streamed seek longest silence: {longSeekSilence * 1000:F1}ms");
        Check(longSeekSilence < 0.02, $"Long streamed seek mixed {longSeekSilence:F3}s of silence");
        // A long stream keeps playing while another streamed voice seeks: the pause that
        // pumps the studio for the seek must not interrupt the stream that is still running.
        string concurrentSeekSidecar = Path.Combine(output, "stream-concurrent-seek.bgmchunks");
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar([
            new(0, 1, longEvent, "start", Bus: "music"),
            new(500_000_000UL, 2, looping, "start", Bus: "music"),
            new(5_000_000_000UL, 2, looping, "setTimelinePosition", Bus: "music", Value: 6000)
        ], concurrentSeekSidecar, 12), "Concurrent stream seek render failed");
        double concurrentSilence = LongestSilence(ReadSamples(concurrentSeekSidecar), 0.2, 11.9);
        Console.WriteLine($"Concurrent long stream + seek longest silence: {concurrentSilence * 1000:F1}ms");
        Check(concurrentSilence < 0.02,
            $"Seeking one stream silenced a playing long stream ({concurrentSilence:F3}s)");
        // A freshly started stream can report Ready for one probe and drop back to
        // SETPOSITION while FMOD is still opening it. A prime that ended on that probe
        // used to leave the opening second mixed as silence (the next pause only came
        // with the 1 s periodic prime); the voice has to be handed back for priming.
        const string waterfall = "event:/env/local/waterfall_small_main";
        Ok(studio.getEvent(waterfall, out var waterfallDescription));
        Ok(waterfallDescription.isStream(out bool waterfallStream));
        Check(waterfallStream, "Test opening sound is not streamed");
        string openingSidecar = Path.Combine(output, "stream-opening.bgmchunks");
        Check(AudioEventReplayRenderer.RenderCommandsToSidecar([
            new(0, 1, waterfall, "start", Bus: "sfx"),
            new(0, 2, waterfall, "start", Bus: "sfx")
        ], openingSidecar, 3), "Stream opening render failed");
        double openingSilence = LongestSilence(ReadSamples(openingSidecar), 0, 2.9);
        Console.WriteLine($"Fresh stream opening longest silence: {openingSilence * 1000:F1}ms");
        Check(openingSilence < 0.1,
            $"A fresh stream opened with {openingSilence:F3}s of digital silence");
    }

    private static void TestLongStream(FMOD.Studio.System studio, string output) {
        // A 23 s streamed sound whose event timeline loops every ~2 s without restarting
        // the sound: the render must keep giving the stream thread wall time.
        const string waterfall = "event:/env/local/waterfall_small_main";
        Ok(studio.getEvent(waterfall, out var description));
        Ok(description.isStream(out bool stream)); Check(stream, "Test long stream is not streamed");
        string journalPath = Path.Combine(output, "long-stream.sfxevents");
        using (var journal = new AudioEventJournal(journalPath)) {
            journal.Start(0);
            journal.Accept(new(0, 1, waterfall, "start", Bus: "sfx"));
            journal.Finish(true);
        }
        string sidecar = Path.Combine(output, "long-stream.sfxchunks");
        RecordingClip[] clip = [new("run.mkv", 0, 9, "", 0)];
        Check(AudioEventReplayRenderer.RenderToSidecar(journalPath, sidecar, clip), "Long stream render failed");
        double silence = LongestSilence(ReadSamples(sidecar), 0.2, 8.9);
        Console.WriteLine($"Long streamed sound longest silence: {silence * 1000:F1}ms");
        Check(silence < 0.02, $"Long streamed sound mixed {silence:F3}s of silence");
    }

    /// <summary>Longest run of digital silence inside [from, to), in seconds.</summary>
    private static double LongestSilence(float[] samples, double from, double to) {
        int start = (int)(from * 48000) * 2, end = Math.Min(samples.Length, (int)(to * 48000) * 2);
        long run = 0, longest = 0;
        for (int i = start; i < end; i += 2) {
            if (Math.Abs(samples[i]) < 1e-7f) { run++; longest = Math.Max(longest, run); }
            else run = 0;
        }
        return longest / 48000d;
    }

    private static double LeadingSilence(float[] samples, double from) {
        for (int i = (int)(from * 48000) * 2; i < samples.Length; i++)
            if (Math.Abs(samples[i]) > 1e-4f) return i / 96000d - from;
        return samples.Length / 96000d - from;
    }

    private static void TestSfx(FMOD.Studio.System studio, string output) {
        const string oneShot = "event:/char/madeline/death";
        const string loop = "event:/char/madeline/dreamblock_travel";
        Ok(studio.getEvent(oneShot, out var shotDescription));
        Ok(shotDescription.isOneshot(out bool isShot)); Check(isShot, "Test sound isn't a one-shot");
        Ok(studio.getEvent(loop, out var loopDescription));
        Ok(loopDescription.isOneshot(out bool isLoopShot)); Check(!isLoopShot, "Test loop isn't looping");
        float[] Render(string name, AudioCommand[] commands, RecordingClip[] clips) {
            string journalPath = Path.Combine(output, name + ".sfxevents");
            using (var journal = new AudioEventJournal(journalPath)) {
                journal.Start(0);
                foreach (var command in commands) journal.Accept(command);
                journal.Finish(true);
            }
            string sidecar = Path.Combine(output, name + ".sfxchunks");
            Check(AudioEventReplayRenderer.RenderToSidecar(journalPath, sidecar, clips), name + " failed");
            // Verify the source-clock contract consumed by the native muxer, not
            // just the concatenated PCM: no gap or overlap may straddle a cut.
            using (var reader = new BinaryReader(File.OpenRead(sidecar))) {
                reader.ReadBytes(8);
                long outputFrame = 0, clipOutputStart = 0;
                double endSeconds = clips[0].DurationSeconds;
                int clipIndex = 0;
                while (reader.BaseStream.Position < reader.BaseStream.Length) {
                    long frame = (long)Math.Round(reader.ReadUInt64() * 48000d / 1_000_000_000d);
                    reader.ReadInt32(); reader.ReadUInt16(); reader.ReadUInt16();
                    uint frames = reader.ReadUInt32(), count = reader.ReadUInt32();
                    while (outputFrame >= (long)Math.Round(endSeconds * 48000)) {
                        clipOutputStart = (long)Math.Round(endSeconds * 48000);
                        endSeconds += clips[++clipIndex].DurationSeconds;
                    }
                    Check(frame == (long)Math.Round(clips[clipIndex].StartSeconds * 48000) + outputFrame - clipOutputStart,
                        name + " has incorrect source-clock sample placement");
                    Check(outputFrame + frames <= (long)Math.Round(endSeconds * 48000), name + " chunk crosses a source cut");
                    outputFrame += frames;
                    reader.BaseStream.Seek(count * 4, SeekOrigin.Current);
                }
            }
            float[] samples = ReadSamples(sidecar);
            Check(samples.Length == (int)Math.Round(clips.Sum(c => c.DurationSeconds) * 48000) * 2,
                name + " lost samples at a partial DSP block boundary");
            return samples;
        }
        RecordingClip[] uncut = [new("run.mkv", 0, 4, "", 0)];
        RecordingClip[] edited = [new("run.mkv", 0, 0.137, "", 0), new("run.mkv", 20, 3.863, "", 0)];
        AudioCommand start = new(0, 1, oneShot, "start", Bus: "sfx");
        float[] natural = Render("sfx-natural", [start], uncut);
        float[] stopped = Render("sfx-stop", [start, new(50_000_000, 1, oneShot, "stop", Value: 1)], uncut);
        float[] cut = Render("sfx-cut", [start, new(50_000_000, 1, oneShot, "release"),
            new(1_000_000_000, 2, "event:/discarded/must-not-load", "start")], edited);
        double tail = Rms(natural, .2, .5);
        Console.WriteLine($"One-shot tails: natural={tail:F6}, stopped={Rms(stopped, .2, .5):F6}, cut={Rms(cut, .2, .5):F6}");
        Check(tail > .0001 && Rms(stopped, .2, .5) > tail * .8 && Rms(cut, .2, .5) > tail * .8,
            "One-shot tail was cut by stop/release or a video edit");
        AudioCommand loopStart = new(0, 1, loop, "start", Bus: "sfx");
        float[] loopNatural = Render("loop-natural", [loopStart], uncut);
        float[] loopCut = Render("loop-cut", [loopStart], edited);
        float[] loopStopped = Render("loop-stop", [loopStart, new(137_000_000, 1, loop, "stop", Value: 1)], uncut);
        Check(Rms(loopNatural, 2, 1) > .0001, "Test loop isn't audible");
        Check(Rms(loopCut, 2, 1) < .00001 && Rms(loopStopped, 2, 1) < .00001, "Loop leaked after a cut/stop");
        RecordingClip[] split = [new("run.mkv", 0, .137, "", 0), new("run.mkv", .137, 3.863, "", 0)];
        float[] loopSplit = Render("loop-metadata", [loopStart], split);
        Check(Rms(loopSplit, 2, 1) > .0001, "Metadata-only split cut a continuous loop");
        var plan = AudioEventReplayRenderer.PlanSfxCommands(new(0, [start,
            new(137_000_000, 2, oneShot, "start"), new(20_000_000_000, 1, oneShot, "start")]), edited);
        Check(plan.Count(c => c.Operation == "start") == 2 && plan.Count(c => c.Operation == "cut") == 1,
            "Discarded boundary start leaked into SFX plan");
        Check(plan.Where(c => c.Operation == "start").Select(c => c.InstanceId).Distinct().Count() == 2,
            "A reused source instance controls the previous branch's tail");
        // The player's dash is the loudest, most-reported gameplay event. A captured
        // journal entry for it must survive the clip-planned render at full level, and
        // the renderer must report a non-silent peak for the diagnostics log.
        const string dash = "event:/char/madeline/dash_red_left";
        RecordingClip[] dashClip = [new("run.mkv", 20, 1.5, "", 0)];
        float[] dashSamples = Render("sfx-dash", [new(20_000_000_000, 7, dash, "start", Bus: "sfx")], dashClip);
        double dashRms = Rms(dashSamples, 0, 1);
        Console.WriteLine($"Dash SFX RMS: {dashRms:F6}");
        Check(dashRms > .002, $"Dash SFX rendered silent (RMS {dashRms:F6})");
        TestManagedPlayCapture();
        Console.WriteLine("PASS one-shot completion, loop stops, discarded events, metadata splits and exact sample counts");
    }

    // FMOD's EventInstance.start is a tiny wrapper the JIT can inline into Celeste.Audio.Play,
    /// which makes a detour on it miss positional gameplay SFX entirely. Celeste's own audio
    /// entry points are NoInlining, so they must capture the command exactly once.
    private static void TestManagedPlayCapture() {
        (string Name, Action Play)[] calls = [
            ("positional", () => Celeste.Audio.Play("event:/char/madeline/dash_red_left",
                new Microsoft.Xna.Framework.Vector2(-60, 8), null, 0f, "raining", 0f)),
            ("plain", () => Celeste.Audio.Play("event:/char/madeline/jump")),
            ("loop", () => Celeste.Audio.Loop("event:/char/madeline/wallslide", new Microsoft.Xna.Framework.Vector2(10, 4)))
        ];
        foreach (var (name, play) in calls) {
            string journalPath = Path.Combine(Path.GetTempPath(), $"mqol-managed-{name}-{Guid.NewGuid():N}.sfxevents");
            AudioEventCapture.Suppress = false;
            using (var journal = new AudioEventJournal(journalPath)) {
                journal.Start(SdlFrameSource.ClockNanos());
                play();
            }
            List<string> lines = [.. File.ReadAllLines(journalPath)];
            File.Delete(journalPath);
            int starts = lines.Count(line => line.Contains("\"Operation\":\"start\""));
            Check(starts == 1, $"Audio.Play/Loop ({name}) journalled {starts} start commands instead of 1");
        }
    }

    private sealed class BankAsset(byte[] data) : Celeste.Mod.ModAsset(null!) {
        protected override void Open(out Stream stream, out bool async) {
            stream = new MemoryStream(data, false); async = false;
        }
    }

    private static void TestModBank(FMOD.Studio.System studio, string output) {
        string? zipPath = Environment.GetEnvironmentVariable("MQOL_TEST_MOD_BANK_ZIP");
        if (zipPath is null) { Console.WriteLine("SKIP optional custom-bank replay (MQOL_TEST_MOD_BANK_ZIP)"); return; }
        using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var entry = zip.Entries.First(e => e.FullName.EndsWith(".bank", StringComparison.OrdinalIgnoreCase));
        using var input = entry.Open(); using var bytes = new MemoryStream(); input.CopyTo(bytes);
        byte[] data = bytes.ToArray();
        Ok(studio.loadBankMemory(data, FMOD.Studio.LOAD_BANK_FLAGS.NORMAL, out var bank));
        var asset = new BankAsset(data) { PathVirtual = entry.FullName };
        Celeste.Audio.Banks.ModCache.Add(asset, bank);
        try {
            Ok(bank.getEventList(out var events));
            Check(events.Length > 0, "Test mod bank has no events");
            Ok(events[0].getID(out Guid id));
            // Simulate Everest's .guids alias without shipping someone else's bank.
            var aliases = (Dictionary<Guid, string>)typeof(Celeste.Audio)
                .GetField("cachedPaths", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
            string alias = "event:/music/mqol-custom-bank-test";
            bool hadAlias = aliases.TryGetValue(id, out string? oldAlias);
            aliases[id] = alias;
            try {
                string sidecar = Path.Combine(output, "custom.bgmchunks");
                Check(AudioEventReplayRenderer.RenderCommandsToSidecar(
                    [new(0, 1, alias, "start", Bus: "music")], sidecar, 8), "Custom bank alias render failed");
                double rms = Rms(ReadSamples(sidecar), 0, 8);
                Console.WriteLine($"Custom bank BGM RMS: {rms:F6}");
                Check(rms > 0.0001, "Custom bank music is silent");
            } finally {
                if (hadAlias) aliases[id] = oldAlias!; else aliases.Remove(id);
            }
        } finally { Celeste.Audio.Banks.ModCache.Remove(asset); Ok(bank.unload()); }
    }

    internal static float[] ReadSamples(string path) {
        using var reader = new BinaryReader(File.OpenRead(path));
        Check(System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) == "MQOLAUD1", "bad sidecar header");
        List<float> samples = [];
        while (reader.BaseStream.Position < reader.BaseStream.Length) {
            _ = reader.ReadUInt64();
            Check(reader.ReadInt32() == 48000 && reader.ReadUInt16() == 2, "unexpected audio format");
            _ = reader.ReadUInt16(); _ = reader.ReadUInt32();
            uint count = reader.ReadUInt32();
            for (int i = 0; i < count; i++) samples.Add(reader.ReadSingle());
        }
        return samples.ToArray();
    }
    internal static double Rms(float[] samples, double start, double duration) {
        var values = samples.Skip((int)(start * 96000)).Take((int)(duration * 96000)).ToArray();
        return values.Length == 0 ? 0 : Math.Sqrt(values.Average(v => (double)v * v));
    }
}
