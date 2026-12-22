using System.Windows;
using SignageVienBa.Core;

namespace SignageVienBa.App;

/// <summary>Sets, changes or removes the days a picture that is already on a TV plays.</summary>
public partial class ScheduleWindow : Window
{
    public enum Outcome { Cancelled, Saved, Removed }

    private readonly DateTimeOffset _serverNow;

    /// <summary>For a file already on a TV.</summary>
    public ScheduleWindow(string displayName, TempWindow? current, DateTimeOffset serverNow)
        : this("Hẹn giờ cho ảnh này", displayName, current, serverNow,
            current is null
                ? "Ảnh này đang chiếu bình thường mọi ngày. Chọn ngày bên dưới để chỉ chiếu trong khoảng đó."
                : "Hiện tại: " + current.StatusText(serverNow),
            canRemove: current is not null)
    {
    }

    /// <summary>For the files waiting in the main window to go up: only the days and options are asked.</summary>
    public static ScheduleWindow ForNewFiles(string tvLabel, int count, TempWindow? current, DateTimeOffset serverNow) =>
        new("Chiếu tạm thời", $"{count} file chờ đưa lên {tvLabel}", current, serverNow,
            "Các file này chỉ chiếu trong các ngày chọn bên dưới.", canRemove: false);

    private ScheduleWindow(string heading, string subject, TempWindow? current, DateTimeOffset serverNow, string explanation, bool canRemove)
    {
        _serverNow = serverNow;
        InitializeComponent();
        Heading.Text = heading;
        FileName.Text = subject;
        FileName.ToolTip = subject;
        Editor.Show(current);
        RemoveButton.Visibility = canRemove ? Visibility.Visible : Visibility.Collapsed;
        Current.Text = explanation;
    }

    public Outcome Result { get; private set; } = Outcome.Cancelled;

    public TempWindow? Window { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var window = Editor.Build(out var problem) is { } built ? built : null;
        problem ??= window?.Problem(_serverNow);   // the server's clock decides whether it is over
        if (window is null || problem is not null)
        {
            Error.Text = problem ?? "Chọn lại ngày.";
            Error.Visibility = Visibility.Visible;
            return;
        }
        Window = window;
        Result = Outcome.Saved;
        DialogResult = true;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        Result = Outcome.Removed;
        DialogResult = true;
    }
}
