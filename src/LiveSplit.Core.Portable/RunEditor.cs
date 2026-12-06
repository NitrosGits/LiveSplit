// The editing rules of the Windows splits editor (RunEditorDialog), without its window.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using LiveSplit.Model.Comparisons;
using LiveSplit.TimeFormatters;

namespace LiveSplit.Model;

/// <summary>
/// Edits a copy of a run, so that the changes can still be thrown away.
/// </summary>
public class RunEditor
{
    private readonly ITimeFormatter formatter = new ShortTimeFormatterMilliseconds();
    private Time previousPersonalBest;

    public IRun Run { get; }
    public TimingMethod Method { get; set; }

    /// <summary>
    /// Whether anything has been edited.
    /// </summary>
    public bool Changed { get; private set; }

    public RunEditor(IRun original, TimingMethod method)
    {
        var copy = (Run)((Run)original).Clone();
        // The clone shares the generators, which would keep writing into the original.
        copy.ComparisonGenerators = [.. new StandardComparisonGeneratorsFactory().Create(copy)];
        copy.FixSplits();
        Run = copy;
        Method = method;
        previousPersonalBest = copy[^1].PersonalBestSplitTime;
    }

    public string GameName
    {
        get => Run.GameName;
        set
        {
            if (Run.GameName != value)
            {
                Run.GameName = value;
                Run.Metadata.RunID = null;
                Modified();
            }
        }
    }

    public string CategoryName
    {
        get => Run.CategoryName;
        set
        {
            if (Run.CategoryName != value)
            {
                Run.CategoryName = value;
                Run.Metadata.RunID = null;
                Modified();
            }
        }
    }

    public string Offset => formatter.Format(Run.Offset);

    public bool TrySetOffset(string text)
    {
        if (Regex.IsMatch(text, "[^0-9:.\\-−]") || !TryParse(text, out TimeSpan? offset) || offset == null)
        {
            return false;
        }

        Run.Offset = offset.Value;
        Modified();
        return true;
    }

    public bool TrySetAttemptCount(string text)
    {
        if (!int.TryParse(text, out int count))
        {
            return false;
        }

        Run.AttemptCount = Math.Max(0, count);
        Modified();
        return true;
    }

    public void SetName(int index, string name)
    {
        if (Run[index].Name != name)
        {
            Run[index].Name = name;
            Modified();
        }
    }

    public void SetGameIcon(Image icon)
    {
        Run.GameIcon = icon;
        Modified();
    }

    public void SetIcon(int index, Image icon)
    {
        Run[index].Icon = icon;
        Modified();
    }

    public string SplitTime(int index) => Format(Run[index].PersonalBestSplitTime[Method]);

    public string BestSegment(int index) => Format(Run[index].BestSegmentTime[Method]);

    public string SegmentTime(int index) => Format(SegmentTimes()[index]);

    /// <summary>
    /// Sets a personal best split time. A blank text removes it.
    /// </summary>
    /// <returns>Whether the text was a time.</returns>
    public bool TrySetSplitTime(int index, string text)
    {
        if (!TryParse(text, out TimeSpan? value))
        {
            return false;
        }

        Time time = Run[index].PersonalBestSplitTime;
        time[Method] = value;
        Run[index].PersonalBestSplitTime = time;
        TimesModified();
        return true;
    }

    /// <summary>
    /// Sets how long a segment took in the personal best, which moves the later splits.
    /// </summary>
    public bool TrySetSegmentTime(int index, string text)
    {
        if (!TryParse(text, out TimeSpan? value))
        {
            return false;
        }

        List<TimeSpan?> segments = SegmentTimes();
        segments[index] = value;
        TimeSpan previous = TimeSpan.Zero;
        for (int i = 0; i < Run.Count; i++)
        {
            Time time = Run[i].PersonalBestSplitTime;
            time[Method] = previous + segments[i];
            Run[i].PersonalBestSplitTime = time;
            previous = time[Method] ?? previous;
        }

        TimesModified();
        return true;
    }

    public bool TrySetBestSegment(int index, string text)
    {
        if (!TryParse(text, out TimeSpan? value))
        {
            return false;
        }

        Time time = Run[index].BestSegmentTime;
        time[Method] = value;
        Run[index].BestSegmentTime = time;
        TimesModified();
        return true;
    }

    /// <summary>
    /// Adds an empty segment before the one now at this position, or at the end.
    /// </summary>
    public void Insert(int position)
    {
        var segment = new Segment("");
        if (position < Run.Count)
        {
            Run.ImportBestSegment(position);
        }

        for (int x = Run.GetMinSegmentHistoryIndex(); x <= MaxAttemptIndex(); x++)
        {
            segment.SegmentHistory.Add(x, default);
        }

        Run.Insert(position, segment);
        Restructured();
    }

