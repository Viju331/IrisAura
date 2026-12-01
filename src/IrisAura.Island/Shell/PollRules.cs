namespace IrisAura.Island.Shell;

/// <summary>
/// How often the Island looks at the cursor (battery, owner request 2026-12-01). Near the Island hover must feel instant
/// (30 Hz); far away 10 Hz; once the cursor has been still for <see cref="StillAfter"/>, or while Windows Energy saver
/// is on, 4 Hz. The first poll after the cursor moves switches back to the faster rate.
/// </summary>
public static class PollRules
{
    public static readonly TimeSpan Near = TimeSpan.FromMilliseconds(1000.0 / 30);
    public static readonly TimeSpan Far = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan StillAfter = TimeSpan.FromSeconds(2);

    public static TimeSpan Interval(bool near, TimeSpan stillFor, bool energySaver) =>
        near ? Near : stillFor >= StillAfter || energySaver ? Idle : Far;
}
