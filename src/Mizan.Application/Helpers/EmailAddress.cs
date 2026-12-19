using System.Net.Mail;

namespace Mizan.Application.Helpers;

/// <summary>
/// تحقق من شكل الإيميل بس (مش قابلية التسليم): نفس أسلوب Contact.SetContactEmail
/// مع شرط إن الدومين فيه نقطة وامتداد معقول، عشان "a@b" ما يعديش كقناة تذكير.
/// </summary>
public static class EmailAddress
{
    public static bool IsValidShape(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var email = raw.Trim().ToLowerInvariant();
        if (email.Length > 254 || email.Contains(' '))
            return false;

        try
        {
            var mailAddress = new MailAddress(email);
            if (mailAddress.Address != email)
                return false;
        }
        catch
        {
            return false;
        }

        var atIndex = email.LastIndexOf('@');
        if (atIndex <= 0)
            return false;

        var domain = email[(atIndex + 1)..];
        var lastDot = domain.LastIndexOf('.');
        return lastDot > 0 && domain.Length - lastDot - 1 >= 2;
    }
}
