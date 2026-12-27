namespace ArcanumLib.Common;

/// <summary>A world can start at zero and the clock can rewind when the world changes.</summary>
internal struct WorldTimer
{
    private long? last;

    internal bool TryStart(long now, long intervalMs)
    {
        if (last is long previous && now >= previous && now - previous < intervalMs) return false;
        last = now;
        return true;
    }
}
