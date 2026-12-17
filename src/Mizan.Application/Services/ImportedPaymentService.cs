using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Mizan.Application.DTOs.ImportedPayments;
using Mizan.Application.DTOs.Transactions;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Text;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public class ImportedPaymentService : IImportedPaymentService
{
    // نافذة البصمة لما مفيش رقم مرجعي: نفس التحويل لو اتلقط مرتين بيكون في نفس الدقائق.
    private static readonly TimeSpan FingerprintWindow = TimeSpan.FromMinutes(10);

    private readonly IUnitOfWork _unitOfWork;
    private readonly ITransactionService _transactionService;
    private readonly ILogger<ImportedPaymentService> _logger;

    public ImportedPaymentService(
        IUnitOfWork unitOfWork,
        ITransactionService transactionService,
        ILogger<ImportedPaymentService> logger)
    {
        _unitOfWork = unitOfWork;
        _transactionService = transactionService;
        _logger = logger;
    }

    public async Task<ImportedPaymentItemResponse> CreateAsync(
        Guid ownerUserId,
        CreateImportedPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var externalReference = string.IsNullOrWhiteSpace(request.ExternalReference)
            ? null
            : request.ExternalReference.Trim();

        // منع التكرار: نفس الرقم المرجعي لنفس المالك يرجع الحدث الموجود (idempotent).
        if (externalReference != null)
        {
            var existing = await _unitOfWork.ImportedPaymentEvents
                .GetByExternalReferenceAsync(ownerUserId, externalReference, cancellationToken);
            if (existing != null)
                return await MapWithSuggestionAsync(ownerUserId, existing, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(request.SenderPhone))
        {
            // من غير مرجع: بصمة محافظة (مصدر + مبلغ + اتجاه + رقم مرسل + وقت قريب).
            var occurredAtUtc = request.OccurredAt.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(request.OccurredAt, DateTimeKind.Utc)
                : request.OccurredAt.ToUniversalTime();
            var duplicate = await _unitOfWork.ImportedPaymentEvents.GetByFingerprintAsync(
                ownerUserId,
                request.Provider,
                request.Amount,
                request.Direction,
                request.SenderPhone.Trim(),
                occurredAtUtc - FingerprintWindow,
                occurredAtUtc + FingerprintWindow,
                cancellationToken);
            if (duplicate != null)
                return await MapWithSuggestionAsync(ownerUserId, duplicate, cancellationToken);
        }

        var paymentEvent = ImportedPaymentEvent.Create(
            ownerUserId,
            request.Provider,
            request.Amount,
            request.Direction,
            request.OccurredAt,
            request.SenderName,
            request.SenderPhone,
            externalReference,
            request.Confidence);

        await _unitOfWork.ImportedPaymentEvents.AddAsync(paymentEvent, cancellationToken);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (externalReference != null)
        {
            // سباق طلبين بنفس المرجع: الـ unique index رفض التاني، نرجع الموجود بدل خطأ.
            _logger.LogWarning(ex,
                "Duplicate imported payment reference {ExternalReference} for owner {OwnerUserId}; returning existing event.",
                externalReference, ownerUserId);

            var existing = await _unitOfWork.ImportedPaymentEvents
                .GetByExternalReferenceAsync(ownerUserId, externalReference, cancellationToken);
            if (existing != null)
                return await MapWithSuggestionAsync(ownerUserId, existing, cancellationToken);

            throw;
        }

        return await MapWithSuggestionAsync(ownerUserId, paymentEvent, cancellationToken);
    }

    public async Task<ImportedPaymentListResponse> GetListAsync(
        Guid ownerUserId,
        string? status,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        ImportedPaymentStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ImportedPaymentStatus>(status.Trim(), ignoreCase: true, out var value)
                || !Enum.IsDefined(value))
            {
                throw new DomainException("حالة غير صالحة. القيم المتاحة: pending, confirmed, ignored");
            }

            parsedStatus = value;
        }

        var safePage = page < 1 ? 1 : page;
        var safePageSize = pageSize < 1 ? 50 : Math.Min(pageSize, 100);

        var (items, totalCount) = await _unitOfWork.ImportedPaymentEvents.GetPagedByOwnerAsync(
            ownerUserId, parsedStatus, safePage, safePageSize, cancellationToken);

        var responses = new List<ImportedPaymentItemResponse>();
        foreach (var item in items)
        {
            responses.Add(item.Status == ImportedPaymentStatus.Pending
                ? await MapWithSuggestionAsync(ownerUserId, item, cancellationToken)
                : Map(item));
        }

        return new ImportedPaymentListResponse
        {
            Items = responses,
            TotalCount = totalCount
        };
    }

    public async Task<ImportedPaymentActionResponse> ConfirmAsync(
        Guid ownerUserId,
        Guid id,
        ConfirmImportedPaymentRequest? request,
        CancellationToken cancellationToken = default)
    {
        var paymentEvent = await _unitOfWork.ImportedPaymentEvents
            .GetByIdAsync(id, ownerUserId, cancellationToken);
        if (paymentEvent == null)
            throw new NotFoundException("Imported payment not found");

        // تأكيد مكرر: نفس النتيجة من غير تسجيل مزدوج.
        if (paymentEvent.Status == ImportedPaymentStatus.Confirmed)
            return MapAction(paymentEvent);

        if (paymentEvent.Status == ImportedPaymentStatus.Ignored)
            throw new DomainException("لا يمكن تأكيد عملية تم تجاهلها");

        var contactId = request?.ContactId ?? paymentEvent.ContactId;
        var installmentId = request?.InstallmentId ?? paymentEvent.InstallmentId;

        // التحقق من ملكية العميل قبل أي تسجيل.
        Contact? contact = null;
        if (contactId.HasValue && contactId.Value != Guid.Empty)
        {
            contact = await _unitOfWork.Contacts.GetByIdAsync(contactId.Value, ownerUserId, cancellationToken);
            if (contact == null)
                throw new NotFoundException("Contact not found");
        }
        else
        {
            contactId = null;
        }

        // التحقق من ملكية القسط وحالته ومبلغه قبل إنشاء أي معاملة.
        Installment? installment = null;
        if (installmentId.HasValue && installmentId.Value != Guid.Empty)
        {
            installment = await _unitOfWork.Installments.GetByIdAsync(installmentId.Value, cancellationToken);
            if (installment == null)
                throw new NotFoundException("Installment not found");

            var installmentTransaction = await _unitOfWork.Transactions
                .GetByIdAsync(installment.TransactionId, ownerUserId, cancellationToken);
            if (installmentTransaction == null)
                throw new NotFoundException("Installment not found");

            if (installment.Status == InstallmentStatus.Voided)
                throw new DomainException("لا يمكن دفع قسط ملغي");

            if (installment.Status == InstallmentStatus.Paid && !paymentEvent.TransactionId.HasValue)
                throw new DomainException("القسط مدفوع بالفعل");

            if (installment.Amount != paymentEvent.Amount)
                throw new DomainException("مبلغ التحويل لا يساوي مبلغ القسط");

            if (contactId.HasValue
                && installmentTransaction.ContactId.HasValue
                && installmentTransaction.ContactId.Value != contactId.Value)
            {
                throw new DomainException("القسط لا يخص العميل المحدد");
            }

            contactId ??= installmentTransaction.ContactId;
            if (contact == null && contactId.HasValue)
                contact = await _unitOfWork.Contacts.GetByIdAsync(contactId.Value, ownerUserId, cancellationToken);
        }
        else
        {
            installmentId = null;
        }

        // تسجيل المعاملة مرة واحدة بس بمسار إنشاء المعاملات الحالي (قواعد العميل/المحل كما هي).
        if (!paymentEvent.TransactionId.HasValue)
        {
            var partyName = contact?.Name
                ?? paymentEvent.SenderName
                ?? (paymentEvent.Direction == ImportedPaymentDirection.Incoming ? "تحويل وارد" : "تحويل صادر");

            var transactionRequest = new CreateTransactionRequest
            {
                ContactId = contactId,
                PartyName = partyName,
                Type = ResolveTransactionType(paymentEvent.Direction, installmentId.HasValue),
                Amount = paymentEvent.Amount,
                PaymentMethod = ResolvePaymentMethod(paymentEvent.Provider),
                Source = TransactionSource.NotificationImport,
                ExternalReference = paymentEvent.ExternalReference,
                TransactionDate = paymentEvent.OccurredAt,
                NoteType = NoteType.Text,
                NoteText = BuildNoteText(paymentEvent)
            };

            var created = await _transactionService.CreateAsync(ownerUserId, transactionRequest, cancellationToken);

            // الربط والحفظ قبل دفع القسط: أي إعادة تأكيد بعد فشل جزئي تكمل من هنا
            // من غير ما تسجل معاملة تانية.
            paymentEvent.LinkTransaction(created.Id, contactId, installmentId);
            _unitOfWork.ImportedPaymentEvents.Update(paymentEvent);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // دفع القسط بمسار الدفع الحالي (لو لسه ما اتدفعش في محاولة سابقة).
        if (installment != null && installment.Status != InstallmentStatus.Paid)
        {
            await _transactionService.MarkInstallmentPaidAsync(ownerUserId, installment.Id, cancellationToken);
        }

        paymentEvent.Confirm();
        _unitOfWork.ImportedPaymentEvents.Update(paymentEvent);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapAction(paymentEvent);
    }

    public async Task<ImportedPaymentActionResponse> IgnoreAsync(
        Guid ownerUserId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var paymentEvent = await _unitOfWork.ImportedPaymentEvents
            .GetByIdAsync(id, ownerUserId, cancellationToken);
        if (paymentEvent == null)
            throw new NotFoundException("Imported payment not found");

        paymentEvent.Ignore();
        _unitOfWork.ImportedPaymentEvents.Update(paymentEvent);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapAction(paymentEvent);
    }

    // ── المطابقة المقترحة (اقتراح فقط، مفيش تأكيد تلقائي) ─────────────────────

    private async Task<ImportedPaymentItemResponse> MapWithSuggestionAsync(
        Guid ownerUserId,
        ImportedPaymentEvent paymentEvent,
        CancellationToken cancellationToken)
    {
        var response = Map(paymentEvent);

        if (paymentEvent.Status != ImportedPaymentStatus.Pending)
            return response;

        var (contacts, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(
            ownerUserId, page: 1, pageSize: 500, searchTerm: null, cancellationToken);

        Contact? suggestedContact = null;
        string? contactReason = null;

        // 1) مطابقة بالتليفون (الأقوى).
        var senderPhone = NormalizePhone(paymentEvent.SenderPhone);
        if (senderPhone != null)
        {
            var phoneMatches = contacts
                .Where(c => NormalizePhone(c.PhoneNumber) == senderPhone)
                .ToList();
            if (phoneMatches.Count == 1)
            {
                suggestedContact = phoneMatches[0];
                contactReason = "رقم المرسل مطابق لرقم العميل";
            }
        }

        // 2) مطابقة بالاسم لو مفيش تليفون أو ما طابقش، وبشرط تكون وحيدة.
        if (suggestedContact == null && !string.IsNullOrWhiteSpace(paymentEvent.SenderName))
        {
            var senderName = NormalizeName(paymentEvent.SenderName);
            var nameMatches = contacts
                .Where(c =>
                {
                    var contactName = NormalizeName(c.Name);
                    return contactName == senderName
                        || contactName.Contains(senderName)
                        || senderName.Contains(contactName);
                })
                .ToList();
            if (nameMatches.Count == 1)
            {
                suggestedContact = nameMatches[0];
                contactReason = "اسم المرسل مطابق لاسم العميل";
            }
        }

        if (suggestedContact == null)
            return response;

        response.SuggestedContactId = suggestedContact.Id;
        response.SuggestedContactName = suggestedContact.Name;
        response.SuggestionReason = contactReason;

        // 3) قسط Pending بنفس المبلغ للعميل المقترح، مستحق قريب أو متأخر.
        var today = EgyptTime.TodayLocal();
        var (_, endUtcExclusive) = EgyptTime.LocalDateRangeToUtc(today, today.AddDays(30));
        var pendingInstallments = await _unitOfWork.Installments.GetPendingByDueRangeAsync(
            DateTime.MinValue, endUtcExclusive, ownerUserId, cancellationToken);

        var installmentMatches = pendingInstallments
            .Where(i => i.Amount == paymentEvent.Amount
                     && i.Transaction != null
                     && i.Transaction.ContactId == suggestedContact.Id)
            .OrderBy(i => i.DueDate)
            .ToList();

        if (installmentMatches.Count >= 1)
        {
            var installment = installmentMatches[0];
            response.SuggestedInstallmentId = installment.Id;
            var dueLocalDate = EgyptTime.ToLocalDate(installment.DueDate);
            response.SuggestionReason = dueLocalDate < today
                ? $"{contactReason}، والمبلغ مطابق لقسط متأخر كان مستحق {NotificationText.ArabicDate(dueLocalDate, today)}"
                : $"{contactReason}، والمبلغ مطابق لقسط مستحق {NotificationText.RelativeDate(dueLocalDate, today)} ({NotificationText.ArabicDate(dueLocalDate, today)})";
        }

        return response;
    }

    private static string? NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return null;

        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length < 10)
            return null;

        // مقارنة بآخر 10 أرقام بتتجاوز كود الدولة (+20) والصفر الأول.
        return digits[^10..];
    }

    private static string NormalizeName(string name)
    {
        return string.Join(' ', name.Trim().ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static TransactionType ResolveTransactionType(
        ImportedPaymentDirection direction,
        bool hasInstallment)
    {
        if (hasInstallment)
        {
            return direction == ImportedPaymentDirection.Incoming
                ? TransactionType.InstallmentCollection
                : TransactionType.InstallmentPayment;
        }

        return direction == ImportedPaymentDirection.Incoming
            ? TransactionType.Sale
            : TransactionType.Purchase;
    }

    private static PaymentMethod ResolvePaymentMethod(ImportedPaymentProvider provider)
    {
        return provider switch
        {
            ImportedPaymentProvider.VodafoneCash => PaymentMethod.VodafoneCash,
            ImportedPaymentProvider.InstaPay => PaymentMethod.InstaPay,
            ImportedPaymentProvider.Card => PaymentMethod.Card,
            ImportedPaymentProvider.Wallet => PaymentMethod.Wallet,
            ImportedPaymentProvider.Bank => PaymentMethod.BankTransfer,
            _ => PaymentMethod.BankTransfer
        };
    }

    private static string BuildNoteText(ImportedPaymentEvent paymentEvent)
    {
        var providerName = paymentEvent.Provider switch
        {
            ImportedPaymentProvider.VodafoneCash => "فودافون كاش",
            ImportedPaymentProvider.InstaPay => "إنستاباي",
            ImportedPaymentProvider.Card => "بطاقة",
            ImportedPaymentProvider.Wallet => "محفظة إلكترونية",
            ImportedPaymentProvider.Bank => "تحويل بنكي",
            _ => paymentEvent.Provider.ToString()
        };

        return paymentEvent.ExternalReference != null
            ? $"مسجل من إشعار {providerName} — مرجع {paymentEvent.ExternalReference}"
            : $"مسجل من إشعار {providerName}";
    }

    private static ImportedPaymentItemResponse Map(ImportedPaymentEvent paymentEvent)
    {
        return new ImportedPaymentItemResponse
        {
            Id = paymentEvent.Id,
            Provider = paymentEvent.Provider,
            Amount = paymentEvent.Amount,
            Direction = paymentEvent.Direction,
            SenderName = paymentEvent.SenderName,
            SenderPhone = paymentEvent.SenderPhone,
            ExternalReference = paymentEvent.ExternalReference,
            OccurredAt = paymentEvent.OccurredAt,
            Status = paymentEvent.Status,
            Confidence = paymentEvent.Confidence
        };
    }

    private static ImportedPaymentActionResponse MapAction(ImportedPaymentEvent paymentEvent)
    {
        return new ImportedPaymentActionResponse
        {
            Id = paymentEvent.Id,
            Status = paymentEvent.Status,
            TransactionId = paymentEvent.TransactionId
        };
    }
}
