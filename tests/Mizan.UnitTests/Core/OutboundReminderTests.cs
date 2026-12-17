using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Xunit;

namespace Mizan.UnitTests.Core;

public class OutboundReminderTests
{
    private static OutboundReminder CreateReminder() => OutboundReminder.Create(
        ownerUserId: Guid.NewGuid(),
        shopId: Guid.NewGuid(),
        contactId: Guid.NewGuid(),
        installmentId: Guid.NewGuid(),
        channel: ReminderChannel.WhatsAppManual,
        stage: "due_today",
        messageText: "أهلاً أحمد، قسطك مستحق النهاردة.");

    [Fact]
    public void Create_WithValidData_StartsQueued()
    {
        var reminder = CreateReminder();

        Assert.Equal(OutboundReminderStatus.Queued, reminder.Status);
        Assert.Null(reminder.SentAt);
        Assert.NotEqual(Guid.Empty, reminder.Id);
    }

    [Fact]
    public void Create_WithEmptyStage_ShouldThrowDomainException()
    {
        Assert.Throws<DomainException>(() => OutboundReminder.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ReminderChannel.WhatsAppManual, " ", "رسالة"));
    }

    [Fact]
    public void MarkSent_FromQueued_SetsSentAndSentAt()
    {
        var reminder = CreateReminder();
        var sentAt = DateTime.UtcNow.AddDays(-1);

        reminder.MarkSent(sentAt);

        Assert.Equal(OutboundReminderStatus.Sent, reminder.Status);
        Assert.Equal(sentAt, reminder.SentAt);
    }

    [Fact]
    public void MarkSent_Twice_ShouldThrowDomainException()
    {
        var reminder = CreateReminder();
        reminder.MarkSent();

        Assert.Throws<DomainException>(() => reminder.MarkSent());
    }

    [Fact]
    public void Skip_FromQueued_SetsSkippedAndReason()
    {
        var reminder = CreateReminder();

        reminder.Skip("  العميل وعد يدفع بكرة  ");

        Assert.Equal(OutboundReminderStatus.Skipped, reminder.Status);
        Assert.Equal("العميل وعد يدفع بكرة", reminder.SkipReason);
    }

    [Fact]
    public void Cancel_AfterSent_ShouldThrowDomainException()
    {
        var reminder = CreateReminder();
        reminder.MarkSent();

        Assert.Throws<DomainException>(() => reminder.Cancel());
    }

    [Fact]
    public void Contact_SetWhatsAppOptIn_TogglesFlagAndTimestamp()
    {
        var contact = Contact.Create(Guid.NewGuid(), "أحمد محمد", "01012345678", null);
        Assert.False(contact.WhatsAppOptIn);
        Assert.Null(contact.WhatsAppOptInAt);

        contact.SetWhatsAppOptIn(true);
        Assert.True(contact.WhatsAppOptIn);
        Assert.NotNull(contact.WhatsAppOptInAt);

        contact.SetWhatsAppOptIn(false);
        Assert.False(contact.WhatsAppOptIn);
        Assert.Null(contact.WhatsAppOptInAt);
    }

    [Fact]
    public void Transaction_Create_DefaultsSourceToManual()
    {
        var transaction = Transaction.Create(
            ownerUserId: Guid.NewGuid(),
            contactId: null,
            type: TransactionType.Sale,
            amount: 1000m,
            transactionDate: DateTime.UtcNow.Date,
            partyName: "أحمد محمد");

        Assert.Equal(TransactionSource.Manual, transaction.Source);
    }
}
