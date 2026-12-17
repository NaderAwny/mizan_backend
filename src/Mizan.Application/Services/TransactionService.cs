using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Notifications;
using Mizan.Application.DTOs.Reports;
using Mizan.Application.DTOs.Transactions;
using Mizan.Application.Interfaces;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

public class TransactionService : ITransactionService
{
    private const int MinPageSize = 1;
    private const int MaxPageSize = 50;

    private readonly IUnitOfWork _unitOfWork;
    private readonly PeriodicReportsOptions _periodicReportsOptions;
    private readonly RemindersOptions _remindersOptions;
    private readonly IReportPdfGenerator _reportPdfGenerator;
    private readonly IPeriodicReportEmailChannel _emailChannel;
    private readonly IReminderTriggerChannel _reminderTrigger;
    private readonly Microsoft.Extensions.Hosting.IHostEnvironment _environment;
    private readonly ILogger<TransactionService> _logger;

    public TransactionService(
        IUnitOfWork unitOfWork,
        IOptions<PeriodicReportsOptions> periodicReportsOptions,
        IOptions<RemindersOptions> remindersOptions,
        IReportPdfGenerator reportPdfGenerator,
        IPeriodicReportEmailChannel emailChannel,
        IReminderTriggerChannel reminderTrigger,
        Microsoft.Extensions.Hosting.IHostEnvironment environment,
        ILogger<TransactionService> logger)
    {
        _unitOfWork = unitOfWork;
        _periodicReportsOptions = periodicReportsOptions.Value;
        _remindersOptions = remindersOptions.Value;
        _reportPdfGenerator = reportPdfGenerator;
        _emailChannel = emailChannel;
        _reminderTrigger = reminderTrigger;
        _environment = environment;
        _logger = logger;
    }