    /// <returns>False for the only segment, which has to stay.</returns>
    public bool Remove(int index)
    {
        if (Run.Count <= 1)
        {
            return false;
        }

        FixAfterDeletion(index, TimingMethod.RealTime);
        FixAfterDeletion(index, TimingMethod.GameTime);
        Run.RemoveAt(index);
        Restructured();
        return true;
    }

    /// <summary>
    /// Swaps a segment with the one after it.
    /// </summary>
    public void SwapWithNext(int index)
    {
        ISegment first = Run[index];
        ISegment second = Run[index + 1];

        for (int attempt = Run.GetMinSegmentHistoryIndex(); attempt <= MaxAttemptIndex(); attempt++)
        {
            // Histories in which only one of the two has a time no longer mean anything.
            if (first.SegmentHistory.TryGetValue(attempt, out Time firstTime)
                && second.SegmentHistory.TryGetValue(attempt, out Time secondTime)
                && (firstTime.RealTime.HasValue != secondTime.RealTime.HasValue
                    || firstTime.GameTime.HasValue != secondTime.GameTime.HasValue))
            {
                first.SegmentHistory.Remove(attempt);
                second.SegmentHistory.Remove(attempt);
            }
        }

        foreach (string comparison in Run.CustomComparisons)
        {
            Time previous = index > 0 ? Run[index - 1].Comparisons[comparison] : new Time(TimeSpan.Zero, TimeSpan.Zero);
            Time firstSegment = first.Comparisons[comparison] - previous;
            Time secondSegment = second.Comparisons[comparison] - first.Comparisons[comparison];
            second.Comparisons[comparison] = new Time(previous + secondSegment);
            first.Comparisons[comparison] = new Time(second.Comparisons[comparison] + firstSegment);
        }

        Run.RemoveAt(index + 1);
        Run.Insert(index, second);
        Restructured();
    }

    private void FixAfterDeletion(int index, TimingMethod method)
    {
        if (index + 1 >= Run.Count)
        {
            return;
        }

        for (int attempt = Run.GetMinSegmentHistoryIndex(); attempt <= MaxAttemptIndex(); attempt++)
        {
            int next = index + 1;
            // An attempt missing from the removed segment is dropped from the following one too.
            if (!Run[index].SegmentHistory.TryGetValue(attempt, out Time removed))
            {
                Run[next].SegmentHistory.Remove(attempt);
                continue;
            }

            // Otherwise its time is added to the next time there is.
            while (removed[method] != null && next < Run.Count)
            {
                if (Run[next].SegmentHistory.TryGetValue(attempt, out Time time) && time[method] != null)
                {
                    time[method] = removed[method] + time[method];
                    Run[next].SegmentHistory[attempt] = time;
                    break;
                }

                next++;
            }
        }

        // The new best segment is the sum of both, or anything faster in the history.
        TimeSpan? best = Run[index].BestSegmentTime[method] + Run[index + 1].BestSegmentTime[method];
        foreach (KeyValuePair<int, Time> history in Run[index + 1].SegmentHistory)
        {
            if (history.Value[method] < best)
            {
                best = history.Value[method];
            }
        }

        Time combined = Run[index + 1].BestSegmentTime;
        combined[method] = best;
        Run[index + 1].BestSegmentTime = combined;
    }

    private List<TimeSpan?> SegmentTimes()
    {
        var times = new List<TimeSpan?>();
        TimeSpan previous = TimeSpan.Zero;
        foreach (ISegment segment in Run)
        {
            TimeSpan? split = segment.PersonalBestSplitTime[Method];
            times.Add(split - previous);
            previous = split ?? previous;
        }

        return times;
    }

    private int MaxAttemptIndex() => Run.AttemptHistory.Select(x => x.Index).DefaultIfEmpty(0).Max();

    private string Format(TimeSpan? time) => time == null ? "" : formatter.Format(time);

    private static bool TryParse(string text, out TimeSpan? time)
    {
        try
        {
            time = string.IsNullOrWhiteSpace(text) ? null : TimeSpanParser.Parse(text.Trim());
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            time = null;
            return false;
        }
    }

    private void Restructured()
    {
        Run.FixSplits();
        Modified();
    }

    private void TimesModified()
    {
        Run.FixSplits();
        Time final = Run[^1].PersonalBestSplitTime;
        if (final.RealTime != previousPersonalBest.RealTime || final.GameTime != previousPersonalBest.GameTime)
        {
            // It is no longer the run that was submitted to speedrun.com.
            Run.Metadata.RunID = null;
            previousPersonalBest = final;
        }

        Modified();
    }

    private void Modified()
    {
        Changed = true;
        Run.HasChanged = true;
    }
}
