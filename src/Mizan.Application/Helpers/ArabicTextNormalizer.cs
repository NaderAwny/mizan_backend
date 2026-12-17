using System.Text.RegularExpressions;
using Mizan.Application.DTOs.Assistant;

namespace Mizan.Application.Helpers;

public static class ArabicTextNormalizer
{
    private static readonly Regex TashkeelRegex = new(@"[\u064B-\u0652\u0640]", RegexOptions.Compiled);

    /// <summary>
    /// تطبيع أساسي: إزالة التشكيل، توحيد الألف، التاء المربوطة، الياء.
    /// </summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var text = input.Trim();

        // 1. Remove tashkeel and tatweel
        text = TashkeelRegex.Replace(text, string.Empty);

        // 2. Normalize Alef
        text = text.Replace('أ', 'ا')
                   .Replace('إ', 'ا')
                   .Replace('آ', 'ا')
                   .Replace('ٱ', 'ا');

        // 3. Normalize Taa Marbuta to Haa
        text = text.Replace('ة', 'ه');

        // 4. Normalize Alef Maqsura to Yaa
        text = text.Replace('ى', 'ي');

        // 5. Replace multiple whitespaces with single space
        text = Regex.Replace(text, @"\s+", " ").Trim();

        return text.ToLowerInvariant();
    }

    /// <summary>
    /// تطبيع للبحث: يطبّق التطبيع الأساسي ويجرّد «ال» التعريف من الكلمات للمقارنة.
    /// </summary>
    public static string StripDefiniteArticle(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            var word = words[i];
            // تجريد "ال" إذا كانت الكلمة أطول من 3 حروف بعد الحذف
            if (word.StartsWith("ال") && word.Length > 4)
            {
                words[i] = word.Substring(2);
            }
        }
        return string.Join(" ", words);
    }

    /// <summary>
    /// حساب مسافة Levenshtein بين نصين.
    /// </summary>
    public static int LevenshteinDistance(string s, string t)
    {
        if (string.IsNullOrEmpty(s)) return t?.Length ?? 0;
        if (string.IsNullOrEmpty(t)) return s.Length;

        int n = s.Length;
        int m = t.Length;
        var d = new int[n + 1, m + 1];

        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;

        for (int j = 1; j <= m; j++)
        {
            for (int i = 1; i <= n; i++)
            {
                int cost = (s[i - 1] == t[j - 1]) ? 0 : 1;
                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);
            }
        }

        return d[n, m];
    }

    /// <summary>
    /// حساب نسبة التشابه بين 0.0 و 1.0.
    /// </summary>
    public static double Similarity(string s1, string s2)
    {
        if (string.IsNullOrEmpty(s1) && string.IsNullOrEmpty(s2)) return 1.0;
        if (string.IsNullOrEmpty(s1) || string.IsNullOrEmpty(s2)) return 0.0;

        int maxLen = Math.Max(s1.Length, s2.Length);
        if (maxLen == 0) return 1.0;

        int dist = LevenshteinDistance(s1, s2);
        return 1.0 - ((double)dist / maxLen);
    }

    /// <summary>
    /// مطابقة الاسم مع قائمة جهات الاتصال بترتيب:
    /// 1. Exact Match بعد التطبيع.
    /// 2. Exact Match بعد تجريد «ال».
    /// 3. Contains Match (اسم العميل يحتوي الاسم المطلوب أو العكس).
    /// 4. Fuzzy Match (تقارب بأقل عدد تعديلات).
    /// </summary>
    public static MatchResult MatchContact(string? queryName, IEnumerable<ContactLookupDto> contacts)
    {
        if (string.IsNullOrWhiteSpace(queryName))
            return new MatchResult();

        var normQuery = Normalize(queryName);
        var strippedQuery = StripDefiniteArticle(normQuery);

        var list = contacts.ToList();
        if (list.Count == 0)
            return new MatchResult();

        // 1. Exact Match
        var exact = list.Where(c => Normalize(c.Name) == normQuery).ToList();
        if (exact.Count == 1)
            return new MatchResult { MatchedContact = exact[0], IsExact = true };
        if (exact.Count > 1)
            return new MatchResult { AmbiguousMatches = exact };

        // 2. Exact Match without "ال"
        var strippedExact = list.Where(c => StripDefiniteArticle(Normalize(c.Name)) == strippedQuery).ToList();
        if (strippedExact.Count == 1)
            return new MatchResult { MatchedContact = strippedExact[0], IsExact = true };
        if (strippedExact.Count > 1)
            return new MatchResult { AmbiguousMatches = strippedExact };

        // 3. Contains Match (query is part of contact name or contact name is part of query)
        var contains = list.Where(c =>
        {
            var normName = Normalize(c.Name);
            var strippedName = StripDefiniteArticle(normName);
            return normName.Contains(normQuery) || normQuery.Contains(normName) ||
                   strippedName.Contains(strippedQuery) || strippedQuery.Contains(strippedName);
        }).ToList();

        if (contains.Count == 1)
            return new MatchResult { MatchedContact = contains[0], IsExact = false };
        if (contains.Count > 1)
            return new MatchResult { AmbiguousMatches = contains };

        // 4. Fuzzy Match
        var scored = list.Select(c =>
        {
            var normName = Normalize(c.Name);
            var sim1 = Similarity(normName, normQuery);
            var sim2 = Similarity(StripDefiniteArticle(normName), strippedQuery);
            return new { Contact = c, Score = Math.Max(sim1, sim2) };
        })
        .Where(x => x.Score >= 0.70)
        .OrderByDescending(x => x.Score)
        .ToList();

        if (scored.Count == 1)
            return new MatchResult { MatchedContact = scored[0].Contact, IsExact = false };

        if (scored.Count > 1)
        {
            // If top score is clearly better than second (> 0.15 difference)
            if (scored[0].Score - scored[1].Score > 0.15 && scored[0].Score >= 0.85)
                return new MatchResult { MatchedContact = scored[0].Contact, IsExact = false };

            return new MatchResult { AmbiguousMatches = scored.Select(s => s.Contact).Take(5).ToList() };
        }

        return new MatchResult();
    }
}

public class MatchResult
{
    public ContactLookupDto? MatchedContact { get; set; }
    public List<ContactLookupDto> AmbiguousMatches { get; set; } = new();
    public bool IsExact { get; set; }
    public bool HasMatch => MatchedContact != null;
    public bool IsAmbiguous => AmbiguousMatches.Count > 1;
}
