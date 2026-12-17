using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Xunit;

namespace Mizan.UnitTests.Core;

public class NotificationTests
{
    [Fact]
    public void CreateInstallmentReminder_WhenDaysUntilDueGreaterThanZero_ProducesCorrectArabicText()
    {
        // Arrange
        Guid ownerUserId = Guid.NewGuid();
        Guid transactionId = Guid.NewGuid();
        Guid installmentId = Guid.NewGuid();
        string contactName = "أحمد";
        decimal amount = 1500m;
        var dueDate = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        int daysUntilDue = 2;

        // Act
        var notification = Notification.CreateInstallmentReminder(
            ownerUserId, transactionId, installmentId, contactName, amount, dueDate, daysUntilDue);

        // Assert
        Assert.Equal(ownerUserId, notification.OwnerUserId);
        Assert.Equal(NotificationType.InstallmentReminder, notification.Type);
        Assert.Equal(transactionId, notification.TransactionId);
        Assert.Equal(installmentId, notification.InstallmentId);
        Assert.False(notification.IsRead);
        Assert.Equal("أحمد عنده قسط 1,500 جنيه بعد يومين", notification.Title);
        Assert.Contains("الأحد 20 ديسمبر", notification.Message);
        Assert.Contains("ابعت تذكير واتساب لأحمد", notification.Message);
        Assert.DoesNotContain("2026-12-20", notification.Message);
        Assert.DoesNotContain("للطرف", notification.Message);
    }

    [Fact]
    public void CreateInstallmentReminder_WhenDaysUntilDueIsZero_ProducesDueTodayArabicText()
    {
        // Arrange
        Guid ownerUserId = Guid.NewGuid();
        Guid transactionId = Guid.NewGuid();
        Guid installmentId = Guid.NewGuid();
        string contactName = "محمود علي";
        decimal amount = 2000m;
        var dueDate = DateTime.UtcNow.Date;
        int daysUntilDue = 0;

        // Act
        var notification = Notification.CreateInstallmentReminder(
            ownerUserId, transactionId, installmentId, contactName, amount, dueDate, daysUntilDue);

        // Assert
        Assert.Equal("محمود علي عنده قسط 2,000 جنيه النهاردة", notification.Title);
        Assert.Contains("الاستحقاق النهاردة", notification.Message);
        Assert.Contains("ابعت تذكير واتساب لمحمود علي", notification.Message);
    }

    [Fact]
    public void MarkAsRead_SetsIsReadToTrue()
    {
        // Arrange
        var notification = Notification.CreateInstallmentReminder(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "عميل", 100m, DateTime.UtcNow.Date, 1);

        // Act
        notification.MarkAsRead();

        // Assert
        Assert.True(notification.IsRead);
    }

    [Fact]
    public void CreateInstallmentReminderForContact_ShouldCreateNotificationWithCorrectType()
    {
        var ownerUserId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var installmentId = Guid.NewGuid();
        var shopOwnerName = "نادر";
        var amount = 500m;
        var dueDate = DateTime.UtcNow;

        var notification = Notification.CreateInstallmentReminderForContact(
            ownerUserId: ownerUserId,
            transactionId: transactionId,
            installmentId: installmentId,
            shopOwnerName: shopOwnerName,
            amount: amount,
            dueDate: dueDate);

        Assert.Equal(NotificationType.InstallmentReminderToContact, notification.Type);
        Assert.Equal(ownerUserId, notification.OwnerUserId);
        Assert.Equal("قسطك لنادر 500 جنيه النهاردة", notification.Title);
        Assert.Contains("تأكيد الدفع", notification.Message);
        Assert.False(notification.IsRead);
    }

    [Fact]
    public void CreateInstallmentReminderForContact_ShouldContainDateLabel_WhenDueDateInFuture()
    {
        var futureDate = DateTime.UtcNow.AddDays(5);
        var notification = Notification.CreateInstallmentReminderForContact(
            Guid.NewGuid(), null, null, "محمد", 1000m, futureDate);

        Assert.Equal(NotificationType.InstallmentReminderToContact, notification.Type);
        Assert.Equal("قسطك لمحمد 1,000 جنيه بعد 5 أيام", notification.Title);
        Assert.DoesNotContain(futureDate.ToString("yyyy/MM/dd"), notification.Message);
        Assert.DoesNotContain(futureDate.ToString("yyyy-MM-dd"), notification.Message);
    }

    [Fact]
    public void CreateInstallmentReminder_WhenOverdue_TitleHasNameDaysAndAmount()
    {
        var notification = Notification.CreateInstallmentReminder(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "أحمد", 1500m,
            new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), -3);

        Assert.Equal("أحمد متأخر 3 أيام عن 1,500 جنيه", notification.Title);
        Assert.Contains("كان مستحق الاثنين 14 ديسمبر", notification.Message);
        Assert.Contains("ابعت تذكير واتساب لأحمد النهاردة", notification.Message);
    }

    [Fact]
    public void CreateWhatsAppReply_TitleHasNameAndAmount_MessageAsksToRecordManually()
    {
        var notification = Notification.CreateWhatsAppReply(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "أحمد", "دفعت القسط", 1500m);

        Assert.Equal("أحمد رد على تذكير قسط 1,500 جنيه", notification.Title);
        Assert.Contains("دفعت القسط", notification.Message);
        Assert.Contains("ما اتسجلش تلقائياً", notification.Message);
    }
}
