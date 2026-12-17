using Mizan.Application.DTOs.Reminders;
using Mizan.Application.Services;
using Mizan.Core.Text;
using Mizan.Core.Time;
using Xunit;

namespace Mizan.UnitTests.Core;

/// <summary>
/// صياغات الإشعارات والرسائل: مبلغ بفواصل آلاف + جنيه، تاريخ عربي/نسبي،
/// عنوان فيه الاسم والمبلغ، ومتن فيه خطوة جاية واحدة واضحة.
/// </summary>
public class NotificationTextTests
{
    [Theory]
    [InlineData("1500", "1,500 جنيه")]
    [InlineData("7500", "7,500 جنيه")]
    [InlineData("500", "500 جنيه")]
    [InlineData("1500.50", "1,500.5 جنيه")]
    [InlineData("0", "0 جنيه")]
    public void Money_FormatsThousandsAndCurrency(string amount, string expected)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, NotificationText.Money(value));
    }

    [Theory]
    [InlineData(1, "يوم واحد")]
    [InlineData(2, "يومين")]
    [InlineData(3, "3 أيام")]
    [InlineData(10, "10 أيام")]
    [InlineData(40, "40 يوم")]
    public void Days_UsesNaturalArabic(int days, string expected)
    {
        Assert.Equal(expected, NotificationText.Days(days));
    }

    [Fact]
    public void ArabicDate_UsesWeekdayAndArabicMonth()
    {
        var today = new DateTime(2026, 12, 17);
        var due = new DateTime(2026, 12, 18);

        Assert.Equal("الجمعة 18 ديسمبر", NotificationText.ArabicDate(due, today));
        Assert.Equal("بكرة", NotificationText.RelativeDate(due, today));
        Assert.Equal("النهاردة", NotificationText.RelativeDate(today, today));
        Assert.Equal("امبارح", NotificationText.RelativeDate(today.AddDays(-1), today));
    }

    [Theory]
    [InlineData(ReminderQueueService.StageUpcoming, 2, "مستحق بعد يومين")]
    [InlineData(ReminderQueueService.StageDueToday, 0, "مستحق النهاردة")]
    [InlineData(ReminderQueueService.StageOverdue, -3, "متأخر 3 أيام")]
    [InlineData(ReminderQueueService.StageEscalated, -10, "متأخر 10 أيام")]
    public void BuildMessage_EachStageHasAmountArabicDateAndPaymentStep(
        string stage, int daysFromToday, string expectedPhrase)
    {
        var dueLocal = EgyptTime.TodayLocal().AddDays(daysFromToday);

        var message = ReminderQueueService.BuildMessage("أحمد", 1500m, dueLocal, stage);

        Assert.Contains("أهلاً أحمد", message);
        Assert.Contains("1,500 جنيه", message);
        Assert.Contains(expectedPhrase, message);
        Assert.Contains(NotificationText.ArabicDate(dueLocal), message);
        Assert.Contains("تأكيد", message);
        Assert.DoesNotContain(dueLocal.ToString("yyyy-MM-dd"), message);
    }

    [Fact]
    public void BuildBriefing_StartsWithTodayCollectionTotalAndFirstName()
    {
        var today = new DateTime(2026, 12, 17);
        var items = new List<ReminderQueueItemResponse>
        {
            new() { ContactName = "أحمد", Amount = 5000m, Stage = ReminderQueueService.StageDueToday, DueDate = today },
            new() { ContactName = "محمود", Amount = 2500m, Stage = ReminderQueueService.StageDueToday, DueDate = today },
            new() { ContactName = "سعيد", Amount = 1000m, Stage = ReminderQueueService.StageOverdue, DaysOverdue = 4, DueDate = today.AddDays(-4) }
        };

        var (title, message) = MorningBriefingService.BuildBriefing(
            items, collectedYesterdayAmount: 3000m, anomalies: new List<AnomalyResponse>(), todayLocal: today);

        Assert.Equal("النهاردة عندك 7,500 جنيه تحصيل", title);
        Assert.StartsWith("ابدأ بأحمد (5,000 جنيه)", message);
        Assert.Contains("المتأخر الأهم سعيد: 1,000 جنيه متأخر 4 أيام", message);
        Assert.Contains("3 رسائل واتساب جاهزة", message);
        Assert.Contains("امبارح اتحصّل 3,000 جنيه", message);
    }

    [Fact]
    public void BuildBriefing_NoCollectionToday_SaysSoAndPointsAtOverdue()
    {
        var today = new DateTime(2026, 12, 17);
        var items = new List<ReminderQueueItemResponse>
        {
            new() { ContactName = "سعيد", Amount = 1000m, Stage = ReminderQueueService.StageEscalated, DaysOverdue = 9, DueDate = today.AddDays(-9) }
        };

        var (title, message) = MorningBriefingService.BuildBriefing(
            items, collectedYesterdayAmount: 0m, anomalies: new List<AnomalyResponse>(), todayLocal: today);

        Assert.Equal("مفيش تحصيل النهاردة، وعندك 1,000 جنيه متأخرة", title);
        Assert.Contains("المتأخر الأهم سعيد: 1,000 جنيه متأخر 9 أيام", message);
        Assert.Contains("رسالة واتساب واحدة جاهزة", message);
    }

    [Fact]
    public void BuildBriefing_OnlyUpcoming_NamesNearestInstallment()
    {
        var today = new DateTime(2026, 12, 17);
        var items = new List<ReminderQueueItemResponse>
        {
            new()
            {
                ContactName = "أحمد",
                Amount = 1500m,
                Stage = ReminderQueueService.StageUpcoming,
                DueDate = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc)
            }
        };

        var (title, message) = MorningBriefingService.BuildBriefing(
            items, collectedYesterdayAmount: 0m, anomalies: new List<AnomalyResponse>(), todayLocal: today);

        Assert.Equal("مفيش تحصيل النهاردة", title);
        Assert.Contains("أقرب قسط جاي أحمد 1,500 جنيه بعد يومين (السبت 19 ديسمبر)", message);
    }
}
