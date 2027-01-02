namespace AIHub.Controls;

// A single deadline, also across sleep/tray intervals. Missing an interval never creates a backlog.
internal sealed class ReportReminder
{
    private TimeSpan _next;
    internal void Dismiss(TimeSpan now) => _next = now + TimeSpan.FromMinutes(10);
    internal TimeSpan Delay(TimeSpan now) => _next > now ? _next - now : TimeSpan.Zero;
    internal bool Due(TimeSpan now, bool decided, bool visible, bool windowOpen)
        => !decided && visible && !windowOpen && now >= _next;
}
