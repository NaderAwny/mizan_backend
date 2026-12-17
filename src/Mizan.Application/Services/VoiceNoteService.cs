using Mizan.Application.DTOs.VoiceNotes;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public class VoiceNoteService : IVoiceNoteService
{
    private const int MinPageSize = 1;
    private const int MaxPageSize = 50;

    // مجلد حفظ الملفات الصوتية داخل السيرفر
    private const string AudioStoragePath = "uploads/voice-notes";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IFileStorageService _fileStorage;

    public VoiceNoteService(IUnitOfWork unitOfWork, IFileStorageService fileStorage)
    {
        _unitOfWork = unitOfWork;
        _fileStorage = fileStorage;
    }

    public async Task<VoiceNoteResponse> CreateAsync(
        Guid ownerUserId,
        CreateVoiceNoteRequest request,
        Stream audioStream,
        string originalFileName,
        CancellationToken cancellationToken = default)
    {
        // 1. جيب المحل
        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(ownerUserId, cancellationToken)
            ?? throw new NotFoundException("المحل", ownerUserId);

        // 2. تحقق من الـ Contact لو موجود
        Contact? contact = null;
        if (request.ContactId.HasValue)
        {
            contact = await _unitOfWork.Contacts.GetByIdAsync(
                request.ContactId.Value, ownerUserId, cancellationToken)
                ?? throw new NotFoundException("الطرف", request.ContactId.Value);
        }

        // 3. حدد اسم الطرف
        var partyName = contact?.Name
            ?? (string.IsNullOrWhiteSpace(request.PartyName)
                ? throw new BadRequestException("يجب تحديد اسم الطرف أو اختيار طرف من جهات الاتصال")
                : request.PartyName.Trim());

        // 4. تحقق من نوع وحجم ملف الصوت (H4)
        if (audioStream == null)
            throw new BadRequestException("ملف الصوت مطلوب");

        var extension = Path.GetExtension(originalFileName).ToLowerInvariant();
        var allowedExtensions = new[] { ".mp3", ".wav", ".m4a", ".webm", ".mp4", ".ogg", ".aac" };
        if (string.IsNullOrWhiteSpace(extension) || !allowedExtensions.Contains(extension))
            throw new BadRequestException("صيغة الملف الصوتي غير مدعومة. الصيغ المسموحة: mp3, wav, m4a, webm, mp4");

        const long maxSizeBytes = 10 * 1024 * 1024; // 10 MB
        if (audioStream.CanSeek && audioStream.Length > maxSizeBytes)
            throw new BadRequestException("حجم ملف الصوت يتجاوز الحد الأقصى (10 ميجابايت)");

        // 5. احفظ ملف الصوت عبر IFileStorageService (H5)
        var audioPath = await _fileStorage.UploadAsync(
            audioStream,
            originalFileName,
            "audio/*",
            $"{AudioStoragePath}/{ownerUserId}",
            cancellationToken);

        // 6. أنشئ الـ Entity وخزّنه
        var voiceNote = VoiceNote.Create(
            shopId:        shop.Id,
            ownerUserId:   ownerUserId,
            contactId:     request.ContactId,
            partyName:     partyName,
            operationType: request.OperationType,
            amount:        request.Amount,
            operationDate: request.OperationDate,
            audioPath:     audioPath,
            notes:         request.Notes);

        await _unitOfWork.VoiceNotes.AddAsync(voiceNote, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(voiceNote, contact?.Name);
    }

    public async Task<PagedVoiceNoteResponse> GetPagedAsync(
        Guid ownerUserId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        page     = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, MinPageSize, MaxPageSize);

        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(ownerUserId, cancellationToken)
            ?? throw new NotFoundException("المحل", ownerUserId);

        var (items, total) = await _unitOfWork.VoiceNotes.GetPagedByShopAsync(
            shop.Id, page, pageSize, cancellationToken);

        return new PagedVoiceNoteResponse
        {
            Items      = items.Select(v => MapToResponse(v)).ToList(),
            TotalCount = total,
            Page       = page,
            PageSize   = pageSize
        };
    }

    public async Task<VoiceNoteResponse> GetByIdAsync(
        Guid ownerUserId, Guid id, CancellationToken cancellationToken = default)
    {
        var voiceNote = await _unitOfWork.VoiceNotes.GetByIdAsync(id, ownerUserId, cancellationToken)
            ?? throw new NotFoundException(nameof(VoiceNote), id);

        return MapToResponse(voiceNote);
    }

    public async Task<VoiceNoteSummaryResponseDto> GetSummaryAsync(
        Guid ownerUserId,
        string? period,
        DateTime? from,
        DateTime? to,
        CancellationToken cancellationToken = default)
    {
        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(ownerUserId, cancellationToken)
            ?? throw new NotFoundException("المحل", ownerUserId);

        DateTime? fromUtc = null;
        DateTime? toUtc = null;
        var periodKey = (period ?? "this_month").Trim().ToLowerInvariant();

        var todayLocal = EgyptTime.TodayLocal();

        if (from.HasValue || to.HasValue)
        {
            fromUtc = from?.ToUniversalTime();
            toUtc = to?.ToUniversalTime();
            periodKey = "custom";
        }
        else
        {
            switch (periodKey)
            {
                case "today":
                    var (tFrom, tTo) = EgyptTime.LocalDateRangeToUtc(todayLocal, todayLocal);
                    fromUtc = tFrom;
                    toUtc = tTo.AddTicks(-1);
                    break;

                case "yesterday":
                    var yest = todayLocal.AddDays(-1);
                    var (yFrom, yTo) = EgyptTime.LocalDateRangeToUtc(yest, yest);
                    fromUtc = yFrom;
                    toUtc = yTo.AddTicks(-1);
                    break;

                case "this_week":
                    int diff = (7 + (int)todayLocal.DayOfWeek - (int)DayOfWeek.Saturday) % 7;
                    var startOfWeek = todayLocal.AddDays(-1 * diff);
                    var (wFrom, wTo) = EgyptTime.LocalDateRangeToUtc(startOfWeek, startOfWeek.AddDays(6));
                    fromUtc = wFrom;
                    toUtc = wTo.AddTicks(-1);
                    break;

                case "last_week":
                    int diffL = (7 + (int)todayLocal.DayOfWeek - (int)DayOfWeek.Saturday) % 7;
                    var startOfLastWeek = todayLocal.AddDays(-1 * diffL - 7);
                    var (lwFrom, lwTo) = EgyptTime.LocalDateRangeToUtc(startOfLastWeek, startOfLastWeek.AddDays(6));
                    fromUtc = lwFrom;
                    toUtc = lwTo.AddTicks(-1);
                    break;

                case "last_month":
                    var firstOfThis = new DateTime(todayLocal.Year, todayLocal.Month, 1);
                    var firstOfLast = firstOfThis.AddMonths(-1);
                    var lastOfLast = firstOfThis.AddDays(-1);
                    var (lmFrom, lmTo) = EgyptTime.LocalDateRangeToUtc(firstOfLast, lastOfLast);
                    fromUtc = lmFrom;
                    toUtc = lmTo.AddTicks(-1);
                    break;

                case "this_month":
                default:
                    var firstOfMonth = new DateTime(todayLocal.Year, todayLocal.Month, 1);
                    var lastOfMonth = firstOfMonth.AddMonths(1).AddDays(-1);
                    var (tmFrom, tmTo) = EgyptTime.LocalDateRangeToUtc(firstOfMonth, lastOfMonth);
                    fromUtc = tmFrom;
                    toUtc = tmTo.AddTicks(-1);
                    periodKey = "this_month";
                    break;
            }
        }

        var notes = await _unitOfWork.VoiceNotes.GetActiveByShopAndDateRangeAsync(
            shop.Id, fromUtc, toUtc, cancellationToken);

        var totalSales = notes
            .Where(v => v.OperationType == TransactionType.Sale || v.OperationType == TransactionType.InstallmentCollection)
            .Sum(v => v.Amount);

        var totalPurchases = notes
            .Where(v => v.OperationType == TransactionType.Purchase || v.OperationType == TransactionType.InstallmentPayment)
            .Sum(v => v.Amount);

        return new VoiceNoteSummaryResponseDto
        {
            TotalSales = totalSales,
            TotalPurchases = totalPurchases,
            Net = totalSales - totalPurchases,
            Count = notes.Count,
            Period = periodKey
        };
    }

    public async Task DeleteAsync(
        Guid ownerUserId, Guid id, CancellationToken cancellationToken = default)
    {
        var voiceNote = await _unitOfWork.VoiceNotes.GetByIdAsync(id, ownerUserId, cancellationToken)
            ?? throw new NotFoundException(nameof(VoiceNote), id);

        voiceNote.Delete();
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Delete underlying file from storage (H5)
        await _fileStorage.DeleteAsync(voiceNote.AudioPath, cancellationToken);
    }

    private static VoiceNoteResponse MapToResponse(VoiceNote v, string? resolvedContactName = null)
    {
        var contactName = resolvedContactName
            ?? v.Contact?.Name
            ?? v.PartyName;

        return new VoiceNoteResponse
        {
            Id         = v.Id,
            AudioPath  = v.AudioPath,
            OperationType = v.OperationType,
            OperationTypeLabel = v.OperationType switch
            {
                TransactionType.Sale                  => "بيع",
                TransactionType.Purchase              => "شراء",
                TransactionType.InstallmentCollection => "تحصيل قسط",
                TransactionType.InstallmentPayment    => "سداد قسط",
                _                                     => v.OperationType.ToString()
            },
            Amount        = v.Amount,
            OperationDate = v.OperationDate,
            ContactName   = contactName,
            ContactId     = v.ContactId,
            Notes         = v.Notes,
            CreatedAt     = DateTime.SpecifyKind(v.CreatedAt, DateTimeKind.Utc)
        };
    }
}
