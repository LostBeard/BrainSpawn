using System.Globalization;
using System.Text;

namespace BrainSpawn.Brain;

/// <summary>
/// How Excel shows a number. In its file the 25th of December 2026 is 46381, and 19 % is 0.19: only the format of the cell says so. A model gets the number as the user sees it, but for dates: those it
/// gets as 2026-12-25, which cannot be mistaken.
/// </summary>
public sealed class NumberFormat
{
    enum Kind { Number, Moment, Duration }

    static readonly NumberFormat General = new();

    /// <summary>Those that have a number and no words in the file. How some look depends on the language of the program: these are what they mean.</summary>
    static string? BuiltIn(int id) => id switch
    {
        1 or 3 or 5 or 6 or 37 or 38 or 41 or 42 => "0",
        2 or 4 or 7 or 8 or 39 or 40 or 43 or 44 => "0.00",
        9 => "0%",
        10 => "0.00%",
        14 or 15 or 16 or 17 or (>= 27 and <= 31) or 36 or (>= 50 and <= 54) or 57 or 58 => "yyyy-mm-dd",
        18 or 20 or (>= 32 and <= 35) or 55 or 56 => "h:mm",
        19 or 21 or 45 or 47 => "h:mm:ss",
        22 => "yyyy-mm-dd h:mm",
        46 => "[h]:mm:ss",
        _ => null,
    };

    Kind _kind;
    bool _day, _time, _seconds; // what a moment shows
    bool _plain = true; // as it is, without a number of digits
    int _whole, _zeros, _digits, _thousands, _hundreds; // digits before the point that are always there, as in 01067; behind it: always, and when they are not 0; how often it is divided and multiplied for the eye
    string _before = "", _after = "";
    readonly List<(int Right, string Words)> _within = []; // what stands between two digits, as in 555-1234, and how many digits come after it

    /// <param name="code">As it stands in the file. Null: the program knows it by its number.</param>
    public static NumberFormat Of(int id, string? code)
    {
        code ??= BuiltIn(id);
        return code is null || code.Contains("[<", StringComparison.Ordinal) || code.Contains("[>", StringComparison.Ordinal) || code.Contains("[=", StringComparison.Ordinal) ? General : new(code); // one for each size of number
    }

    NumberFormat() { }

    NumberFormat(string code)
    {
        const int Longest = 40;
        var (before, after) = (new StringBuilder(), new StringBuilder());
        var (number, point, month, commas, places) = (false, false, false, 0, 0);
        void Words(ReadOnlySpan<char> words) => (number ? after : before).Append(words);
        _plain = false;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (c == ';') break; // up to here it is for what is above zero
            if (code.AsSpan(i).StartsWith("General", StringComparison.OrdinalIgnoreCase)) { (number, _plain) = (true, true); i += 6; continue; }
            switch (c)
            {
                case '"' or '[':
                    var end = code.IndexOf(c == '[' ? ']' : '"', i + 1);
                    if (end < 0) end = i = code.Length; // damaged
                    var inside = i < end ? code.AsSpan(i + 1, end - i - 1) : default;
                    if (c == '"') Words(inside);
                    else if (inside.StartsWith("$")) Words(inside[1..(inside.LastIndexOf('-') is > 0 and var language ? language : inside.Length)]); // [$€-407]
                    else if (inside.Length > 0 && inside.Trim("hmsHMS").IsEmpty) (_kind, _seconds) = (Kind.Duration, _seconds || !inside.ContainsAny("hH")); // hours that go on after 24
                    i = end;
                    break;
                case '\\' when i + 1 < code.Length: Words(code.AsSpan(++i, 1)); break;
                case '_' or '*': i++; break; // room as wide as the next sign, or filled with it
                case '0' or '#' or '?':
                    if (number && !point && after.Length > 0)
                    {
                        if (!string.IsNullOrWhiteSpace(after.ToString())) _within.Add((places, after.ToString())); // and not the space of 12 345
                        after.Clear();
                    }
                    (number, _thousands, commas) = (true, 0, 0);
                    if (!point) places++;
                    if (!point && (c == '0' || _whole > 0)) _whole++; else if (point && c == '0') _zeros++; else if (point) _digits++;
                    break;
                case '.': point = true; break;
                case ',': if (number) _thousands = ++commas; break; // behind the last digit
                case '%': _hundreds++; Words("%"); break;
                case 'E' or 'e' when number: _plain = true; break;
                case '/' when number: _plain = true; break; // 1/4
                case 'y' or 'Y' or 'd' or 'D' or 'e' or 'g': _day = true; break;
                case 'h' or 'H' or 's' or 'S':
                    _time = true;
                    _seconds |= c is 's' or 'S';
                    break;
                case 'm' or 'M': month = true; break;
                case '@' or '+': break;
                default: Words(code.AsSpan(i, 1)); break;
            }
        }
        _day |= month && !_time;
        if (_kind != Kind.Duration && (_day || _time)) _kind = Kind.Moment;
        if (!number || _plain) (_plain, _thousands, _hundreds) = (true, 0, number ? _hundreds : 0);
        if (_whole + _zeros + _digits > 25) _plain = true;
        for (var i = 0; i < _within.Count; i++) _within[i] = (places - _within[i].Right, _within[i].Words);
        (_before, _after) = (Short(before), Short(after));

