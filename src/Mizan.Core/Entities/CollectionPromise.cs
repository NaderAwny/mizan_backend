using Mizan.Core.Enums;
using Mizan.Core.Exceptions;

namespace Mizan.Core.Entities;

/// <summary>وعد سداد سجّله وكيل التحصيل (أو صاحب المحل) من عميل متأخر.</summary>
public class CollectionPromise
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid? ContactId { get; private set; }
    public string ContactName { get; private set; } = string.Empty;
    public string? PhoneNumber { get; private set; }
    public Guid? InstallmentId { get; private set; }
    public decimal Amount { get; private set; }
    public DateTime PromisedDate { get; private set; }
    public CollectionPromiseStatus Status { get; private set; } = CollectionPromiseStatus.Pending;
    public string? Note { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }
    public Contact? Contact { get; private set; }
    public Installment? Installment { get; private set; }

    private CollectionPromise() { } // Required for EF Core

    public static CollectionPromise Create(
        Guid ownerUserId,
        Guid? contactId,
        string contactName,
        string? phoneNumber,
        Guid? installmentId,
        decimal amount,
        DateTime promisedDate,
        string? note)
    {
        if (ownerUserId == Guid.Empty)
            throw new DomainException("معرف المستخدم غير صالح");

        if (string.IsNullOrWhiteSpace(contactName))
            throw new DomainException("اسم العميل مطلوب لتسجيل الوعد");

        if (amount <= 0m)
            throw new DomainException("مبلغ الوعد لازم يكون أكبر من صفر");

        var now = DateTime.UtcNow;
        return new CollectionPromise
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            ContactId = contactId,
            ContactName = contactName.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim(),
            InstallmentId = installmentId,
            Amount = amount,
            PromisedDate = promisedDate.Date,
            Status = CollectionPromiseStatus.Pending,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void SetStatus(CollectionPromiseStatus status)
    {
        Status = status;
        UpdatedAt = DateTime.UtcNow;
    }
}
