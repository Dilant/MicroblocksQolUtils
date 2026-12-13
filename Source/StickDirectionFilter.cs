using System;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Eight-way stick direction plus neutral; screen coordinates (right, down).</summary>
internal enum StickDirection {
    Neutral = 0,
    Right,
    DownRight,
    Down,
    DownLeft,
    Left,
    UpLeft,
    Up,
    UpRight
}

/// <summary>
/// Classifies an analog stick vector into a stable 8-way direction with magnitude and angle
/// hysteresis.
/// </summary>
internal sealed class StickDirectionFilter {
    private const float Diagonal = MathF.PI / 4f;

    /// <summary>Magnitude needed to leave neutral (0..1).</summary>
    public float EngageMagnitude { get; init; } = 0.5f;

    /// <summary>Magnitude below which a held direction is released (0..1).</summary>
    public float ReleaseMagnitude { get; init; } = 0.3f;

    /// <summary>Half-width of a held direction's sector, in degrees (above the 22.5° entry edge).</summary>
    public float HoldHalfAngle { get; init; } = 30f;

    /// <summary>Frames a turn must persist before it is accepted mid-gesture.</summary>
    public int ConfirmFrames { get; init; } = 2;

    /// <summary>Frames a first press persists when it is close to the previous direction.</summary>
    public int StartConfirmFrames { get; init; } = 4;

    /// <summary>Frames below the release magnitude before a held direction clears.</summary>
    public int NeutralFrames { get; init; } = 5;

    /// <summary>Frames below the release magnitude before a short push is committed.</summary>
    public int TapCommitFrames { get; init; } = 4;

    private StickDirection current;
    private StickDirection pending;
    private StickDirection lastDirection;
    private int pendingFrames;
    private int neutralFrames;

    public StickDirection Current => current;

    public void Reset() {
        current = StickDirection.Neutral;
        pending = StickDirection.Neutral;
        lastDirection = StickDirection.Neutral;
        pendingFrames = 0;
        neutralFrames = 0;
    }

    /// <summary>Feeds one frame of raw stick input and returns the classified direction.</summary>
    public StickDirection Update(float x, float y) {
        float magnitude = MathF.Sqrt(x * x + y * y);

        if (current == StickDirection.Neutral) {
            if (magnitude < ReleaseMagnitude) {
                // Deeper than the hold band: debounce the release before committing a tap.
                if (++neutralFrames < TapCommitFrames) return StickDirection.Neutral;
                StickDirection committed = pending;
                pending = StickDirection.Neutral;
                pendingFrames = 0;
                neutralFrames = 0;
                if (committed != StickDirection.Neutral) lastDirection = committed;
                return committed;
            }
            neutralFrames = 0;
            // Between release and engage: keep the pending direction without advancing it.
            if (magnitude < EngageMagnitude) return StickDirection.Neutral;
            StickDirection candidate = Quantize(MathF.Atan2(y, x));
            if (candidate == pending) pendingFrames++;
            else {
                pending = candidate;
                pendingFrames = 1;
            }
            if (pendingFrames >= StartFramesFor(candidate)) {
                current = candidate;
                lastDirection = candidate;
            }
            return current;
        }

        if (magnitude < ReleaseMagnitude) {
            return ClearOrHold();
        }

        neutralFrames = 0;
        float angle = MathF.Atan2(y, x);
        if (AngleDelta(angle, CenterAngle(current)) <= HoldHalfAngle * MathF.PI / 180f) {
            pending = current;
            pendingFrames = 0;
            return current;
        }

        // A diagonal target confirms at once; a cardinal target takes two frames.
        StickDirection next = Quantize(angle);
        if (next == pending) pendingFrames++;
        else {
            pending = next;
            pendingFrames = 1;
        }
        if (pendingFrames >= (IsDiagonal(next) ? 1 : ConfirmFrames)) {
            current = next;
            lastDirection = next;
        }
        return current;
    }

    private static bool IsDiagonal(StickDirection direction) =>
        direction is StickDirection.DownRight or StickDirection.DownLeft
            or StickDirection.UpLeft or StickDirection.UpRight;

    /// <summary>Start frames for a press that follows the previous direction.</summary>
    private int StartFramesFor(StickDirection candidate) {
        if (lastDirection == StickDirection.Neutral) return StartConfirmFrames;
        int from = (int)lastDirection - 1;
        int to = (int)candidate - 1;
        int distance = Math.Abs(from - to);
        distance = Math.Min(distance, 8 - distance);
        return distance switch {
            0 or 1 => StartConfirmFrames,
            2 => 2,
            _ => 0
        };
    }

    private StickDirection ClearOrHold() {
        pendingFrames = 0;
        pending = current;
        if (current == StickDirection.Neutral) return current;
        neutralFrames++;
        if (neutralFrames < NeutralFrames) return current;
        current = StickDirection.Neutral;
        pending = StickDirection.Neutral;
        neutralFrames = 0;
        return current;
    }

    private static StickDirection Quantize(float angle) {
        int sector = (int)MathF.Floor(angle / Diagonal + 0.5f);
        return sector switch {
            0 => StickDirection.Right,
            1 => StickDirection.DownRight,
            2 => StickDirection.Down,
            3 => StickDirection.DownLeft,
            -1 => StickDirection.UpRight,
            -2 => StickDirection.Up,
            -3 => StickDirection.UpLeft,
            _ => StickDirection.Left
        };
    }

    private static float CenterAngle(StickDirection direction) => direction switch {
        StickDirection.Right => 0f,
        StickDirection.DownRight => Diagonal,
        StickDirection.Down => 2f * Diagonal,
        StickDirection.DownLeft => 3f * Diagonal,
        StickDirection.Left => MathF.PI,
        StickDirection.UpLeft => -3f * Diagonal,
        StickDirection.Up => -2f * Diagonal,
        StickDirection.UpRight => -Diagonal,
        _ => 0f
    };

    private static float AngleDelta(float a, float b) =>
        MathF.Abs(MathF.IEEERemainder(a - b, MathF.PI * 2f));
}