    public async Task<TransactionResponseDto> CreateTransactionAsync(
        Guid shopId,
        CreateTransactionDto dto,
        CancellationToken cancellationToken = default)
    {
        var shop = await GetShopOrThrowAsync(shopId, cancellationToken);

        Contact? contact = null;
        if (dto.ContactId.HasValue)
        {
            contact = await _unitOfWork.Contacts.GetByIdAsync(dto.ContactId.Value, shop.OwnerId, cancellationToken);
            if (contact == null)
                throw new NotFoundException("الطرف", dto.ContactId.Value);
        }

        var partyName = !string.IsNullOrWhiteSpace(dto.PartyName)
            ? dto.PartyName.Trim()
            : (contact?.Name ?? string.Empty);

        var transaction = Transaction.Create(
            ownerUserId: shop.OwnerId,
            contactId: dto.ContactId,
            type: dto.OperationType,
            amount: dto.Amount,
            transactionDate: dto.OperationDate,
            noteType: NoteType.None,
            noteText: null,
            isInstallment: false,
            installmentPlanMode: null,
            shopId: shop.Id,
            partyName: partyName,
            paymentMethod: dto.PaymentMethod);

        await _unitOfWork.Transactions.AddAsync(transaction, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToTransactionResponseDto(transaction, contact?.Name);
    }

    public async Task<DailyStatisticsResponseDto> GetDailyStatisticsAsync(
        Guid shopId,
        DateTime date,
        CancellationToken cancellationToken = default)
    {
        var shop = await GetShopOrThrowAsync(shopId, cancellationToken);

        var transactions = await _unitOfWork.Transactions.GetByShopAndDateAsync(shop.Id, date, cancellationToken);
        var dtos = transactions.Select(t => MapToTransactionResponseDto(t)).ToList();

        var totalSales = transactions
            .Where(t => t.Type == TransactionType.Sale || t.Type == TransactionType.InstallmentCollection)
            .Sum(t => t.Amount);

        var totalPurchases = transactions
            .Where(t => t.Type == TransactionType.Purchase || t.Type == TransactionType.InstallmentPayment)
            .Sum(t => t.Amount);

        return new DailyStatisticsResponseDto
        {
            Date = date.Date,
            TotalSales = totalSales,
            TotalPurchases = totalPurchases,
            OperationsCount = transactions.Count,
            Transactions = dtos
        };
    }

    public async Task<MonthlyStatisticsResponseDto> GetMonthlyStatisticsAsync(
        Guid shopId,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        if (year < 2000 || year > 2100)
            throw new BadRequestException("السنة المحددة غير صحيحة");

        if (month < 1 || month > 12)
            throw new BadRequestException("الشهر المحدد غير صحيح");

        var shop = await GetShopOrThrowAsync(shopId, cancellationToken);

        var transactions = await _unitOfWork.Transactions.GetByShopAndMonthAsync(shop.Id, year, month, cancellationToken);
        var dtos = transactions.Select(t => MapToTransactionResponseDto(t)).ToList();

        var totalSales = transactions
            .Where(t => t.Type == TransactionType.Sale || t.Type == TransactionType.InstallmentCollection)
            .Sum(t => t.Amount);

        var totalPurchases = transactions
            .Where(t => t.Type == TransactionType.Purchase || t.Type == TransactionType.InstallmentPayment)
            .Sum(t => t.Amount);

        return new MonthlyStatisticsResponseDto
        {
            Year = year,
            Month = month,
            TotalSales = totalSales,
            TotalPurchases = totalPurchases,
            OperationsCount = transactions.Count,
            Transactions = dtos
        };
    }

    public async Task<DailyStatisticsResponseDto> GetSummaryAsync(
        Guid shopId,
        CancellationToken cancellationToken = default)
    {
        return await GetDailyStatisticsAsync(shopId, DateTime.UtcNow, cancellationToken);
    }

    private async Task<Shop> GetShopOrThrowAsync(Guid shopOrOwnerId, CancellationToken cancellationToken)
    {
        if (shopOrOwnerId == Guid.Empty)
            throw new BadRequestException("معرف المحل مطلوب");

        var shop = await _unitOfWork.Shops.GetByIdAsync(shopOrOwnerId, cancellationToken)
            ?? await _unitOfWork.Shops.GetByOwnerIdAsync(shopOrOwnerId, cancellationToken);

        if (shop == null)
            throw new NotFoundException("المحل", shopOrOwnerId);

        return shop;
    }

    private static TransactionResponseDto MapToTransactionResponseDto(Transaction t, string? contactName = null)
    {
        var party = !string.IsNullOrWhiteSpace(t.PartyName)
            ? t.PartyName
            : (t.Contact?.Name ?? contactName ?? string.Empty);

        return new TransactionResponseDto
        {
            Id = t.Id,
            ShopId = t.ShopId,
            ContactId = t.ContactId,
            PartyName = party,
            OperationType = t.Type,
            Amount = t.Amount,
            PaymentMethod = t.PaymentMethod,
            OperationDate = t.TransactionDate,
            CreatedAt = DateTime.SpecifyKind(t.CreatedAt, DateTimeKind.Utc)
        };
    }

    public async Task<TransactionResponse> CreateAsync(
        Guid ownerUserId,
        CreateTransactionRequest request,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "[CreateAsync] Starting. OwnerUserId={OwnerUserId}, Type={Type}, PaymentMethod={PaymentMethod}, Amount={Amount}, NoteType={NoteType}, HasNoteText={HasNoteText}",
            ownerUserId, request.Type, request.PaymentMethod, request.Amount, request.NoteType, !string.IsNullOrWhiteSpace(request.NoteText));

        // ── Guard: noteText provided but NoteType not set to Text ────────────────
        // Without this check, noteText is silently discarded when NoteType == None,
        // leading to data loss. Auto-promote to NoteType.Text so the text is stored.
        if (!string.IsNullOrWhiteSpace(request.NoteText) && request.NoteType == NoteType.None)
        {
            _logger.LogDebug(
                "[CreateAsync] noteText supplied but NoteType=None — auto-promoting to NoteType.Text.");
            request.NoteType = NoteType.Text;
        }

        // 1. Verify Contact belongs to caller if specified
        Contact? contact = null;
        if (request.ContactId.HasValue && request.ContactId.Value != Guid.Empty)
        {
            contact = await _unitOfWork.Contacts.GetByIdAsync(request.ContactId.Value, ownerUserId, cancellationToken);
            if (contact == null)
            {
                _logger.LogWarning("[CreateAsync] Contact {ContactId} not found for owner {OwnerUserId}.", request.ContactId.Value, ownerUserId);
                throw new NotFoundException("Contact not found");
            }
        }

        var partyName = !string.IsNullOrWhiteSpace(request.PartyName)
            ? request.PartyName.Trim()
            : (contact?.Name ?? string.Empty);

        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(ownerUserId, cancellationToken);
        if (shop == null)
        {
            var user = await _unitOfWork.Users.GetByIdAsync(ownerUserId, cancellationToken);
            var defaultShopName = !string.IsNullOrWhiteSpace(user?.FirstName)
                ? $"محل {user.FirstName}"
                : "المحل الافتراضي";

            shop = Shop.Create(ownerUserId, defaultShopName);
            await _unitOfWork.Shops.AddAsync(shop, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("[CreateAsync] Auto-created default shop {ShopId} for owner {OwnerUserId}.", shop.Id, ownerUserId);
        }
        var effectiveShopId = shop.Id;

        // 2. Create Transaction entity via factory
        Transaction transaction;
        try
        {
            transaction = Transaction.Create(
                ownerUserId,
                request.ContactId,
                request.Type,
                request.Amount,
                request.TransactionDate,
                request.NoteType,
                request.NoteText,
                request.IsInstallment,
                request.InstallmentPlanMode,
                shopId: effectiveShopId,
                partyName: partyName,
                paymentMethod: request.PaymentMethod,
                source: request.Source,
                externalReference: request.ExternalReference);
        }
        catch (DomainException ex)
        {
            _logger.LogWarning(ex, "[CreateAsync] Domain validation failed during Transaction.Create: {Message}", ex.Message);
            throw; // Re-throw as DomainException → 400 via ExceptionHandlingMiddleware
        }

        // 3. Generate Installments if IsInstallment is true
        List<Installment> installments = new();

        if (request.IsInstallment)
        {
            if (request.InstallmentPlanMode == InstallmentPlanMode.Automatic)
            {
                if (!request.InstallmentCount.HasValue || request.InstallmentCount.Value < 2)
                    throw new DomainException("Installment count must be at least 2");

                if (!request.FirstInstallmentDate.HasValue)
                    throw new DomainException("First installment date is required");

                if (!request.Frequency.HasValue)
                    throw new DomainException("Installment frequency is required");

                installments = Installment.GenerateAutomaticSchedule(
                    transaction.Id,
                    request.Amount,
                    request.InstallmentCount.Value,
                    request.FirstInstallmentDate.Value,
                    request.Frequency.Value);
            }
            else if (request.InstallmentPlanMode == InstallmentPlanMode.Custom)
            {
                if (request.CustomInstallments == null || request.CustomInstallments.Count < 2)
                    throw new DomainException("Installment count must be at least 2");

                // Critical validation: custom installment sum must equal transaction total amount
                decimal customSum = request.CustomInstallments.Sum(x => Math.Round(x.Amount, 2));
                if (Math.Round(customSum, 2) != Math.Round(request.Amount, 2))
                    throw new DomainException("Installment amounts must sum exactly to the total transaction amount");

                var items = request.CustomInstallments.Select(x => (x.Amount, x.DueDate)).ToList();
                installments = Installment.GenerateCustomSchedule(transaction.Id, items);
            }

            foreach (var inst in installments)
            {
                transaction.Installments.Add(inst);
            }
        }

        // 4. Save transaction and installments in one Unit-of-Work
        await _unitOfWork.Transactions.AddAsync(transaction, cancellationToken);
        if (installments.Count > 0)
        {
            await _unitOfWork.Installments.AddRangeAsync(installments, cancellationToken);
        }

        // 5. Save all entities
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[CreateAsync] Database save failed. OwnerUserId={OwnerUserId}, TransactionId={TransactionId}, Type={Type}. StackTrace={StackTrace}",
                ownerUserId, transaction.Id, request.Type, ex.StackTrace);
            throw; // Propagate → 500 with full log context
        }

