using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using JeekTokenPlanUsage.Resources;

namespace JeekTokenPlanUsage;

/// Small Avalonia "About" dialog: app name, build identity (with dev build
/// timestamp), clickable link to the project home page, and OK button.
internal sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Name = "AboutWindow";
        Title = Strings.Menu_About;
        CanResize = false;
        ShowInTaskbar = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MinWidth = 300;
        Icon = LoadAppIcon();

        int build = AutoUpdate.LocalBuild;
        string versionText = build > 0
            ? string.Format(Strings.About_VersionFormat, build)
            : string.IsNullOrEmpty(AutoUpdate.BuildTimeText)
                ? Strings.About_DevBuild
                : $"{Strings.About_DevBuild} ({AutoUpdate.BuildTimeText})";

        var titleText = new TextBlock
        {
            Text = "JeekTokenPlanUsage",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
        };

        var versionBlock = new TextBlock
        {
            Name = "AboutVersion",
            Text = versionText,
            FontSize = 13,
            Opacity = 0.72,
        };

        var linkButton = new Button
        {
            Name = "AboutProjectLink",
            Content = Strings.About_ProjectLink,
            Padding = new Thickness(0, 2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(56, 139, 253)),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        linkButton.Click += (_, _) => OpenUrl(AutoUpdate.RepoUrl);

        var okButton = new Button
        {
            Name = "AboutOk",
            Content = "OK",
            MinWidth = 84,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true,
            IsCancel = true,
            Classes = { "accent" },
        };
        okButton.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(22, 18),
            Spacing = 8,
            Children =
            {
                titleText,
                versionBlock,
                linkButton,
                new Border { Height = 6 },
                okButton,
            },
        };
    }

    internal static WindowIcon? LoadAppIcon()
    {
        try
        {
            using Stream s = AssetLoader.Open(new Uri("avares://JeekTokenPlanUsage/Resources/AppIcon.ico"));
            return new WindowIcon(s);
        }
        catch
        {
            return null;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open URL '{url}': {ex.Message}");
        }
    }
}
