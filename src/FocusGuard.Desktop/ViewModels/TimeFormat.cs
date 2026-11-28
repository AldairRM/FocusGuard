using System.Globalization;

namespace FocusGuard.Desktop.ViewModels;

public static class TimeFormat
{
    /// <summary>Arredonda para cima: "00:00" só aparece quando realmente terminou.</summary>
    public static string Remaining(TimeSpan remaining)
    {
        var seconds = (long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{t.Minutes:00}:{t.Seconds:00}");
    }
}