        _logger.LogInformation(
            "[CreateAsync] Transaction {TransactionId} saved successfully. Type={Type}, Amount={Amount}, PaymentMethod={PaymentMethod}.",
            transaction.Id, transaction.Type, transaction.Amount, transaction.PaymentMethod);

        var result = MapToResponse(transaction, contact?.Name);

        // C2: Trigger periodic report check after every successful transaction save.
        // NOTE: Wrapped in try/catch so report generation failures never cause a 500 for the caller.
        try
        {
            await TryGeneratePeriodicReportAsync(ownerUserId, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[CreateAsync] TryGeneratePeriodicReportAsync failed for OwnerUserId={OwnerUserId} after saving TransactionId={TransactionId}. The transaction was saved successfully — this is a non-critical background failure.",
                ownerUserId, transaction.Id);
            // Do NOT re-throw: the transaction itself succeeded.
        }

        // Trigger reminder scan if any installment is due within the reminder window
        try
        {
            if (installments.Count > 0)
            {
                var maxStage = (_remindersOptions.DaysBeforeDue ?? new List<int>())
                    .Concat(new[] { 0 })
                    .DefaultIfEmpty(0)
                    .Max();

                var minDueDateLocal = installments
                    .Select(i => EgyptTime.ToLocalDate(i.DueDate))
                    .Min();

                if (minDueDateLocal <= EgyptTime.TodayLocal().AddDays(maxStage))
                {
                    _reminderTrigger.TryQueue(ownerUserId);
                    _logger.LogInformation("[CreateAsync] Queued owner {OwnerUserId} for reminder scan.", ownerUserId);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[CreateAsync] Failed to enqueue reminder trigger for OwnerUserId={OwnerUserId}. Non-critical background failure.",
                ownerUserId);
        }

        return result;
    }
    public async Task<TransactionResponse> GetByIdAsync(
        Guid ownerUserId,
        Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        var transaction = await GetOwnedTransactionOrThrowAsync(ownerUserId, transactionId, cancellationToken);
        return MapToResponse(transaction);
    }

