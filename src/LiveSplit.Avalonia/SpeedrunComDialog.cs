using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LiveSplit.Model;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// Submits the personal best to speedrun.com. The game and category are found by their names, the rest is asked here,
/// as the port does not read the speedrun.com details of splits. Nothing is sent before Submit is pressed.
/// </summary>
internal sealed class SpeedrunComDialog : Window
{
    // Held for as long as the program runs, and never written to disk.
    private static string apiKey;

    private readonly RunSession session;
    private readonly SpeedrunComSubmission submission = new();
    private readonly TextBox key = new() { PasswordChar = '•', Watermark = "API key" };
    private readonly TextBlock info = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel form = new() { Spacing = 8, IsVisible = false };
    private readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button send = new() { Content = T("Submit"), IsEnabled = false };
    private SrcGame game;

    private ComboBox platform, region;
    private CheckBox emulated;
    private TextBox video, comment, date, withoutLoads, gameTime;
    private readonly Dictionary<SrcVariable, Control> variables = [];

    public SpeedrunComDialog(RunSession session)
    {
        this.session = session;
        Title = T("Submit to Speedrun.com");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        key.Text = apiKey;

        send.Click += async (s, e) =>
        {
            send.IsEnabled = false;
            try
            {
                result.Text = await Submit();
            }
            catch (SpeedrunComException ex)
            {
                if (ex.NotSignedIn)
                {
                    apiKey = null;
                }

                result.Text = F("Speedrun.com said: {0}", ex.Message);
            }
            catch (Exception ex)
            {
                Options.Log.Error(ex);
                result.Text = F("The run could not be submitted. {0}", ex.Message);
            }
            finally
            {
                send.IsEnabled = game != null;
            }
        };
        var close = new Button { Content = T("Close"), IsCancel = true };
        close.Click += (s, e) => Close();
        var keyPage = new Button { Content = T("Get an API key") };
        keyPage.Click += async (s, e) => await Launcher.LaunchUriAsync(new Uri("https://www.speedrun.com/settings/api"));

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                info,
                form,
                new TextBlock { Text = T("Your Speedrun.com API key, which is used once and not kept after LiveSplit is closed:"), TextWrapping = TextWrapping.Wrap },
                key,
                result,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { keyPage, send, close } },
            },
        };
        Opened += async (s, e) => await Load();
    }

    private Time PersonalBest => session.Run[^1].PersonalBestSplitTime;

    private static Control Row(string label, Control input)
    {
        var row = new StackPanel { Spacing = 2 };
        row.Children.Add(new TextBlock { Text = label });
        row.Children.Add(input);
        return row;
    }

    private async Task Load()
    {
        IRun run = session.Run;
        if (string.IsNullOrEmpty(run.GameName) || string.IsNullOrEmpty(run.CategoryName))
        {
            info.Text = T("The splits need a game and a category, which Edit Splits can set.");
            return;
        }

        if (PersonalBest.RealTime == null)
        {
            info.Text = T("There is no personal best with a Real Time to submit.");
            return;
        }

        info.Text = T("Looking the game up on Speedrun.com...");
        try
        {
            game = await submission.Find(run.GameName, run.CategoryName);
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
            info.Text = F("Speedrun.com could not be reached. {0}", ex.Message);
            return;
        }

        if (game == null)
        {
            info.Text = T("The game could not be found on speedrun.com.");
            return;
        }

        if (game.Category == null)
        {
            info.Text = T("The category could not be found on speedrun.com.");
            game = null;
            return;
        }

        if (game.ForSeveralPlayers)
        {
            info.Text = T("Submitting runs for more than the currently authenticated user is not implemented yet.");
            game = null;
            return;
        }

        Time best = PersonalBest;
        info.Text = F("{0} - {1}: {2}", game.Name, game.Category.Name,
            new TimeFormatters.RegularTimeFormatter(TimeFormatters.TimeAccuracy.Hundredths).Format(best.RealTime));
        platform = new ComboBox { ItemsSource = game.Platforms.Select(x => x.Name).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        string remembered = run.Metadata.PlatformName;
        platform.SelectedIndex = Math.Max(0, game.Platforms.ToList().FindIndex(x => x.Name == remembered));
        form.Children.Add(Row(T("Platform"), platform));
        if (game.Regions.Count > 0)
        {
            region = new ComboBox { ItemsSource = new[] { "-" }.Concat(game.Regions.Select(x => x.Name)).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            form.Children.Add(Row(T("Region"), region));
        }

        if (game.EmulatorsAllowed)
        {
            emulated = new CheckBox { Content = T("Played on an emulator"), IsChecked = run.Metadata.UsesEmulator };
            form.Children.Add(emulated);
        }

        foreach (SrcVariable variable in game.Variables)
        {
            Control input = variable.UserDefined
                ? new TextBox()
                : new ComboBox { ItemsSource = variable.Values.Select(x => x.Name).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
            if (input is ComboBox choice && run.Metadata.VariableValueNames.TryGetValue(variable.Name, out string name))
            {
                choice.SelectedIndex = variable.Values.ToList().FindIndex(x => x.Name == name);
            }

            variables[variable] = input;
            form.Children.Add(Row(variable.Mandatory ? variable.Name + " *" : variable.Name, input));
        }

        bool both = game.TimingMethods.Contains("realtime_noloads") && game.TimingMethods.Contains("ingame");
        if (game.TimingMethods.Contains("realtime_noloads") && (best.GameTime == null || both))
        {
            withoutLoads = new TextBox { Watermark = "0:12:34.56" };
            form.Children.Add(Row(T("Without Loads:"), withoutLoads));
        }

        if (game.TimingMethods.Contains("ingame") && (best.GameTime == null || both))
        {
            gameTime = new TextBox { Watermark = "0:12:34.56" };
            form.Children.Add(Row(T("Game Time:"), gameTime));
        }

        DateTime? when = AttemptDate();
        date = new TextBox { Text = (when ?? DateTime.Now).ToString("yyyy-MM-dd") };
        form.Children.Add(Row(T("Date (year-month-day):"), date));
        video = new TextBox { Watermark = "https://" };
        form.Children.Add(Row(game.RequiresVideo ? T("Video *") : T("Video"), video));
        comment = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 60 };
        form.Children.Add(Row(T("Comment"), comment));
        form.IsVisible = true;
        send.IsEnabled = true;
    }

    /// <summary>When the attempt of the personal best ended, if its history is still there.</summary>
    private DateTime? AttemptDate()
    {
        Time best = PersonalBest;
        foreach (Attempt attempt in session.Run.AttemptHistory)
        {
            if (attempt.Time.RealTime == best.RealTime && attempt.Time.GameTime == best.GameTime && attempt.Ended is { } ended)
            {
                return ended.Time.ToLocalTime();
            }
        }

        return null;
    }

    private static TimeSpan? Parse(TextBox box, string problem)
    {
        try
        {
            return TimeSpanParser.ParseNullable((box.Text ?? "").Trim());
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new InvalidOperationException(problem, ex);
        }
    }

    private async Task<string> Submit()
    {
        Time best = PersonalBest;
        var run = new SrcRun
        {
            PlatformId = game.Platforms.ElementAtOrDefault(platform.SelectedIndex)?.Id,
            RegionId = region == null || region.SelectedIndex <= 0 ? null : game.Regions[region.SelectedIndex - 1].Id,
            Emulated = emulated?.IsChecked == true,
            RealTime = best.RealTime,
            RealTimeWithoutLoads = best.GameTime,
            GameTime = best.GameTime,
            Video = video.Text,
            Comment = comment.Text,
        };
        try
        {
            if (withoutLoads != null)
            {
                run.RealTimeWithoutLoads = Parse(withoutLoads, T("You didn't enter a valid Real Time without Loads."));
            }

            if (gameTime != null)
            {
                run.GameTime = Parse(gameTime, T("You didn't enter a valid Game Time."));
            }
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }

        if (!DateTime.TryParse(date.Text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime day))
        {
            return T("The date has to be like 2024-03-17.");
        }

        run.Date = day;
        foreach ((SrcVariable variable, Control input) in variables)
        {
            string value = input is TextBox text ? text.Text : variable.Values.ElementAtOrDefault(((ComboBox)input).SelectedIndex)?.Id;
            if (!string.IsNullOrEmpty(value))
            {
                run.Variables[variable.Id] = value;
            }
        }

        if (SpeedrunComSubmission.Check(game, run, DateTime.Now) is { } reason)
        {
            return T(reason);
        }

        if (string.IsNullOrWhiteSpace(key.Text))
        {
            return T("Enter your Speedrun.com API key.");
        }

        apiKey = key.Text.Trim();
        string address = await submission.Submit(apiKey, game, run);
        await Launcher.LaunchUriAsync(new Uri(address));
        send.IsEnabled = false;
        return F("Submitted, and opened in your web browser: {0}", address);
    }
}
