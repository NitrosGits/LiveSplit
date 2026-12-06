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

    private readonly RunSession session;
    private readonly Func<Bitmap> takeScreenshot;
    private readonly ComboBox platform = new() { ItemsSource = new[] { Screenshot, Excel, Twitter }, SelectedIndex = 0, Width = 200 };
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
            _ => T("Saves a picture of the LiveSplit window."),
        };
        notes.IsVisible = preview.IsVisible = platform.SelectedItem is Twitter;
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
            default:
                using (Bitmap picture = takeScreenshot())
                {
                    return await SaveAs(T("Save screenshot"), "png", T("PNG image"), stream => picture.Save(stream));
                }
        }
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
