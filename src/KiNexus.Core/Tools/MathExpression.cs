using System.Globalization;

namespace KiNexus.Core.Tools;

/// <summary>
/// Rechnet einen Ausdruck genau aus (für das Tool Rechner). Kein Code wird ausgeführt, nur Zahlen, Operatoren und Funktionen:
/// + - * / % ^ ( ), sqrt abs round floor ceil sin cos tan asin acos atan ln log log2 exp min max, pi e.
/// Winkel im Bogenmass. Tausender-Trennzeichen ' und _ sind erlaubt, Dezimalpunkt ist der Punkt.
/// </summary>
public sealed class MathExpression
{
    private readonly string _text;
    private int _pos;

    private MathExpression(string text) => _text = text;

    public static double Evaluate(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new FormatException("Der Ausdruck ist leer.");
        }

        var normalized = expression.Replace('×', '*').Replace('÷', '/').Replace('·', '*').Replace('−', '-')
            .Replace("'", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).Replace("**", "^", StringComparison.Ordinal);
        var parser = new MathExpression(normalized);
        var value = parser.ParseSum();
        parser.SkipSpaces();
        if (parser._pos < parser._text.Length)
        {
            throw new FormatException($"Unerwartetes Zeichen „{parser._text[parser._pos]}“ an Stelle {parser._pos + 1}.");
        }

        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new FormatException("Das Ergebnis ist keine Zahl (z.B. durch 0 geteilt oder Wurzel aus einer negativen Zahl).");
        }

        return value;
    }

    /// <summary>Ergebnis lesbar: bis zu 12 gültige Stellen, ohne Exponent bei normalen Grössen.</summary>
    public static string Format(double value)
    {
        var rounded = Math.Abs(value) is > 0 and < 1e15 ? Math.Round(value, Math.Max(0, 11 - (int)Math.Floor(Math.Log10(Math.Abs(value))))) : value;
        return Math.Abs(rounded) is >= 1e15 or (> 0 and < 1e-9)
            ? rounded.ToString("G12", CultureInfo.InvariantCulture)
            : rounded.ToString("0.###############", CultureInfo.InvariantCulture);
    }

    private double ParseSum()
    {
        var value = ParseProduct();
        while (true)
        {
            if (Accept('+'))
            {
                value += ParseProduct();
            }
            else if (Accept('-'))
            {
                value -= ParseProduct();
            }
            else
            {
                return value;
            }
        }
    }

    private double ParseProduct()
    {
        var value = ParseUnary();
        while (true)
        {
            if (Accept('*'))
            {
                value *= ParseUnary();
            }
            else if (Accept('/'))
            {
                var divisor = ParseUnary();
                value = divisor == 0 ? throw new FormatException("Durch 0 teilen geht nicht.") : value / divisor;
            }
            else if (Accept('%'))
            {
                var divisor = ParseUnary();
                value = divisor == 0 ? throw new FormatException("Rest bei Teilung durch 0 geht nicht.") : value % divisor;
            }
            else
            {
                return value;
            }
        }
    }

    private double ParseUnary()
    {
        if (Accept('-'))
        {
            return -ParseUnary();
        }

        return Accept('+') ? ParseUnary() : ParsePower();
    }

    /// <summary>Potenz bindet nach rechts: 2^3^2 = 2^9.</summary>
    private double ParsePower()
    {
        var value = ParseAtom();
        return Accept('^') ? Math.Pow(value, ParseUnary()) : value;
    }

    private double ParseAtom()
    {
        SkipSpaces();
        if (Accept('('))
        {
            var inner = ParseSum();
            Expect(')');
            return inner;
        }

        if (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.'))
        {
            return ParseNumber();
        }

        if (_pos < _text.Length && char.IsLetter(_text[_pos]))
        {
            var start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
            {
                _pos++;
            }

            var name = _text[start.._pos].ToLowerInvariant();
            switch (name)
            {
                case "pi":
                    return Math.PI;
                case "e":
                    return Math.E;
            }

            Expect('(');
            var args = new List<double> { ParseSum() };
            while (Accept(','))
            {
                args.Add(ParseSum());
            }

            Expect(')');
            return Call(name, args);
        }

        throw new FormatException(_pos < _text.Length ? $"Unerwartetes Zeichen „{_text[_pos]}“ an Stelle {_pos + 1}." : "Der Ausdruck hört zu früh auf.");
    }

    private double ParseNumber()
    {
        var start = _pos;
        while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.'))
        {
            _pos++;
        }

        if (_pos < _text.Length && _text[_pos] is 'e' or 'E' && _pos + 1 < _text.Length && (char.IsDigit(_text[_pos + 1]) || _text[_pos + 1] is '-' or '+'))
        {
            _pos += 2;
            while (_pos < _text.Length && char.IsDigit(_text[_pos]))
            {
                _pos++;
            }
        }

        return double.TryParse(_text[start.._pos], NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException($"„{_text[start.._pos]}“ ist keine Zahl.");
    }

    private static double Call(string name, List<double> a)
    {
        double One() => a.Count == 1 ? a[0] : throw new FormatException($"{name} braucht genau eine Zahl.");
        return name switch
        {
            "sqrt" or "wurzel" => One() < 0 ? throw new FormatException("Wurzel aus einer negativen Zahl geht nicht.") : Math.Sqrt(a[0]),
            "abs" => Math.Abs(One()),
            "round" or "runden" => a.Count switch
            {
                1 => Math.Round(a[0], MidpointRounding.AwayFromZero),
                2 => Math.Round(a[0], (int)Math.Clamp(a[1], 0, 15), MidpointRounding.AwayFromZero),
                _ => throw new FormatException("round braucht eine oder zwei Zahlen."),
            },
            "floor" => Math.Floor(One()),
            "ceil" => Math.Ceiling(One()),
            "sin" => Math.Sin(One()),
            "cos" => Math.Cos(One()),
            "tan" => Math.Tan(One()),
            "asin" => Math.Asin(One()),
            "acos" => Math.Acos(One()),
            "atan" => Math.Atan(One()),
            "ln" => Math.Log(One()),
            "log" => Math.Log10(One()),
            "log2" => Math.Log2(One()),
            "exp" => Math.Exp(One()),
            "min" => a.Min(),
            "max" => a.Max(),
            _ => throw new FormatException($"Die Funktion {name} gibt es nicht. Erlaubt: sqrt abs round floor ceil sin cos tan asin acos atan ln log log2 exp min max."),
        };
    }

    private void SkipSpaces()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
        {
            _pos++;
        }
    }

    private bool Accept(char c)
    {
        SkipSpaces();
        if (_pos < _text.Length && _text[_pos] == c)
        {
            _pos++;
            return true;
        }

        return false;
    }

    private void Expect(char c)
    {
        if (!Accept(c))
        {
            throw new FormatException($"„{c}“ fehlt.");
        }
    }
}
