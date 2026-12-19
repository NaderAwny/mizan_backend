namespace Mizan.Core.Entities;

/// <summary>
/// فلو شركة صاحب المحل (مرحلة 1): تعريف مرئي محفوظ كـ JSON.
/// لا تنفيذ ولا إرسال في هذه المرحلة؛ الحفظ والتجربة الجافة فقط.
/// </summary>
public class CompanyFlow
{
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public bool Enabled { get; private set; }
    public string DefinitionJson { get; private set; } = "{}";
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public User? Owner { get; private set; }

    private CompanyFlow() { } // Required for EF Core

    public static CompanyFlow Create(Guid ownerUserId, string name, bool enabled, string definitionJson)
    {
        var now = DateTime.UtcNow;
        return new CompanyFlow
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            Name = name,
            Enabled = enabled,
            DefinitionJson = definitionJson,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Update(string name, bool enabled, string definitionJson)
    {
        Name = name;
        Enabled = enabled;
        DefinitionJson = definitionJson;
        UpdatedAt = DateTime.UtcNow;
    }
}
