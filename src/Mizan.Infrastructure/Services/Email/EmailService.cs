using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mizan.Application.Interfaces;
using Mizan.Core.Exceptions;
using Mizan.Core.Text;
using Mizan.Core.Time;

namespace Mizan.Infrastructure.Services.Email;

public class EmailService : IEmailService
{
    private readonly EmailOptions _options;
    private readonly HttpClient _httpClient;
    private readonly ILogger<EmailService> _logger;

    private const string BrevoApiUrl = "https://api.brevo.com/v3/smtp/email";

    public EmailService(
        IOptions<EmailOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<EmailService> logger)
    {
        _options = options.Value;
        _httpClient = httpClientFactory.CreateClient("Brevo");
        _logger = logger;
    }

    // ─────────────────────────────────────────────────────────────────
    //  Helper: Send a single email via Brevo API
    // ─────────────────────────────────────────────────────────────────
    private async Task<bool> SendViaBrevoAsync(
        string toEmail,
        string subject,
        string htmlContent,
        string plainTextContent,
        byte[]? attachmentBytes = null,
        string? attachmentName = null,
        CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object>
        {
            ["sender"]  = new { name = _options.SenderName, email = _options.SenderEmail },
            ["to"]      = new[] { new { email = toEmail.Trim() } },
            ["subject"] = subject,
            ["htmlContent"]  = htmlContent,
            ["textContent"]  = plainTextContent,
            ["replyTo"]      = new { email = _options.SenderEmail, name = _options.SenderName }
        };

        if (attachmentBytes != null && attachmentBytes.Length > 0 && !string.IsNullOrWhiteSpace(attachmentName))
        {
            body["attachment"] = new[]
            {
                new
                {
                    content = Convert.ToBase64String(attachmentBytes),
                    name    = attachmentName
                }
            };
        }

        var json    = JsonSerializer.Serialize(body);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await _httpClient.PostAsync(BrevoApiUrl, content, cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        _logger.LogWarning(
            "⚠️ Brevo returned non-success status code {StatusCode} when sending email to {Email}. Body: {Body}",
            response.StatusCode, toEmail, responseBody);
        return false;
    }

    // ─────────────────────────────────────────────────────────────────
    //  OTP Email
    // ─────────────────────────────────────────────────────────────────
    public async Task<bool> SendOtpEmailAsync(string toEmail, string otpCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
            throw new BadRequestException("البريد الإلكتروني مطلوب");

        if (string.IsNullOrWhiteSpace(otpCode))
            throw new BadRequestException("كود التحقق مطلوب");

        if (_options.UseMockInDevelopment)
        {
            _logger.LogInformation("📧 [DEV MOCK EMAIL] OTP for {Email} is: {OtpCode}", toEmail, otpCode);
            return true;
        }

        try
        {
            const string subject = "كود التحقق لتطبيق ميزان";

            var plainText = $@"مرحباً بك في تطبيق ميزان،

كود التحقق الخاص بك لتسجيل الدخول هو:
{otpCode}

⚠️ هذا الكود صالح لمدة دقيقتين فقط. يرجى عدم مشاركة هذا الكود مع أي شخص لحماية أمان حسابك.

---
هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.
تطبيق ميزان — الزقازيق، الشرقية، مصر
© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.";

            var html = $@"<!DOCTYPE html>
<html dir=""rtl"" lang=""ar"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>كود التحقق لتطبيق ميزان</title>
</head>
<body style=""margin: 0; padding: 20px; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif; background-color: #f3f4f6; text-align: right; direction: rtl; color: #1f2937; line-height: 1.6;"">
    <div style=""max-width: 500px; margin: 0 auto; background-color: #ffffff; border: 1px solid #e5e7eb; border-radius: 10px; padding: 28px; box-shadow: 0 1px 3px rgba(0,0,0,0.05);"">
        <h2 style=""color: #059669; text-align: center; margin-top: 0; margin-bottom: 20px; font-size: 22px;"">تطبيق ميزان — Mizan</h2>
        <p style=""font-size: 16px; margin: 0 0 12px 0;"">مرحباً بك،</p>
        <p style=""font-size: 15px; color: #4b5563; margin: 0 0 20px 0;"">استخدم كود التحقق التالي لتسجيل الدخول إلى حسابك:</p>
        <div style=""background-color: #ecfdf5; border: 2px dashed #059669; border-radius: 8px; padding: 16px; text-align: center; font-size: 30px; font-weight: bold; letter-spacing: 6px; color: #065f46; margin: 20px 0;"">
            {otpCode}
        </div>
        <p style=""font-size: 13px; color: #6b7280; margin: 0 0 20px 0;"">⚠️ هذا الكود صالح لمدة <strong>دقيقتين فقط</strong>. يرجى عدم مشاركة هذا الكود مع أي شخص لحماية أمان حسابك.</p>
        <hr style=""border: none; border-top: 1px solid #e5e7eb; margin: 20px 0;"" />
        <div style=""font-size: 12px; color: #9ca3af; text-align: center; line-height: 1.6;"">
            <p style=""margin: 4px 0;"">هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.</p>
            <p style=""margin: 4px 0;"">تطبيق ميزان — الزقازيق، الشرقية، مصر</p>
            <p style=""margin: 4px 0;"">© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.</p>
        </div>
    </div>
</body>
</html>";

            var result = await SendViaBrevoAsync(toEmail, subject, html, plainText, cancellationToken: cancellationToken);
            if (result)
                _logger.LogInformation("✅ OTP email sent successfully via Brevo to {Email}", toEmail);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Transient error sending OTP email via Brevo to {Email}", toEmail);
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    //  Installment Reminder (to shop owner)
    // ─────────────────────────────────────────────────────────────────
    public async Task<bool> SendInstallmentReminderEmailAsync(
        string toEmail,
        string recipientName,
        string contactName,
        decimal amount,
        DateTime dueDate,
        int daysUntilDue,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
        {
            _logger.LogWarning("⚠️ Cannot send installment reminder email: recipient email is empty.");
            return false;
        }

        string formattedAmount = NotificationText.Money(amount);
        string dueArabic = NotificationText.ArabicDate(EgyptTime.ToLocalDate(dueDate));
        string dueText = DueText(daysUntilDue);

        if (_options.UseMockInDevelopment)
        {
            _logger.LogInformation(
                "📧 [DEV MOCK EMAIL] Installment reminder for {Email} ({Recipient}) | Contact: {Contact} | Amount: {Amount} | DueDate: {DueDate:yyyy-MM-dd} | Status: {DueText}",
                toEmail, recipientName, contactName, formattedAmount, dueDate, dueText);
            return true;
        }

        try
        {
            string subject = daysUntilDue < 0
                ? $"{contactName} {dueText} عن {formattedAmount} — ميزان"
                : $"{contactName} عنده قسط {formattedAmount} {NotificationText.InDays(daysUntilDue)} — ميزان";

            var plainText = $@"مرحباً {recipientName}،

{contactName} عنده قسط {formattedAmount} {dueText}:
- العميل: {contactName}
- المبلغ: {formattedAmount}
- الاستحقاق: {dueArabic} ({dueText})

ابعت تذكير واتساب لـ{contactName} من قائمة تذكيرات النهاردة في ميزان، وسجّل الدفع أول ما يوصلك.

---
هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.
تطبيق ميزان — الزقازيق، الشرقية، مصر
© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.";

            var html = $@"<!DOCTYPE html>
<html dir=""rtl"" lang=""ar"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>تذكير بموعد استحقاق القسط — تطبيق ميزان</title>
</head>
<body style=""margin: 0; padding: 20px; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif; background-color: #f3f4f6; text-align: right; direction: rtl; color: #1f2937; line-height: 1.6;"">
    <div style=""max-width: 500px; margin: 0 auto; background-color: #ffffff; border: 1px solid #e5e7eb; border-radius: 10px; padding: 28px; box-shadow: 0 1px 3px rgba(0,0,0,0.05);"">
        <h2 style=""color: #059669; text-align: center; margin-top: 0; margin-bottom: 20px; font-size: 22px;"">تطبيق ميزان — Mizan</h2>
        <p style=""font-size: 16px; margin: 0 0 12px 0;"">مرحباً {recipientName}،</p>
        <p style=""font-size: 15px; color: #4b5563; margin: 0 0 20px 0;"">{contactName} عنده قسط {formattedAmount} {dueText}:</p>
        <div style=""background-color: #f9fafb; border: 1px solid #e5e7eb; border-radius: 8px; padding: 18px; margin: 20px 0;"">
            <p style=""margin: 6px 0; font-size: 15px; color: #374151;""><strong>العميل:</strong> {contactName}</p>
            <p style=""margin: 6px 0; font-size: 15px; color: #374151;""><strong>المبلغ:</strong> <span style=""color: #059669; font-weight: bold; font-size: 18px;"">{formattedAmount}</span></p>
            <p style=""margin: 6px 0; font-size: 15px; color: #374151;""><strong>الاستحقاق:</strong> {dueArabic}</p>
            <p style=""margin: 6px 0; font-size: 14px; color: #d97706; font-weight: bold;"">⚠️ {dueText}</p>
        </div>
        <p style=""font-size: 14px; color: #4b5563; margin: 0 0 20px 0;"">ابعت تذكير واتساب لـ{contactName} من قائمة تذكيرات النهاردة في ميزان، وسجّل الدفع أول ما يوصلك.</p>
        <hr style=""border: none; border-top: 1px solid #e5e7eb; margin: 20px 0;"" />
        <div style=""font-size: 12px; color: #9ca3af; text-align: center; line-height: 1.6;"">
            <p style=""margin: 4px 0;"">هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.</p>
            <p style=""margin: 4px 0;"">تطبيق ميزان — الزقازيق، الشرقية، مصر</p>
            <p style=""margin: 4px 0;"">© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.</p>
        </div>
    </div>
</body>
</html>";

            var result = await SendViaBrevoAsync(toEmail, subject, html, plainText, cancellationToken: cancellationToken);
            if (result)
                _logger.LogInformation("✅ Installment reminder email sent successfully via Brevo to {Email}", toEmail);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Transient error sending installment reminder email via Brevo to {Email}", toEmail);
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    //  Installment Reminder (to contact / debtor)
    // ─────────────────────────────────────────────────────────────────
    public async Task<bool> SendInstallmentReminderToContactEmailAsync(
        string toEmail,
        string contactName,
        string shopOwnerName,
        decimal amount,
        DateTime dueDate,
        int daysUntilDue,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
        {
            _logger.LogWarning("⚠️ Cannot send installment reminder email to contact: email is empty.");
            return false;
        }

        string formattedAmount = NotificationText.Money(amount);
        string dueArabic = NotificationText.ArabicDate(EgyptTime.ToLocalDate(dueDate));
        string dueText = DueText(daysUntilDue);

        if (_options.UseMockInDevelopment)
        {
            _logger.LogInformation(
                "📧 [DEV MOCK EMAIL] Contact Installment reminder for {Email} ({Contact}) | Shop Owner: {ShopOwner} | Amount: {Amount} | DueDate: {DueDate:yyyy-MM-dd} | Status: {DueText}",
                toEmail, contactName, shopOwnerName, formattedAmount, dueDate, dueText);
            return true;
        }

        try
        {
            string subject = daysUntilDue < 0
                ? $"قسطك لـ{shopOwnerName} {formattedAmount} {dueText} — ميزان"
                : $"قسطك لـ{shopOwnerName} {formattedAmount} {NotificationText.InDays(daysUntilDue)} — ميزان";

            var plainText = $@"مرحباً {contactName}،

ده تذكير إن قسطك لـ{shopOwnerName} {formattedAmount} {dueText}:
- المبلغ: {formattedAmount}
- الاستحقاق: {dueArabic} ({dueText})

لو دفعت خلاص ابعت تأكيد الدفع لـ{shopOwnerName}، ولو لسه نسّق معاهم الدفع كاش أو تحويل وابعتلهم التأكيد بعده.

---
هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.
تطبيق ميزان — الزقازيق، الشرقية، مصر
© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.";

            var html = $@"<!DOCTYPE html>
<html dir=""rtl"" lang=""ar"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>تذكير بموعد سداد القسط — تطبيق ميزان</title>
</head>
<body style=""margin: 0; padding: 20px; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif; background-color: #f3f4f6; text-align: right; direction: rtl; color: #1f2937; line-height: 1.6;"">
    <div style=""max-width: 500px; margin: 0 auto; background-color: #ffffff; border: 1px solid #e5e7eb; border-radius: 10px; padding: 28px; box-shadow: 0 1px 3px rgba(0,0,0,0.05);"">
        <h2 style=""color: #059669; text-align: center; margin-top: 0; margin-bottom: 20px; font-size: 22px;"">تطبيق ميزان — Mizan</h2>
        <p style=""font-size: 16px; margin: 0 0 12px 0;"">مرحباً {contactName}،</p>
        <p style=""font-size: 15px; color: #4b5563; margin: 0 0 20px 0;"">ده تذكير إن قسطك لـ<strong>{shopOwnerName}</strong> {formattedAmount} {dueText}:</p>
        <div style=""background-color: #f9fafb; border: 1px solid #e5e7eb; border-radius: 8px; padding: 18px; margin: 20px 0;"">
            <p style=""margin: 6px 0; font-size: 15px; color: #374151;""><strong>صاحب المحل:</strong> {shopOwnerName}</p>
            <p style=""margin: 6px 0; font-size: 15px; color: #374151;""><strong>المبلغ:</strong> <span style=""color: #059669; font-weight: bold; font-size: 18px;"">{formattedAmount}</span></p>
            <p style=""margin: 6px 0; font-size: 15px; color: #374151;""><strong>الاستحقاق:</strong> {dueArabic}</p>
            <p style=""margin: 6px 0; font-size: 14px; color: #d97706; font-weight: bold;"">⚠️ {dueText}</p>
        </div>
        <p style=""font-size: 14px; color: #4b5563; margin: 0 0 20px 0;"">لو دفعت خلاص ابعت تأكيد الدفع لـ<strong>{shopOwnerName}</strong>، ولو لسه نسّق معاهم الدفع كاش أو تحويل وابعتلهم التأكيد بعده.</p>
        <hr style=""border: none; border-top: 1px solid #e5e7eb; margin: 20px 0;"" />
        <div style=""font-size: 12px; color: #9ca3af; text-align: center; line-height: 1.6;"">
            <p style=""margin: 4px 0;"">هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.</p>
            <p style=""margin: 4px 0;"">تطبيق ميزان — الزقازيق، الشرقية، مصر</p>
            <p style=""margin: 4px 0;"">© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.</p>
        </div>
    </div>
</body>
</html>";

            var result = await SendViaBrevoAsync(toEmail, subject, html, plainText, cancellationToken: cancellationToken);
            if (result)
                _logger.LogInformation("✅ Contact installment reminder email sent successfully via Brevo to {Email}", toEmail);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Transient error sending contact installment reminder email via Brevo to {Email}", toEmail);
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    //  Periodic Report Email (with PDF attachment)
    // ─────────────────────────────────────────────────────────────────
    public async Task<bool> SendPeriodicReportEmailAsync(
        string toEmail,
        string recipientName,
        int batchNumber,
        byte[] pdfBytes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
        {
            _logger.LogWarning("⚠️ Cannot send periodic report email: recipient email is empty.");
            return false;
        }

        if (_options.UseMockInDevelopment)
        {
            _logger.LogInformation(
                "📧 [DEV MOCK EMAIL] Periodic Report for {Email} ({Recipient}) | Batch: #{BatchNumber} | PDF Size: {Size} bytes",
                toEmail, recipientName, batchNumber, pdfBytes?.Length ?? 0);
            return true;
        }

        try
        {
            string subject = $"تقريرك الدوري #{batchNumber} جاهز — ميزان";

            var plainText = $@"مرحباً {recipientName}،

تقريرك الدوري للدفعة #{batchNumber} جاهز.

افتح ملف PDF المرفق وراجع ملخص وتفاصيل العمليات الـ 7 الأخيرة، وانت مطمن إنها متسجلة في حسابك.

---
هذه رسالة تلقائية من تطبيق ميزان.
تطبيق ميزان — الزقازيق، الشرقية، مصر
© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.";

            var html = $@"<!DOCTYPE html>
<html dir=""rtl"" lang=""ar"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>التقرير الدوري للعمليات — تطبيق ميزان</title>
</head>
<body style=""margin: 0; padding: 20px; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif; background-color: #f3f4f6; text-align: right; direction: rtl; color: #1f2937; line-height: 1.6;"">
    <div style=""max-width: 500px; margin: 0 auto; background-color: #ffffff; border: 1px solid #e5e7eb; border-radius: 10px; padding: 28px; box-shadow: 0 1px 3px rgba(0,0,0,0.05);"">
        <h2 style=""color: #059669; text-align: center; margin-top: 0; margin-bottom: 20px; font-size: 22px;"">تطبيق ميزان — Mizan</h2>
        <p style=""font-size: 16px; margin: 0 0 12px 0;"">مرحباً {recipientName}،</p>
        <p style=""font-size: 15px; color: #4b5563; margin: 0 0 20px 0;"">تقريرك الدوري للدفعة <strong>#{batchNumber}</strong> جاهز.</p>
        <div style=""background-color: #ecfdf5; border: 1px solid #a7f3d0; border-radius: 8px; padding: 16px; text-align: center; margin: 20px 0;"">
            <p style=""margin: 0; font-size: 15px; color: #065f46; font-weight: bold;"">📄 تم إرفاق ملف التقرير (PDF) بهذه الرسالة</p>
            <p style=""margin: 6px 0 0 0; font-size: 13px; color: #047857;"">يتضمن ملخص المبيعات والمشتريات وجدول تفصيلي بالعمليات السبع الأخيرة.</p>
        </div>
        <p style=""font-size: 14px; color: #4b5563; margin: 0 0 20px 0;"">افتح المرفق وراجع العمليات، وتقاريرك السابقة موجودة في أي وقت في تطبيق ميزان.</p>
        <hr style=""border: none; border-top: 1px solid #e5e7eb; margin: 20px 0;"" />
        <div style=""font-size: 12px; color: #9ca3af; text-align: center; line-height: 1.6;"">
            <p style=""margin: 4px 0;"">هذه رسالة تلقائية من تطبيق ميزان. إذا كنت لا تتوقع هذه الرسالة، يمكنك تجاهلها بأمان.</p>
            <p style=""margin: 4px 0;"">تطبيق ميزان — الزقازيق، الشرقية، مصر</p>
            <p style=""margin: 4px 0;"">© {DateTime.UtcNow.Year} تطبيق ميزان. جميع الحقوق محفوظة.</p>
        </div>
    </div>
</body>
</html>";

            var result = await SendViaBrevoAsync(
                toEmail, subject, html, plainText,
                pdfBytes, $"mizan-report-batch-{batchNumber}.pdf",
                cancellationToken);

            if (result)
                _logger.LogInformation("✅ Periodic report #{BatchNumber} email sent successfully via Brevo to {Email}", batchNumber, toEmail);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "❌ Transient error sending periodic report email via Brevo to {Email}", toEmail);
            return false;
        }
    }

    /// <summary>وصف الاستحقاق بمصرية بسيطة: النهاردة/بكرة/بعد يومين/متأخر 3 أيام.</summary>
    private static string DueText(int daysUntilDue) => daysUntilDue switch
    {
        < 0 => Math.Abs(daysUntilDue) == 1
            ? "متأخر من امبارح"
            : $"متأخر {NotificationText.Days(Math.Abs(daysUntilDue))}",
        0 => "مستحق النهاردة",
        _ => $"مستحق {NotificationText.InDays(daysUntilDue)}"
    };
}
