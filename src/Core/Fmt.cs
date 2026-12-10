using System;
using System.Globalization;

namespace WoodFinish.Core;

/// <summary>Text for the UI. Always a decimal point, whatever the Windows locale is.</summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Millimetres with at most one decimal: "600", "18.5".</summary>
    public static string Mm(float mm) => mm.ToString("0.#", Inv);

    /// <summary>"600 × 300 × 18".</summary>
    public static string Dims(float length, float width, float thickness) => $"{Mm(length)} × {Mm(width)} × {Mm(thickness)}";

    /// <summary>"600 × 300".</summary>
    public static string Dims(float length, float width) => $"{Mm(length)} × {Mm(width)}";

    /// <summary>"€ 12.50", or "–" for an unknown (zero) price.</summary>
    public static string Eur(double amount) => amount <= 0 ? "–" : "€ " + amount.ToString("0.00", Inv);

    /// <summary>Number with up to two decimals: "2", "1.5".</summary>
    public static string Num(double value) => value.ToString("0.##", Inv);

    /// <summary>"45 min", "1 h 30 min", "2 h".</summary>
    public static string Duration(int minutes)
    {
        if (minutes <= 0) return "–";
        if (minutes < 60) return $"{minutes} min";
        int h = minutes / 60, m = minutes % 60;
        return m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    /// <summary>Square millimetres as "1.25 m²".</summary>
    public static string AreaM2(float squareMm) => (squareMm / 1_000_000f).ToString("0.00", Inv) + " m²";

    /// <summary>"12 %" from a value 0..100.</summary>
    public static string Percent(float percent) => percent.ToString("0", Inv) + " %";

    /// <summary>Parses a number typed by the user, accepting both "," and "." as the decimal separator.</summary>
    public static bool TryParse(string? text, out double value)
    {
        string cleaned = (text ?? "").Trim().Replace(',', '.');
        return double.TryParse(cleaned, NumberStyles.Float, Inv, out value);
    }

    /// <summary>"2026-12-10" from an ISO 8601 time, or the input when it cannot be read.</summary>
    public static string DateOnly(string? isoTime)
    {
        if (string.IsNullOrEmpty(isoTime)) return "";
        return DateTime.TryParse(isoTime, Inv, DateTimeStyles.RoundtripKind, out DateTime t)
            ? t.ToLocalTime().ToString("yyyy-MM-dd", Inv)
            : isoTime;
    }
}
