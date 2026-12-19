using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;

namespace Mizan.API.Controllers;

[Authorize]
[EnableRateLimiting("AssistantPolicy")]
[ApiController]
[Route("api/[controller]")]
public class LedgerController : BaseController
{
    private readonly ILedgerScanService _ledgerScanService;

    public LedgerController(ILedgerScanService ledgerScanService)
    {
        _ledgerScanService = ledgerScanService;
    }

    /// <summary>
    /// POST /api/ledger/scan — قراءة صورة دفتر ديون (multipart، الحقل file، حد 8MB).
    /// النتيجة سطور للمراجعة بس؛ مفيش أي تسجيل بيحصل من السيرفر.
    /// </summary>
    [HttpPost("scan")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(LedgerScanService.MaxImageBytes + 1024 * 1024)]
    [RequestFormLimits(
        MultipartBodyLengthLimit = LedgerScanService.MaxImageBytes + 1024 * 1024,
        MultipartHeadersLengthLimit = int.MaxValue,
        ValueLengthLimit = int.MaxValue,
        BufferBodyLengthLimit = LedgerScanService.MaxImageBytes + 1024 * 1024)]
    public async Task<IActionResult> Scan(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { success = false, message = "الصورة مطلوبة في حقل file." });

        if (file.Length > LedgerScanService.MaxImageBytes)
            return BadRequest(new { success = false, message = "حجم الصورة أكبر من 8 ميجا. صوّر بجودة أقل أو قصّ الصورة." });

        await using var stream = file.OpenReadStream();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        var bytes = memory.ToArray();

        // التحقق من توقيع الملف نفسه، مش من الامتداد ولا Content-Type اللي جاي من العميل
        var mimeType = SniffImageMimeType(bytes);
        if (mimeType == null)
            return BadRequest(new { success = false, message = "الصيغة دي مش مدعومة. ابعت صورة JPEG أو PNG أو WebP." });

        var result = await _ledgerScanService.ScanAsync(bytes, mimeType, cancellationToken);
        return Success(result, result.Lines.Count > 0
            ? $"قرينا {result.Lines.Count} سطر من الدفتر. راجعهم وأكد قبل التسجيل."
            : "مش لاقيين سطور ديون واضحة في الصورة. جرّب صورة أوضح وأقرب.");
    }

    private static string? SniffImageMimeType(byte[] bytes)
    {
        // JPEG: FF D8 FF
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return "image/png";

        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
            return "image/webp";

        return null;
    }
}
