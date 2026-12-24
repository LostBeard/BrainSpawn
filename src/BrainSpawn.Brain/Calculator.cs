using System.Globalization;
using System.Numerics;

namespace BrainSpawn.Brain;

/// <summary>Calculates what a model writes. It reads numbers, operators and a few functions, and nothing that could do anything else.</summary>
public static class Calculator
{
    /// <summary>Exact with up to 28 digits, and with 15 where that is not enough. Throws a <see cref="FormatException"/> that says what it did not understand.</summary>
    public static string Calculate(string expression)
    {
        if (expression.Length > 1000) throw new FormatException("That is too long for the calculator.");
        try { return Shown(new Reader<decimal>(expression).Read()); }
        catch (OverflowException) { } // too large for exact numbers
        var value = new Reader<double>(expression).Read();
        if (double.IsNaN(value)) throw new FormatException("That has no result.");
        if (double.IsInfinity(value)) throw new FormatException("That is too large for the calculator.");
        return value.ToString("G15", CultureInfo.InvariantCulture);
    }

    static string Shown(decimal value)
    {
        // Functions give 15 good digits, and sums of such numbers keep a tail of noise: 0.30000000000000000004.
        var rounded = Math.Round(value, 15);
        return (rounded == 0 && value != 0 ? value : rounded).ToString("0.############################", CultureInfo.InvariantCulture);
    }

    ref struct Reader<T>(string text) where T : INumber<T>
    {
        int _at, _depth;
        bool _share; // the last product was a percentage and nothing else

        public T Read()
        {
            var value = Sum();
            Skip();
            return _at == text.Length ? value : throw Unknown();
        }

        readonly FormatException Unknown() => new(_at >= text.Length ? "The calculation is not complete." : $"The calculator does not understand \"{text[_at..Math.Min(text.Length, _at + 12)]}\".");

        void Skip() { while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++; }

        bool Take(params ReadOnlySpan<char> signs)
        {
            Skip();
            if (_at >= text.Length || !signs.Contains(text[_at])) return false;
            _at++;
            return true;
        }

        T Sum()
        {
            if (++_depth > 100) throw new FormatException("That has too many parentheses.");
            var value = Product();
            while (true)
            {
                // 200 + 17% is 234, as on a pocket calculator
                if (Take('+')) value += Product() is var more && _share ? value * more : more;
                else if (Take('-', '\u2212')) value -= Product() is var less && _share ? value * less : less;
                else { _depth--; return value; }
            }
        }

        T Product()
        {
            var value = Signed();
            for (_share = false; ;)
            {
                Skip();
                if (_at + 1 < text.Length && text[_at] == '*' && text[_at + 1] == '*') return value; // a power, which Power() has taken already
                var share = _share;
                _share = false;
                if (Take('*', '\u00d7', '\u00b7') || TakeOf()) value *= Signed();
                else if (Take('/', '\u00f7')) value /= NotZero(Signed());
                else if (Take('%'))
                {
                    if (AtOperand()) value %= NotZero(Signed()); // 17 % 5
                    else (value, _share) = (value / T.CreateChecked(100), true); // 15% * 80, 15% of 80
                }
                else { _share = share; return value; }
            }
        }

        static T NotZero(T value) => T.IsZero(value) ? throw new DivideByZeroException("Division by zero has no result.") : value;

        /// <summary>17% of 2350. Models write it like that, and mean it.</summary>
        readonly bool AtOf() => _at + 2 < text.Length && text[_at] is 'o' or 'O' && text[_at + 1] is 'f' or 'F' && !char.IsLetterOrDigit(text[_at + 2]);

        bool TakeOf()
        {
            Skip();
            if (!AtOf()) return false;
            _at += 2;
            return true;
        }

        bool AtOperand()
        {
            Skip();
            return _at < text.Length && !AtOf() && (char.IsLetterOrDigit(text[_at]) || text[_at] is '(' or '.');
        }

        T Signed()
        {
            if (Take('-', '\u2212')) return -Signed();
            return Take('+') ? Signed() : Power();
        }

        T Power()
        {
            var value = Single();
            Skip();
            if (_at + 1 < text.Length && text[_at] == '*' && text[_at + 1] == '*') _at += 2; else if (!Take('^')) return value;
            var power = Signed(); // 2^3^2 is 2^9
            if (T.IsInteger(power) && T.Abs(power) <= T.CreateChecked(1000))
            {
                var (result, times) = (T.One, int.CreateChecked(T.Abs(power)));
                for (var i = 0; i < times; i++) result = checked(result * value);
                return T.IsNegative(power) ? T.One / NotZero(result) : result;
            }
            return From(Math.Pow(double.CreateChecked(value), double.CreateChecked(power)));
        }

        static T From(double value) => double.IsNaN(value) ? throw new FormatException("That has no result.") : T.CreateChecked(value);

        T Single()
        {
            if (Take('('))
            {
                var value = Sum();
                return Take(')') ? value : throw Unknown();
            }
            Skip();
            var start = _at;
            if (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] == '.'))
            {
                while (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] == '.')) _at++;
                // 1.5e3, but not the constant e: "2e" is two times nothing.
                if (_at < text.Length && text[_at] is 'e' or 'E' && _at + 1 < text.Length && (char.IsAsciiDigit(text[_at + 1]) || text[_at + 1] is '-' or '+' && _at + 2 < text.Length && char.IsAsciiDigit(text[_at + 2])))
                {
                    _at += 2;
                    while (_at < text.Length && char.IsAsciiDigit(text[_at])) _at++;
                }
                if (T.TryParse(text.AsSpan(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return number;
                _at = start;
                throw Unknown();
            }
            while (_at < text.Length && char.IsAsciiLetterOrDigit(text[_at])) _at++;
            var name = text[start.._at].ToLowerInvariant();
            if (name == "pi") return From(Math.PI);
            if (name == "e") return From(Math.E);
            if (name.Length == 0 || !Take('(')) { _at = start; throw Unknown(); }
            var given = new List<T> { Sum() };
            while (Take(',', ';')) given.Add(Sum());
            if (!Take(')')) throw Unknown();
            var x = double.CreateChecked(given[0]);
            switch (name, given.Count)
            {
                case ("min", _): return given.Min()!;
                case ("max", _): return given.Max()!;
                case ("abs", 1): return T.Abs(given[0]);
                case ("sqrt", 1): return From(Math.Sqrt(x));
                case ("round", 1): return From(Math.Round(x, MidpointRounding.AwayFromZero));
                case ("round", 2): return From(Math.Round(x, Math.Clamp(int.CreateChecked(given[1]), 0, 15), MidpointRounding.AwayFromZero));
                case ("floor", 1): return From(Math.Floor(x));
                case ("ceil", 1): return From(Math.Ceiling(x));
                case ("sin", 1): return From(Math.Sin(x));
                case ("cos", 1): return From(Math.Cos(x));
                case ("tan", 1): return From(Math.Tan(x));
                case ("exp", 1): return From(Math.Exp(x));
                case ("ln", 1): return From(Math.Log(x));
                case ("log" or "log10", 1): return From(Math.Log10(x));
                default: _at = start; throw Unknown();
            }
        }
    }
}
