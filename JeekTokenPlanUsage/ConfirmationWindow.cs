using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace JeekTokenPlanUsage;

internal enum ConfirmationChoice
{
    Yes,
    No,
    Cancel,
}

/// Modeless Avalonia confirmation dialog: the agent can poll while the user
/// decides in the GUI.
internal sealed class ConfirmationWindow : Window
{
    public Task<ConfirmationChoice> Completion => _completion.Task;

    private readonly TaskCompletionSource<ConfirmationChoice> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ConfirmationChoice? _result;

    public ConfirmationWindow(string title, string message, string yes, string no, string? cancel = null)
    {
        Title = title;
        Name = "UserConfirmation";
        CanResize = false;
        ShowInTaskbar = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MinWidth = 360;
        MaxWidth = 560;
        Icon = AboutWindow.LoadAppIcon();

        var messageBlock = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 500,
            FontSize = 13,
            LineHeight = 20,
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0),
        };

        Button Add(string text, string name, ConfirmationChoice choice, bool isCancel = false)
        {
            var button = new Button
            {
                Content = text,
                Name = name,
                MinWidth = 88,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsCancel = isCancel,
                IsDefault = isCancel, // Avoid approving migration or restart through an accidental Enter key.
            };
            button.Click += (_, _) =>
            {
                _result = choice;
                Close();
            };
            buttons.Children.Add(button);
            return button;
        }

        Add(yes, "Confirm", ConfirmationChoice.Yes);
        Add(no, "Decline", ConfirmationChoice.No, isCancel: cancel is null);
        if (cancel is not null)
            Add(cancel, "Cancel", ConfirmationChoice.Cancel, isCancel: true);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children = { messageBlock, buttons },
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _completion.TrySetResult(_result ?? ConfirmationChoice.Cancel);
        base.OnClosed(e);
    }
}
