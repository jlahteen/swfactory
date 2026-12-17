using System.Globalization;
using System.Text.RegularExpressions;

namespace SWFactory.Domain.Validation;

/// <summary>
/// Validates Finnish personal identity codes (henkilötunnus, "HETU").
/// Format: DDMMYYCZZZQ
///  - DDMMYY: date of birth
///  - C: century sign (+, -, A)
///  - ZZZ: individual number (002-899)
///  - Q: checksum character
/// </summary>
public static class FinnishSsnValidator
{
    // Official checksum characters: remainder of (DDMMYYZZZ) % 31
    private const string ChecksumChars = "0123456789ABCDEFHJKLMNPRSTUVWXY";

    // Accept common input styles with or without whitespace.
    private static readonly Regex Format = new(
        @"^(?<dd>\d{2})(?<mm>\d{2})(?<yy>\d{2})(?<century>[\+\-A])(?<ind>\d{3})(?<check>[0-9A-Y])$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns true if <paramref name="hetu"/> is a valid Finnish SSN.
    /// </summary>
    public static bool IsValid(string? hetu) => TryValidate(hetu, out _);

    /// <summary>
    /// Validates <paramref name="hetu"/>.
    /// </summary>
    public static bool TryValidate(string? hetu, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(hetu))
        {
            error = "SSN is empty.";
            return false;
        }

        hetu = hetu.Trim();

        var m = Format.Match(hetu);
        if (!m.Success)
        {
            error = "SSN format must be DDMMYYCZZZQ (century sign +, -, or A).";
            return false;
        }

        int dd = int.Parse(m.Groups["dd"].Value, CultureInfo.InvariantCulture);
        int mm = int.Parse(m.Groups["mm"].Value, CultureInfo.InvariantCulture);
        int yy = int.Parse(m.Groups["yy"].Value, CultureInfo.InvariantCulture);
        char century = m.Groups["century"].Value[0];
        int individual = int.Parse(m.Groups["ind"].Value, CultureInfo.InvariantCulture);
        char check = m.Groups["check"].Value[0];

        int year = century switch
        {
            '+' => 1800 + yy,
            '-' => 1900 + yy,
            'A' => 2000 + yy,
            _ => -1
        };

        if (year < 0)
        {
            error = "Invalid century sign.";
            return false;
        }

        if (!IsValidDate(year, mm, dd))
        {
            error = "Invalid date.";
            return false;
        }

        // Individual number: 002-899 (001 is not used, 900+ are temporary numbers in some contexts)
        if (individual < 2 || individual > 899)
        {
            error = "Invalid individual number (must be 002-899).";
            return false;
        }

        // Compute checksum from DDMMYY + individual number (without century sign)
        string number = $"{dd:00}{mm:00}{yy:00}{individual:000}";
        if (!long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long n))
        {
            error = "Invalid numeric portion.";
            return false;
        }

        int remainder = (int)(n % 31);
        char expected = ChecksumChars[remainder];

        if (char.ToUpperInvariant(check) != expected)
        {
            error = "Invalid checksum.";
            return false;
        }

        return true;
    }

    private static bool IsValidDate(int year, int month, int day)
    {
        if (month is < 1 or > 12) return false;
        if (day is < 1 or > 31) return false;
        return DateTime.TryParseExact(
            $"{year:0000}-{month:00}-{day:00}",
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _);
    }
}
