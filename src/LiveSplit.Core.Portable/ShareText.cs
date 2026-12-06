// The placeholders of the Windows share dialog.
using System;
using LiveSplit.TimeFormatters;

namespace LiveSplit.Model;

public static class ShareText
{
    public const string FinishedDefault = "I got a $pb in $title.";
    public const string RunningDefault = "I'm $delta in $title.";

    private static bool Underway(LiveSplitState state) => state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused;

    public static string Default(RunSession session) => Underway(session.State) ? RunningDefault : FinishedDefault;

    /// <summary>
    /// Fills in the placeholders. Nothing about the run is changed: after an attempt that
    /// has not been reset yet, $pb is its final time if that beats the personal best.
    /// </summary>
    public static string Format(RunSession session, string text)
    {
        LiveSplitState state = session.State;
        IRun run = session.Run;
        TimingMethod method = state.CurrentTimingMethod;
        var timeFormatter = new RegularTimeFormatter(TimeAccuracy.Seconds);

        TimeSpan? best = run[^1].PersonalBestSplitTime[method];
        TimeSpan? final = run[^1].SplitTime[method];
        if (state.CurrentPhase == TimerPhase.Ended && final != null && (best == null || final < best))
        {
            best = final;
        }

        string splitName = "";
        string splitTime = "-";
        string delta = "-";
        if (Underway(state) && state.CurrentSplitIndex > 0)
        {
            ISegment last = run[state.CurrentSplitIndex - 1];
            splitName = last.Name ?? "";
            splitTime = timeFormatter.Format(last.SplitTime[method]);
            delta = new DeltaTimeFormatter().Format(last.SplitTime[method] - last.PersonalBestSplitTime[method]);
        }

        return text
            .Replace("$game", run.GameName ?? "")
            .Replace("$category", run.GetExtendedCategoryName())
            .Replace("$title", run.GetExtendedName())
            .Replace("$pb", timeFormatter.Format(best))
            .Replace("$splitname", splitName)
            .Replace("$splittime", splitTime)
            .Replace("$delta", delta);
    }
}
