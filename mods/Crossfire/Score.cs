namespace EZGGCrossfire;

/// <summary>One attempt at a spot.</summary>
public sealed class Score
{
    private readonly List<int> _times = [];
    public int Kills { get; private set; }
    public int Headshots { get; private set; }
    public int Deaths { get; set; }

    /// <param name="ms">Time from the bot coming into view to the kill, or null if it was never seen.</param>
    public void Kill(bool headshot, int? ms)
    {
        Kills++;
        if (headshot) Headshots++;
        if (ms is { } t) _times.Add(t);
    }

    public void Restart() { _times.Clear(); Kills = Headshots = 0; }

    public int HeadshotPercent => Kills == 0 ? 0 : (int)Math.Round(100.0 * Headshots / Kills);
    public int? AverageMs => _times.Count == 0 ? null : (int)Math.Round(_times.Average());
}