        static string Short(StringBuilder words) => words.Length > Longest ? "" : words.ToString();
    }

    /// <param name="number">As it stands in the file.</param>
    /// <param name="from1904">The days of this file are counted from there, as on old Macs.</param>
    public string Show(string number, bool from1904 = false)
    {
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) return number;
        if (_kind == Kind.Number)
        {
            if (Math.Abs(value) >= 1e27) return number;
            var shown = (decimal)value; // with 15 digits: 0.1 + 0.2 is 0.3 again
            for (var i = 0; i < _hundreds && i < 3; i++) shown *= 100;
            for (var i = 0; i < _thousands; i++) shown /= 1000;
            var text = _plain ? Math.Abs(shown) is >= 0.0001m or 0 ? Math.Round(shown, 9).ToString("0.#########", CultureInfo.InvariantCulture) : shown.ToString(CultureInfo.InvariantCulture)
                : shown.ToString(new string('0', Math.Max(1, _whole)) + "." + new string('0', _zeros) + new string('#', _digits), CultureInfo.InvariantCulture);
            var digits = text.TrimStart('-');
            if (!_plain && _within.Count > 0)
            {
                var whole = digits.IndexOf('.') is > 0 and var point ? point : digits.Length;
                for (var i = _within.Count - 1; i >= 0; i--) if (whole - _within[i].Right > 0) digits = digits.Insert(whole - _within[i].Right, _within[i].Words);
            }
            return ((text[0] == '-' ? "-" : "") + _before.TrimStart() + digits + _after).TrimEnd();
        }
        if (value is < 0 or >= 3_000_000) return number; // no day before 1900, and none after 9999
        var seconds = (long)Math.Round(value * 86_400);
        var (day, rest) = ((int)(seconds / 86_400), TimeSpan.FromSeconds(seconds % 86_400));
        if (_kind == Kind.Duration) return $"{seconds / 3600}:{Clock(rest)[3..]}"; // 37:30, and with seconds 37:30:00
        var time = _time ? Clock(rest) : null;
        if (!_day) return time!;
        // Excel counts a 29th of February 1900, which there was not.
        if (!from1904 && day == 60) return number;
        var first = from1904 ? new DateOnly(1904, 1, 1) : day < 60 ? new DateOnly(1899, 12, 31) : new DateOnly(1899, 12, 30);
        if (day > DateOnly.MaxValue.DayNumber - first.DayNumber) return number;
        var date = first.AddDays(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return time is null ? date : $"{date} {time}";

        string Clock(TimeSpan time) => time.ToString(_seconds ? @"hh\:mm\:ss" : @"hh\:mm", CultureInfo.InvariantCulture);
    }
}
