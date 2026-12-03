using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace KiNexus.App.Converters;

/// <summary>Text eines Ansicht-Knopfs (3D aus Bild): "Links +" ohne Bild, sonst "Links ✓ datei.jpg".</summary>
public sealed class ViewSlotTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } path
            ? $"{parameter} ✓ {Shorten(Path.GetFileName(path))}"
            : $"{parameter} +";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;

    private static string Shorten(string name) => name.Length > 14 ? name[..11] + "…" : name;
}
