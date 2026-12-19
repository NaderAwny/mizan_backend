using System.Text.Json;
using Mizan.Core.Entities;

namespace Mizan.Application.Helpers;

/// <summary>
/// قائمة منع التواصل من إعدادات فريق الوكلاء (أرقام مطبعة لصيغة مصرية أو أسماء).
/// مصدر واحد للحقيقة: وكيل التحصيل في القائمة والتذكير الفعلي بيحترموها بنفس الطريقة.
/// </summary>
public static class DoNotContactList
{
    public static List<string> Parse(AgentSettings? settings)
    {
        if (settings == null)
            return new List<string>();

        try
        {
            return JsonSerializer.Deserialize<List<string>>(settings.DoNotContactJson)
                   ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    public static bool Contains(
        List<string> doNotContact,
        string name,
        string? normalizedPhone,
        string? rawPhone)
    {
        if (doNotContact.Count == 0)
            return false;

        return doNotContact.Any(entry =>
            string.Equals(entry, name, StringComparison.OrdinalIgnoreCase) ||
            (normalizedPhone != null && string.Equals(
                EgyptianPhone.TryNormalize(entry) ?? entry, normalizedPhone, StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(rawPhone) &&
             string.Equals(entry, rawPhone, StringComparison.Ordinal)));
    }
}
