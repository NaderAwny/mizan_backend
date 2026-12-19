using System.Text.RegularExpressions;

namespace Mizan.Application.Helpers;

/// <summary>
/// تحقق وتطبيع أرقام الموبايل المصرية: 01[0125] + 8 أرقام (11 رقم).
/// بيقبل صيغ +20 / 0020 / 20 والأرقام العربية (٠١٢٣) والمسافات والشرطات،
/// وبيرجّع الصيغة المحلية الموحدة 01xxxxxxxxx أو null لو الرقم ناقص/غلط.
/// </summary>
public static partial class EgyptianPhone
{
    [GeneratedRegex(@"^01[0125]\d{8}$")]
    private static partial Regex ValidRegex();

    [GeneratedRegex(@"(?:\+?20|0020|0)?1[0125]\d{8}")]
    private static partial Regex CandidateRegex();

    public static string? TryNormalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var digits = ToLatinDigits(raw.Trim());
        var hasPlus = digits.StartsWith('+');
        digits = new string(digits.Where(char.IsDigit).ToArray());

        if (hasPlus || digits.StartsWith("0020", StringComparison.Ordinal))
        {
            // +20xxxxxxxxxx أو 0020xxxxxxxxxx
            if (digits.StartsWith("0020", StringComparison.Ordinal))
                digits = digits[4..];
            else if (digits.StartsWith("20", StringComparison.Ordinal))
                digits = digits[2..];
            else
                return null; // كود دولة تاني غير مصر

            digits = "0" + digits;
        }
        else if (digits.Length == 12 && digits.StartsWith("20", StringComparison.Ordinal))
        {
            digits = "0" + digits[2..];
        }

        return ValidRegex().IsMatch(digits) ? digits : null;
    }

    public static bool IsValid(string? raw) => TryNormalize(raw) != null;

    /// <summary>استخراج أول رقم موبايل مصري صحيح من نص حر (رد صاحب المحل على سؤال الرقم).</summary>
    public static string? ExtractFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var latin = ToLatinDigits(text);
        foreach (Match match in CandidateRegex().Matches(latin))
        {
            var normalized = TryNormalize(match.Value);
            if (normalized != null)
                return normalized;
        }

        return null;
    }

    public static string ToLatinDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            // ٠-٩ (U+0660..) و ۰-۹ (U+06F0..)
            if (chars[i] >= '٠' && chars[i] <= '٩')
                chars[i] = (char)('0' + (chars[i] - '٠'));
            else if (chars[i] >= '۰' && chars[i] <= '۹')
                chars[i] = (char)('0' + (chars[i] - '۰'));
        }

        return new string(chars);
    }
}
