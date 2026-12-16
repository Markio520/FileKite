using System.Globalization;
using System.Text.RegularExpressions;

namespace FileAssistant.Core.Features.Launcher;

public enum LauncherQuickKind { None, Calculator, QuickPath }

public sealed record LauncherQuickResult(
    LauncherQuickKind Kind,
    string ExpressionOrPath,
    string Value,
    bool IsFolder = false)
{
    public bool IsExclusive(string input) =>
        Kind == LauncherQuickKind.Calculator && input.TrimStart().StartsWith('=');
}

public static partial class LauncherQuickInput
{
    [GeneratedRegex(@"^\d{4}-\d{1,2}-\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDatePattern();

    [GeneratedRegex(@"^%[^%]+%([\\/].*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvPathPattern();

    public static LauncherQuickResult? TryEvaluate(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return null;
        var trimmed = rawInput.Trim();

        if (TryResolvePath(trimmed) is { } pathHit)
            return pathHit;

        if (TryEvaluateMath(trimmed, out var normalized, out var formatted))
            return new LauncherQuickResult(LauncherQuickKind.Calculator, normalized, formatted);

        return null;
    }

    public static LauncherQuickResult? TryResolvePath(string trimmed)
    {
        var candidate = trimmed;
        if (candidate.Length >= 2 && candidate[0] == '"' && candidate[^1] == '"')
            candidate = candidate[1..^1].Trim();
        if (candidate.Length < 2) return null;

        bool looksLikeEnv = EnvPathPattern().IsMatch(candidate);
        bool looksLikeDrive = candidate.Length >= 2 && char.IsAsciiLetter(candidate[0]) && candidate[1] == ':'
            && (candidate.Length == 2 || candidate[2] is '\\' or '/');
        bool looksLikeUnc = candidate.StartsWith(@"\\", StringComparison.Ordinal) && candidate.Length > 3;

        if (!looksLikeEnv && !looksLikeDrive && !looksLikeUnc) return null;

        if (looksLikeEnv)
        {
            var expanded = Environment.ExpandEnvironmentVariables(candidate);
            if (expanded.Contains('%')) return null;
            candidate = expanded;
        }

        candidate = candidate.Replace('/', '\\');
        if (candidate.Length == 2 && char.IsAsciiLetter(candidate[0]) && candidate[1] == ':')
            candidate += @"\";

        string full;
        try { full = Path.GetFullPath(candidate); }
        catch { return null; }

        if (Directory.Exists(full))
            return new LauncherQuickResult(LauncherQuickKind.QuickPath, full, full, IsFolder: true);
        if (File.Exists(full))
            return new LauncherQuickResult(LauncherQuickKind.QuickPath, full, full, IsFolder: false);
        return null;
    }

    public static bool TryEvaluateMath(string raw, out string normalizedExpression, out string formattedResult)
    {
        normalizedExpression = "";
        formattedResult = "";
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 128) return false;

        var expr = raw.Trim();
        bool explicitEquals = expr.StartsWith('=');
        if (explicitEquals) expr = expr[1..].Trim();
        if (expr.Length == 0) return false;
        if (!explicitEquals && IsoDatePattern().IsMatch(expr)) return false;

        expr = expr.Replace('×', '*').Replace('÷', '/').Replace('（', '(').Replace('）', ')');

        bool hasOperator = false;
        bool hasDigit = false;
        foreach (var ch in expr)
        {
            if (char.IsAsciiDigit(ch)) { hasDigit = true; continue; }
            if (ch is '+' or '-' or '*' or '/' or '%' or '^') { hasOperator = true; continue; }
            if (ch is '.' or '(' or ')' or ' ' or '\t' or ',') continue;
            return false;
        }
        if (!hasDigit || (!hasOperator && !explicitEquals)) return false;

        // Strip thousand-separator commas only when surrounded by digits (e.g. 1,000+500).
        var clean = expr.Replace(",", "");
        var parser = new MathParser(clean);
        if (!parser.TryParse(out var value)) return false;

        formattedResult = FormatValue(value);
        if (formattedResult.Length == 0) return false;
        normalizedExpression = expr;
        return true;
    }

    private static string FormatValue(MathNumber number)
    {
        if (number.IsDecimal)
        {
            var dec = number.DecimalValue;
            if (dec == 0m) return "0";
            // Remove trailing fractional zeros cleanly
            var text = dec.ToString("0.##########", CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }

        var d = number.DoubleValue;
        if (!double.IsFinite(d)) return "";
        if (Math.Abs(d) < 1e-12) return "0";
        if (Math.Abs(d) >= 1e15 || (Math.Abs(d) > 0 && Math.Abs(d) < 1e-7))
            return d.ToString("G10", CultureInfo.InvariantCulture);
        var rounded = Math.Round(d, 10, MidpointRounding.AwayFromZero);
        var str = rounded.ToString("0.##########", CultureInfo.InvariantCulture);
        return str == "-0" ? "0" : str;
    }

    private readonly struct MathNumber
    {
        public readonly bool IsDecimal;
        public readonly decimal DecimalValue;
        public readonly double DoubleValue;

        private MathNumber(decimal value) { IsDecimal = true; DecimalValue = value; DoubleValue = (double)value; }
        private MathNumber(double value) { IsDecimal = false; DecimalValue = 0m; DoubleValue = value; }

        public static MathNumber FromDecimal(decimal value) => new(value);
        public static MathNumber FromDouble(double value) => new(value);

        public static bool TryNegate(MathNumber a, out MathNumber result)
        {
            if (a.IsDecimal) { result = FromDecimal(-a.DecimalValue); return true; }
            result = FromDouble(-a.DoubleValue);
            return double.IsFinite(result.DoubleValue);
        }

        public static bool TryAdd(MathNumber a, MathNumber b, out MathNumber result)
        {
            if (a.IsDecimal && b.IsDecimal)
            {
                try { result = FromDecimal(a.DecimalValue + b.DecimalValue); return true; }
                catch (OverflowException) { }
            }
            var d = a.DoubleValue + b.DoubleValue;
            result = FromDouble(d);
            return double.IsFinite(d);
        }

        public static bool TrySub(MathNumber a, MathNumber b, out MathNumber result)
        {
            if (a.IsDecimal && b.IsDecimal)
            {
                try { result = FromDecimal(a.DecimalValue - b.DecimalValue); return true; }
                catch (OverflowException) { }
            }
            var d = a.DoubleValue - b.DoubleValue;
            result = FromDouble(d);
            return double.IsFinite(d);
        }

        public static bool TryMul(MathNumber a, MathNumber b, out MathNumber result)
        {
            if (a.IsDecimal && b.IsDecimal)
            {
                try { result = FromDecimal(a.DecimalValue * b.DecimalValue); return true; }
                catch (OverflowException) { }
            }
            var d = a.DoubleValue * b.DoubleValue;
            result = FromDouble(d);
            return double.IsFinite(d);
        }

        public static bool TryDiv(MathNumber a, MathNumber b, out MathNumber result)
        {
            if ((b.IsDecimal && b.DecimalValue == 0m) || (!b.IsDecimal && b.DoubleValue == 0d))
            {
                result = default;
                return false;
            }
            if (a.IsDecimal && b.IsDecimal)
            {
                try { result = FromDecimal(a.DecimalValue / b.DecimalValue); return true; }
                catch (OverflowException) { }
            }
            var d = a.DoubleValue / b.DoubleValue;
            result = FromDouble(d);
            return double.IsFinite(d);
        }

        public static bool TryMod(MathNumber a, MathNumber b, out MathNumber result)
        {
            if ((b.IsDecimal && b.DecimalValue == 0m) || (!b.IsDecimal && b.DoubleValue == 0d))
            {
                result = default;
                return false;
            }
            if (a.IsDecimal && b.IsDecimal)
            {
                try { result = FromDecimal(a.DecimalValue % b.DecimalValue); return true; }
                catch (OverflowException) { }
            }
            var d = a.DoubleValue % b.DoubleValue;
            result = FromDouble(d);
            return double.IsFinite(d);
        }

        public static bool TryPow(MathNumber a, MathNumber b, out MathNumber result)
        {
            var d = Math.Pow(a.DoubleValue, b.DoubleValue);
            if (!double.IsFinite(d)) { result = default; return false; }
            if (a.IsDecimal && b.IsDecimal && b.DecimalValue >= 0m && b.DecimalValue <= 16m && decimal.Truncate(b.DecimalValue) == b.DecimalValue)
            {
                try
                {
                    decimal acc = 1m;
                    int exp = (int)b.DecimalValue;
                    for (int i = 0; i < exp; i++) acc *= a.DecimalValue;
                    result = FromDecimal(acc);
                    return true;
                }
                catch (OverflowException) { }
            }
            result = FromDouble(d);
            return true;
        }
    }

    private struct MathParser(string text)
    {
        private int pos;
        private int depth;

        public bool TryParse(out MathNumber result)
        {
            result = default;
            if (!ParseAddSub(out result)) return false;
            SkipSpaces();
            return pos == text.Length;
        }

        private void SkipSpaces()
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
        }

        private bool ParseAddSub(out MathNumber left)
        {
            if (!ParseMulDiv(out left)) return false;
            while (true)
            {
                SkipSpaces();
                if (pos >= text.Length) return true;
                char op = text[pos];
                if (op is not ('+' or '-')) return true;
                pos++;
                if (!ParseMulDiv(out var right)) return false;
                if (op == '+' ? !MathNumber.TryAdd(left, right, out left) : !MathNumber.TrySub(left, right, out left))
                    return false;
            }
        }

        private bool ParseMulDiv(out MathNumber left)
        {
            if (!ParsePower(out left)) return false;
            while (true)
            {
                SkipSpaces();
                if (pos >= text.Length) return true;
                char op = text[pos];
                if (op is not ('*' or '/' or '%')) return true;
                pos++;
                if (!ParsePower(out var right)) return false;
                bool ok = op switch
                {
                    '*' => MathNumber.TryMul(left, right, out left),
                    '/' => MathNumber.TryDiv(left, right, out left),
                    _ => MathNumber.TryMod(left, right, out left)
                };
                if (!ok) return false;
            }
        }

        private bool ParsePower(out MathNumber left)
        {
            if (!ParseUnary(out left)) return false;
            SkipSpaces();
            if (pos < text.Length && text[pos] == '^')
            {
                pos++;
                if (!ParsePower(out var right)) return false;
                return MathNumber.TryPow(left, right, out left);
            }
            return true;
        }

        private bool ParseUnary(out MathNumber value)
        {
            SkipSpaces();
            if (pos < text.Length && text[pos] == '+') { pos++; return ParseUnary(out value); }
            if (pos < text.Length && text[pos] == '-')
            {
                pos++;
                if (!ParseUnary(out var inner)) { value = default; return false; }
                return MathNumber.TryNegate(inner, out value);
            }
            return ParsePrimary(out value);
        }

        private bool ParsePrimary(out MathNumber value)
        {
            value = default;
            SkipSpaces();
            if (pos >= text.Length) return false;

            if (text[pos] == '(')
            {
                if (++depth > 32) return false;
                pos++;
                bool ok = ParseAddSub(out value);
                SkipSpaces();
                depth--;
                if (!ok || pos >= text.Length || text[pos] != ')') return false;
                pos++;
                return true;
            }

            int start = pos;
            bool hasDot = false;
            while (pos < text.Length)
            {
                char ch = text[pos];
                if (char.IsAsciiDigit(ch)) { pos++; continue; }
                if (ch == '.' && !hasDot) { hasDot = true; pos++; continue; }
                break;
            }
            if (pos == start) return false;
            var slice = text.AsSpan(start, pos - start);
            if (slice.Length == 1 && slice[0] == '.') return false;

            if (decimal.TryParse(slice, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var dec))
            {
                value = MathNumber.FromDecimal(dec);
                return true;
            }
            if (double.TryParse(slice, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var dbl) && double.IsFinite(dbl))
            {
                value = MathNumber.FromDouble(dbl);
                return true;
            }
            return false;
        }
    }
}
