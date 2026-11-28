using System.Windows;
using System.Windows.Controls;
using FocusGuard.Desktop.Services;
using FocusGuard.Desktop.ViewModels;
using FocusGuard.Domain.Schedules;

namespace FocusGuard.Desktop.Views;

public partial class ScheduleDialog : Window
{
    private readonly Dictionary<DayOfWeek, CheckBox> _days = [];

    public ScheduleDialog(string profileName, Schedule? current)
    {
        InitializeComponent();
        Heading.Text = current is null ? $"Nova rotina — “{profileName}”" : $"Editar rotina — “{profileName}”";

        foreach (var day in ScheduleText.DayOrder)
        {
            var box = new CheckBox
            {
                Content = ScheduleText.ShortName(day),
                Margin = new Thickness(0, 0, 14, 6),
                IsChecked = current?.StartsOn(day) ?? false,
            };
            System.Windows.Automation.AutomationProperties.SetName(box, ScheduleText.FullName(day));
            _days[day] = box;
            DaysPanel.Children.Add(box);
        }

        StartBox.Text = ScheduleText.Time(current?.Start ?? new TimeOnly(9, 0));
        EndBox.Text = ScheduleText.Time(current?.End ?? new TimeOnly(18, 0));
        EnabledBox.IsChecked = current?.IsEnabled ?? true;
        EnabledBox.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        StartBox.SelectAll();
    }

    public ScheduleChoice? Choice { get; private set; }

    private WeekDays SelectedDays =>
        _days.Where(d => d.Value.IsChecked == true).Aggregate(WeekDays.None, (days, d) => days | ScheduleText.Flag(d.Key));

    private void SetDays(WeekDays days)
    {
        foreach (var (day, box) in _days)
        {
            box.IsChecked = (days & ScheduleText.Flag(day)) != 0;
        }
    }

    private void OnWeekdays(object sender, RoutedEventArgs e) => SetDays(WeekDays.Weekdays);

    private void OnWeekend(object sender, RoutedEventArgs e) => SetDays(WeekDays.Saturday | WeekDays.Sunday);

    private void OnAllDays(object sender, RoutedEventArgs e) => SetDays(WeekDays.All);

    private void OnTimeChanged(object sender, TextChangedEventArgs e)
    {
        if (IntervalHint is null || EndBox is null)
        {
            return; // durante InitializeComponent
        }

        if (ScheduleText.TryParseTime(StartBox.Text, out var start) && ScheduleText.TryParseTime(EndBox.Text, out var end) && start != end)
        {
            var hours = new Schedule(Guid.NewGuid(), Guid.Empty, WeekDays.Monday, start, end).NominalDuration;
            IntervalHint.Text = end < start
                ? $"Termina no dia seguinte, às {ScheduleText.Time(end)} ({FormatDuration(hours)} por ocorrência)."
                : $"{FormatDuration(hours)} por ocorrência.";
        }
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.Minutes == 0 ? $"{(int)duration.TotalHours} h" : $"{(int)duration.TotalHours} h {duration.Minutes} min";

    private void OnSave(object sender, RoutedEventArgs e)
    {
        string? error = null;
        var days = SelectedDays;
        if (days == WeekDays.None)
        {
            error = "Marque pelo menos um dia.";
        }
        else if (!ScheduleText.TryParseTime(StartBox.Text, out var start) || !ScheduleText.TryParseTime(EndBox.Text, out var end))
        {
            error = "Informe os horários no formato HH:mm (por exemplo, 09:00).";
        }
        else if (start == end)
        {
            error = "O início e o fim precisam ser diferentes.";
        }
        else
        {
            Choice = new ScheduleChoice(days, start, end, EnabledBox.IsChecked == true);
            DialogResult = true;
            return;
        }

        ErrorText.Text = error;
        ErrorText.Visibility = Visibility.Visible;
    }
}
