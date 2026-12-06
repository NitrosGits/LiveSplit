using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LiveSplit.Model;
using LiveSplit.Model.RunSavers;

using static LiveSplit.Avalonia.Texts;

namespace LiveSplit.Avalonia;

/// <summary>
/// The share dialog, with the destinations that need no account in LiveSplit.
/// </summary>
internal sealed class ShareDialog : Window
{
    private const string Screenshot = "Screenshot";
    private const string Excel = "Excel";
    private const string Twitter = "X (Twitter)";
    private const string ImgurName = "Imgur";
    private const string BlueskyName = "Bluesky";
    private const string TwitchName = "Twitch";
    private const string SpeedrunName = "Speedrun.com";

    // Held for as long as the program runs, and never written to disk.
    private static string twitchToken;
    private static (string Login, string Id)? twitchChannel;
    private static readonly string HandleFile = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "LiveSplit", "bluesky-handle.txt");

    private readonly TextBox handle = new() { Watermark = "name.bsky.social" };
    private readonly TextBox password = new() { PasswordChar = '•', Watermark = "App password" };
    private readonly TextBox twitchAddress = new() { Watermark = "http://livesplit.org/twitch/#access_token=..." };

    private readonly RunSession session;
    private readonly Func<Bitmap> takeScreenshot;
    private readonly ComboBox platform = new() { ItemsSource = new[] { Screenshot, Excel, Twitter, ImgurName, BlueskyName, TwitchName, SpeedrunName }, SelectedIndex = 0, Width = 200 };
    private readonly TextBlock description = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80 };
    private readonly TextBlock preview = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap };

    public ShareDialog(RunSession session, Func<Bitmap> takeScreenshot)
    {
        this.session = session;
        this.takeScreenshot = takeScreenshot;
        Title = T("Share");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        if (System.IO.File.Exists(HandleFile))
        {
            handle.Text = System.IO.File.ReadAllText(HandleFile).Trim();
        }

        notes.Text = ShareText.Default(session);
        notes.TextChanged += (s, e) => preview.Text = ShareText.Format(session, notes.Text ?? "");
        preview.Text = ShareText.Format(session, notes.Text);
        platform.SelectionChanged += (s, e) => Describe();

        var share = new Button { Content = T("Share") };
        share.Click += async (s, e) =>
        {
            share.IsEnabled = false;
            try
            {
                result.Text = "";
                result.Text = await Share();
            }
            catch (Exception ex)
            {
                Options.Log.Error(ex);
                result.Text = F("The run could not be shared. {0}", ex.Message);
            }
            finally
            {
                share.IsEnabled = true;
            }
        };
        var close = new Button { Content = T("Close"), IsCancel = true };
        close.Click += (s, e) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                platform,
                description,
                handle,
                password,
                twitchAddress,
                notes,
                preview,
                result,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { share, close } },
            },
        };
        Describe();
    }

    private void Describe()
    {
        description.Text = platform.SelectedItem switch
        {
            Excel => T("Exports your splits, including the history of your runs, as an Excel sheet."),
            Twitter => T("Opens a post with this text in your web browser, for you to send. To attach a picture, save a screenshot first. ")
                + T("You can use $game, $category, $title, $pb, $splitname, $splittime and $delta."),
            ImgurName => T("Uploads a picture of the LiveSplit window to Imgur, where anyone with the link can see it, and opens it in your web browser. The text is its description."),
            BlueskyName => T("Posts the text with a picture of the LiveSplit window to Bluesky. Sign in with your handle and an app password made at bsky.app/settings/app-passwords. The password is used once and not kept."),
            TwitchName => T("Sets the title of your Twitch stream to the text, and its game to the game of the splits if Twitch has one by that name. Share once to sign in with Twitch in your web browser, then paste the address it ends at and share again. The sign-in is kept until you close LiveSplit."),
            SpeedrunName => T("Submits your personal best to Speedrun.com, as a run that is not verified yet. The game and category are found by their names, and the rest is asked in the next window, where nothing is sent until you press Submit."),
            _ => T("Saves a picture of the LiveSplit window."),
        };
        notes.IsVisible = preview.IsVisible = platform.SelectedItem is Twitter or ImgurName or BlueskyName or TwitchName;
        handle.IsVisible = password.IsVisible = platform.SelectedItem is BlueskyName;
        twitchAddress.IsVisible = platform.SelectedItem is TwitchName && twitchToken == null;
        result.Text = "";
    }

    /// <returns>What to tell the user.</returns>
    private async Task<string> Share()
    {
        switch (platform.SelectedItem)
        {
            case Excel:
                return await SaveAs(T("Export to Excel"), "xlsx", T("Excel Sheet"), stream => new ExcelRunSaver().Save(session.Run, stream));
            case Twitter:
                var address = new Uri("https://twitter.com/intent/tweet?text=" + Uri.EscapeDataString(preview.Text ?? ""));
                return await Launcher.LaunchUriAsync(address) ? T("Opened in your web browser.") : T("No web browser could be opened.");
            case ImgurName:
                return await ShareToImgur();
            case BlueskyName:
                return await ShareToBluesky();
            case TwitchName:
                return await ShareToTwitch();
            case SpeedrunName:
                await new SpeedrunComDialog(session) { Icon = Icon }.ShowDialog(this);
                return "";
            default:
                using (Bitmap picture = takeScreenshot())
                {
                    return await SaveAs(T("Save screenshot"), "png", T("PNG image"), stream => picture.Save(stream));
                }
        }
    }

    private byte[] Picture()
    {
        using Bitmap picture = takeScreenshot();
        using var stream = new MemoryStream();
        picture.Save(stream);
        return stream.ToArray();
    }

    private async Task<string> ShareToImgur()
    {
        string address = await new ImgurShare().Upload(Picture(), ImgurShare.TitleOf(session), preview.Text ?? "");
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(address);
        }

        await Launcher.LaunchUriAsync(new Uri(address));
        return F("Uploaded to {0}, which is also on your clipboard.", address);
    }

    private async Task<string> ShareToBluesky()
    {
        string name = (handle.Text ?? "").Trim().TrimStart('@');
        if (name.Length == 0 || string.IsNullOrEmpty(password.Text))
        {
            return T("Enter your handle and an app password.");
        }

        string address = await new BlueskyShare().Post(name, password.Text, preview.Text ?? "", Picture());
        password.Text = "";
        System.IO.File.WriteAllText(HandleFile, name);
        return F("Posted: {0}", address);
    }

    private async Task<string> ShareToTwitch()
    {
        var twitch = new TwitchShare();
        if (twitchToken == null)
        {
            string token = TwitchShare.TokenFrom(twitchAddress.Text);
            if (token == null)
            {
                await Launcher.LaunchUriAsync(TwitchShare.AuthorizeAddress);
                return T("Sign in with Twitch in your web browser. It ends at a page that does not exist: copy its whole address into the box above and share again.");
            }

            if (await twitch.Check(token) is not { } channel)
            {
                return T("Twitch did not accept that. Sign in again.");
            }

            twitchToken = token;
            twitchChannel = channel;
            twitchAddress.IsVisible = false;
        }

        (string Name, string Id)? game = string.IsNullOrEmpty(session.Run.GameName) ? null : await twitch.FindGame(twitchToken, session.Run.GameName);
        try
        {
            await twitch.SetStream(twitchToken, twitchChannel.Value.Id, preview.Text ?? "", game?.Id);
        }
        catch (System.Net.Http.HttpRequestException)
        {
            // The sign-in may have run out.
            twitchToken = null;
            twitchChannel = null;
            twitchAddress.IsVisible = true;
            throw;
        }

        return game == null
            ? F("Changed the title of the stream of {0}. Twitch has no game called \"{1}\", so the game is as it was.", twitchChannel.Value.Login, session.Run.GameName)
            : F("Changed the title and game of the stream of {0}.", twitchChannel.Value.Login);
    }

    private async Task<string> SaveAs(string title, string extension, string kind, Action<Stream> write)
    {
        IStorageFile file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(kind) { Patterns = ["*." + extension] }],
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return "";
        }

        // Written in memory first, so that a failure leaves an existing file alone.
        using var content = new MemoryStream();
        write(content);
        await File.WriteAllBytesAsync(path, content.ToArray());
        return F("Saved to {0}", path);
    }
}
