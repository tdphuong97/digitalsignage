using System.Windows;
using System.Windows.Controls;
using SignageVienBa.Core;

namespace SignageVienBa.App;

public partial class TempWindowEditor : UserControl
{
    public TempWindowEditor()
    {
        InitializeComponent();
        Show(null);
    }

    /// <summary>Shows <paramref name="window"/>, or today and the usual choices when there is none.</summary>
    public void Show(TempWindow? window)
    {
        var today = TempWindow.DayOf(DateTimeOffset.Now);
        FromBox.SelectedDate = (window?.FirstDay ?? today).ToDateTime(TimeOnly.MinValue);
        ToBox.SelectedDate = (window?.LastDay ?? today).ToDateTime(TimeOnly.MinValue);
        var add = window?.Mode == TempMode.Add;
        AddRadio.IsChecked = add;
        ReplaceRadio.IsChecked = !add;
        PurgeBox.IsChecked = window?.Purge ?? true;
        UpdateHint();
    }

    /// <summary>The days and options as chosen; null with a sentence for the person when they cannot be used.</summary>
    public TempWindow? Build(out string? problem)
    {
        problem = null;
        if (FromBox.SelectedDate is not { } from || ToBox.SelectedDate is not { } to)
        {
            problem = "Chọn ngày bắt đầu và ngày kết thúc.";
            return null;
        }
        var window = TempWindow.Days(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to),
            AddRadio.IsChecked == true ? TempMode.Add : TempMode.Replace, PurgeBox.IsChecked == true);
        problem = window.Problem(DateTimeOffset.Now);
        return problem is null ? window : null;
    }

    private void Changed(object sender, RoutedEventArgs e) => UpdateHint();

    private void UpdateHint()
    {
        if (Hint is null) return;
        var w = Build(out var problem);
        Hint.Text = problem ?? (w!.Mode == TempMode.Replace
            ? $"{w.DaysText}: TV chỉ chiếu ảnh tạm thời, các ảnh khác tạm nghỉ."
            : $"{w.DaysText}: ảnh tạm thời chiếu cùng các ảnh khác.");
        Hint.Foreground = (System.Windows.Media.Brush)FindResource(problem is null ? "MutedBrush" : "DangerBrush");
    }
}
