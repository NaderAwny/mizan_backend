using System.Globalization;
using Mizan.Core.Time;

namespace Mizan.Core.Text;

/// <summary>
/// تنسيق نصوص الإشعارات والرسائل بمصرية بسيطة، في مكان واحد يستخدمه
/// Core وApplication وInfrastructure: مبلغ بفواصل آلاف + «جنيه»،
/// وتاريخ عربي/نسبي بدل ISO، وعدد أيام بصياغة طبيعية.
/// القاعدة: العنوان = الفعل/الحالة + اسم العميل + المبلغ،
/// والمتن = ليه دلوقتي + سياق من البيانات + خطوة جاية واحدة واضحة.
/// </summary>
public static class NotificationText
{
    private static readonly string[] WeekdayNames =
    {
        "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"
    };

    private static readonly string[] MonthNames =
    {
        "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو",
        "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"
    };

    /// <summary>المبلغ بس بفواصل آلاف ومن غير كسور زائدة: 1500 → «1,500»، و1500.50 → «1,500.5».</summary>
    public static string Amount(decimal amount)
    {
        var rounded = Math.Round(amount, 2);
        return rounded == Math.Truncate(rounded)
            ? rounded.ToString("N0", CultureInfo.InvariantCulture)
            : rounded.ToString("N2", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
    }

    /// <summary>مبلغ كامل للعرض: 1500 → «1,500 جنيه».</summary>
    public static string Money(decimal amount) => $"{Amount(amount)} جنيه";

    /// <summary>عدد أيام بصياغة طبيعية: 1 → «يوم واحد»، 2 → «يومين»، 3 → «3 أيام»، 40 → «40 يوم».</summary>
    public static string Days(int days)
    {
        int n = Math.Abs(days);
        return n switch
        {
            0 => "النهاردة",
            1 => "يوم واحد",
            2 => "يومين",
            <= 10 => $"{n} أيام",
            _ => $"{n} يوم"
        };
    }

    /// <summary>موعد جاي بعد عدد أيام: 1 → «بكرة»، 2 → «بعد يومين»، 3 → «بعد 3 أيام».</summary>
    public static string InDays(int daysUntil)
    {
        return daysUntil switch
        {
            <= 0 => "النهاردة",
            1 => "بكرة",
            _ => $"بعد {Days(daysUntil)}"
        };
    }

    /// <summary>منذ عدد أيام: 1 → «من امبارح»، 2 → «من يومين»، 40 → «من 40 يوم».</summary>
    public static string DaysAgo(int daysAgo)
    {
        return daysAgo switch
        {
            <= 0 => "النهاردة",
            1 => "من امبارح",
            _ => $"من {Days(daysAgo)}"
        };
    }

    /// <summary>
    /// تاريخ عربي مقروء من تاريخ محلي (مصر): «الخميس 18 ديسمبر»،
    /// والسنة بتظهر بس لو مختلفة عن سنة النهاردة.
    /// </summary>
    public static string ArabicDate(DateTime localDate)
        => ArabicDate(localDate, EgyptTime.TodayLocal());

    public static string ArabicDate(DateTime localDate, DateTime todayLocal)
    {
        var date = localDate.Date;
        string text = $"{WeekdayNames[(int)date.DayOfWeek]} {date.Day} {MonthNames[date.Month - 1]}";
        return date.Year == todayLocal.Date.Year ? text : $"{text} {date.Year}";
    }

    /// <summary>
    /// تاريخ نسبي لو قريب، وعربي لو بعيد:
    /// النهاردة/بكرة/امبارح/بعد يومين/من يومين، وغير كده «الخميس 18 ديسمبر».
    /// </summary>
    public static string RelativeDate(DateTime localDate, DateTime todayLocal)
    {
        int diff = (localDate.Date - todayLocal.Date).Days;
        return diff switch
        {
            0 => "النهاردة",
            1 => "بكرة",
            -1 => "امبارح",
            2 => "بعد يومين",
            -2 => "من يومين",
            _ => ArabicDate(localDate, todayLocal)
        };
    }

    /// <summary>
    /// عدد + اسم معدود بصياغة مصرية: Counted(1, "قسط واحد", "قسطين", "أقساط", "قسط")
    /// → «قسط واحد»، و3 → «3 أقساط»، و15 → «15 قسط».
    /// </summary>
    public static string Counted(int count, string one, string two, string few, string many)
    {
        return count switch
        {
            1 => one,
            2 => two,
            >= 3 and <= 10 => $"{count} {few}",
            _ => $"{count} {many}"
        };
    }
}