    public async Task<PagedTransactionResponse> GetPagedAsync(
        Guid ownerUserId,
        int page,
        int pageSize,
        Guid? contactId = null,
        TransactionType? type = null,
        DateTime? dateFrom = null,
        DateTime? dateTo = null,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, MinPageSize, MaxPageSize);

        var (items, totalCount) = await _unitOfWork.Transactions.GetPagedByOwnerAsync(
            ownerUserId, page, pageSize, contactId, type, dateFrom, dateTo, cancellationToken);

        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / pageSize);

        return new PagedTransactionResponse
        {
            Items = items.Select(t => MapToResponse(t)).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount,
            TotalPages = totalPages
        };
    }

    public async Task DeactivateAsync(
        Guid ownerUserId,
        Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        var transaction = await GetOwnedTransactionOrThrowAsync(ownerUserId, transactionId, cancellationToken);
        transaction.Deactivate();

        _unitOfWork.Transactions.Update(transaction);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    [Obsolete("Deprecated — Use VoiceNotesController (/api/voice-notes) instead")]
    public async Task<TransactionResponse> AttachVoiceNoteAsync(
        Guid ownerUserId,
        Guid transactionId,
        Stream audioStream,
        string fileName,
        string contentType,
        long fileLength,
        CancellationToken cancellationToken = default)
    {
        var transaction = await GetOwnedTransactionOrThrowAsync(ownerUserId, transactionId, cancellationToken);

        if (audioStream == null || fileLength == 0)
            throw new BadRequestException("Audio file is required");

        // Allowed MIME types
        var allowedMimeTypes = new[] { "audio/mpeg", "audio/mp4", "audio/wav", "audio/m4a", "audio/webm", "audio/x-m4a", "audio/x-wav" };
        var normalizedContentType = contentType.ToLowerInvariant();
        if (!allowedMimeTypes.Contains(normalizedContentType))
            throw new BadRequestException("Invalid audio file format. Allowed formats: mp3, mp4, wav, m4a, webm");

        // 10MB limit
        if (fileLength > 10 * 1024 * 1024)
            throw new BadRequestException("Audio file size exceeds maximum limit of 10MB");

        // Store under App_Data/voice-notes/{ownerUserId}/{guid}.{ext}
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(ext))
        {
            ext = normalizedContentType switch
            {
                "audio/mpeg" => ".mp3",
                "audio/wav" or "audio/x-wav" => ".wav",
                "audio/webm" => ".webm",
                _ => ".m4a"
            };
        }

        var folderPath = Path.Combine(_environment.ContentRootPath, "App_Data", "voice-notes", ownerUserId.ToString());
        Directory.CreateDirectory(folderPath);

        var storedFileName = $"{Guid.NewGuid()}{ext}";
        var fullPath = Path.Combine(folderPath, storedFileName);

        using (var stream = new FileStream(fullPath, FileMode.Create))
        {
            await audioStream.CopyToAsync(stream, cancellationToken);
        }

        transaction.AttachVoiceNote(fullPath);
        _unitOfWork.Transactions.Update(transaction);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(transaction);
    }

    [Obsolete("Deprecated — Use VoiceNotesController (/api/voice-notes) instead")]
    public async Task<(FileStream Stream, string ContentType, string FileName)> GetVoiceNoteStreamAsync(
        Guid ownerUserId,
        Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        var transaction = await GetOwnedTransactionOrThrowAsync(ownerUserId, transactionId, cancellationToken);

        if (transaction.NoteType != NoteType.Voice || string.IsNullOrWhiteSpace(transaction.NoteAudioPath))
            throw new NotFoundException("Voice note not found");

        if (!File.Exists(transaction.NoteAudioPath))
            throw new NotFoundException("Voice note file not found");

        var ext = Path.GetExtension(transaction.NoteAudioPath).ToLowerInvariant();
        var contentType = ext switch
        {
            ".mp3" => "audio/mpeg",
            ".mp4" or ".m4a" => "audio/mp4",
            ".wav" => "audio/wav",
            ".webm" => "audio/webm",
            _ => "application/octet-stream"
        };

        var stream = new FileStream(transaction.NoteAudioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var fileName = Path.GetFileName(transaction.NoteAudioPath);

        return (stream, contentType, fileName);
    }

    public async Task<TransactionResponse> MarkInstallmentPaidAsync(
        Guid ownerUserId,
        Guid transactionId,
        Guid installmentId,
        CancellationToken cancellationToken = default)
    {
        var transaction = await GetOwnedTransactionOrThrowAsync(ownerUserId, transactionId, cancellationToken);

        var installment = transaction.Installments.FirstOrDefault(i => i.Id == installmentId);
        if (installment == null)
        {
            installment = await _unitOfWork.Installments.GetByIdAsync(installmentId, cancellationToken);
            if (installment == null || installment.TransactionId != transaction.Id)
                throw new NotFoundException("Installment not found");
        }

        installment.MarkAsPaid();
        _unitOfWork.Installments.Update(installment);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(transaction);
    }

    public async Task<TransactionResponse> MarkInstallmentPaidAsync(
        Guid ownerUserId,
        Guid installmentId,
        CancellationToken cancellationToken = default)
    {
        var installment = await _unitOfWork.Installments.GetByIdAsync(installmentId, cancellationToken);
        if (installment == null)
            throw new NotFoundException("Installment not found");

        var transaction = await GetOwnedTransactionOrThrowAsync(ownerUserId, installment.TransactionId, cancellationToken);

        installment.MarkAsPaid();
        _unitOfWork.Installments.Update(installment);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(transaction);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<Transaction> GetOwnedTransactionOrThrowAsync(
        Guid ownerUserId,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        var transaction = await _unitOfWork.Transactions.GetByIdAsync(transactionId, ownerUserId, cancellationToken);
        if (transaction == null)
            throw new NotFoundException("Transaction not found");

        return transaction;
    }

    private static TransactionResponse MapToResponse(Transaction transaction, string? contactName = null)
    {
        var installments = transaction.Installments
            .OrderBy(i => i.InstallmentNumber)
            .Select(i => new InstallmentResponse
            {
                Id = i.Id,
                InstallmentNumber = i.InstallmentNumber,
                Amount = i.Amount,
                DueDate = i.DueDate,
                Status = (i.Status == InstallmentStatus.Pending && EgyptTime.ToLocalDate(i.DueDate) < EgyptTime.TodayLocal())
                    ? InstallmentStatus.Overdue
                    : i.Status,
                PaidAt = i.PaidAt.HasValue ? DateTime.SpecifyKind(i.PaidAt.Value, DateTimeKind.Utc) : null
            })
            .ToList();

        decimal totalPaid = 0;
        decimal totalRemaining = 0;

        if (transaction.IsInstallment)
        {
            totalPaid = installments
                .Where(i => i.Status == InstallmentStatus.Paid)
                .Sum(i => i.Amount);

            totalRemaining = installments
                .Where(i => i.Status == InstallmentStatus.Pending || i.Status == InstallmentStatus.Overdue)
                .Sum(i => i.Amount);
        }
        else
        {
            totalPaid = 0;
            totalRemaining = transaction.Amount;
        }

        return new TransactionResponse
        {
            Id = transaction.Id,
            ShopId = transaction.ShopId,
            ContactId = transaction.ContactId,
            ContactName = contactName ?? transaction.Contact?.Name ?? string.Empty,
            PartyName = !string.IsNullOrWhiteSpace(transaction.PartyName) ? transaction.PartyName : (contactName ?? transaction.Contact?.Name ?? string.Empty),
            Type = transaction.Type,
            Amount = transaction.Amount,
            PaymentMethod = transaction.PaymentMethod,
            TransactionDate = transaction.TransactionDate,
            IsInstallment = transaction.IsInstallment,
            InstallmentPlanMode = transaction.InstallmentPlanMode,
            NoteType = transaction.NoteType,
            NoteText = transaction.NoteText,
            HasVoiceNote = transaction.NoteType == NoteType.Voice && !string.IsNullOrWhiteSpace(transaction.NoteAudioPath),
            Installments = installments,
            TotalPaid = totalPaid,
            TotalRemaining = totalRemaining,
            IsActive = transaction.IsActive,
            CreatedAt = DateTime.SpecifyKind(transaction.CreatedAt, DateTimeKind.Utc),
            UpdatedAt = DateTime.SpecifyKind(transaction.UpdatedAt, DateTimeKind.Utc)
        };
    }

    private async Task TryGeneratePeriodicReportAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        if (!_periodicReportsOptions.Enabled || _periodicReportsOptions.TransactionThreshold <= 0)
            return;

        int totalCount = await _unitOfWork.Transactions.GetActiveCountByOwnerAsync(ownerUserId, cancellationToken);
        if (totalCount <= 0 || totalCount % _periodicReportsOptions.TransactionThreshold != 0)
            return;

        int batchNumber = totalCount / _periodicReportsOptions.TransactionThreshold;
        var batchTransactions = await _unitOfWork.Transactions.GetRecentActiveByOwnerAsync(
            ownerUserId, _periodicReportsOptions.TransactionThreshold, cancellationToken);

        if (batchTransactions.Count == 0)
            return;

        decimal totalSales = batchTransactions
            .Where(t => t.Type == TransactionType.Sale)
            .Sum(t => t.Amount);

        decimal totalPurchases = batchTransactions
            .Where(t => t.Type == TransactionType.Purchase)
            .Sum(t => t.Amount);

        var user = await _unitOfWork.Users.GetByIdAsync(ownerUserId, cancellationToken);
        string recipientName = $"{user?.FirstName} {user?.LastName}".Trim();
        string recipientEmail = user?.Email ?? string.Empty;

        var pdfModel = new PeriodicReportPdfModel
        {
            BatchNumber = batchNumber,
            GeneratedAt = DateTime.UtcNow,
            TransactionCount = batchTransactions.Count,
            TotalSalesAmount = totalSales,
            TotalPurchasesAmount = totalPurchases,
            RecipientName = recipientName,
            UserEmail = recipientEmail,
            Transactions = batchTransactions
                .OrderBy(t => t.CreatedAt)
                .Select(t => new PeriodicReportPdfTransactionItem
                {
                    ContactName = t.Contact?.Name ?? string.Empty,
                    Type = t.Type,
                    Amount = t.Amount,
                    TransactionDate = t.TransactionDate,
                    IsInstallment = t.IsInstallment
                })
                .ToList()
        };

        // 1. Generate PDF in memory
        byte[] pdfBytes = _reportPdfGenerator != null
            ? _reportPdfGenerator.GenerateReportPdf(pdfModel)
            : Array.Empty<byte>();

        // 2. Save PDF file to non-web-exposed internal path
        var folderPath = Path.Combine(_environment.ContentRootPath, "App_Data", "reports", ownerUserId.ToString());
        Directory.CreateDirectory(folderPath);

        var storedFileName = $"{Guid.NewGuid()}.pdf";
        var fullPath = Path.Combine(folderPath, storedFileName);
        await File.WriteAllBytesAsync(fullPath, pdfBytes, cancellationToken);

        // 3. Save PeriodicReport row and Notification row in DB
        PeriodicReport report;
        try
        {
            report = PeriodicReport.Create(
                ownerUserId,
                batchNumber,
                batchTransactions.Count,
                totalSales,
                totalPurchases,
                fullPath);

            await _unitOfWork.PeriodicReports.AddAsync(report, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            var notification = Notification.CreatePeriodicReportReady(
                ownerUserId,
                report.Id,
                batchNumber,
                totalSales,
                totalPurchases,
                batchTransactions.Count);

            await _unitOfWork.Notifications.AddAsync(notification, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Concurrency safety: If two concurrent requests landed on the 7th transaction,
            // the unique index on (OwnerUserId, BatchNumber) prevents duplicate reports.
            _logger.LogInformation(ex, "Periodic report for batch {BatchNumber} already created by concurrent request or failed for owner {OwnerUserId}. Skipping.", batchNumber, ownerUserId);
            return;
        }

        // 4. Background Email Dispatch via System.Threading.Channels (H7)
        // We enqueue the job to an in-memory channel. PeriodicReportEmailWorker processes it in the background.
        // If the server shuts down before processing, PeriodicReportEmailRetryService will automatically
        // retry any report with EmailSent == false.
        if (!string.IsNullOrWhiteSpace(recipientEmail))
        {
            var job = new PeriodicReportEmailJob(
                report.Id,
                ownerUserId,
                recipientEmail,
                recipientName,
                batchNumber,
                pdfBytes);

            await _emailChannel.QueueEmailAsync(job, cancellationToken);
            _logger.LogInformation("Enqueued periodic report email job for ReportId {ReportId}", report.Id);
        }
    }
}
