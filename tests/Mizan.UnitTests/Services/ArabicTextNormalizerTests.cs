using Mizan.Application.DTOs.Assistant;
using Mizan.Application.Helpers;
using Xunit;

namespace Mizan.UnitTests.Services;

public class ArabicTextNormalizerTests
{
    [Theory]
    [InlineData("مُحَمَّدٌ", "محمد")]
    [InlineData("أَحْمَد", "احمد")]
    [InlineData("إبراهيم", "ابراهيم")]
    [InlineData("آية", "ايه")]
    [InlineData("فاطمة", "فاطمه")]
    [InlineData("مُصْطَفَى", "مصطفي")]
    [InlineData("  علي   حسن  ", "علي حسن")]
    public void Normalize_ShouldNormalizeArabicVariations(string input, string expected)
    {
        var result = ArabicTextNormalizer.Normalize(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("الاحمد", "احمد")]
    [InlineData("الشربيني", "شربيني")]
    [InlineData("المصري", "مصري")]
    public void StripDefiniteArticle_ShouldRemoveAlFromWords(string input, string expected)
    {
        var normalized = ArabicTextNormalizer.Normalize(input);
        var stripped = ArabicTextNormalizer.StripDefiniteArticle(normalized);
        Assert.Equal(expected, stripped);
    }

    [Fact]
    public void MatchContact_ExactMatch_ShouldReturnExact()
    {
        var contacts = new List<ContactLookupDto>
        {
            new() { Id = Guid.NewGuid(), Name = "أحمد محمد" },
            new() { Id = Guid.NewGuid(), Name = "محمود حسن" }
        };

        var match = ArabicTextNormalizer.MatchContact("احمد محمد", contacts);

        Assert.True(match.HasMatch);
        Assert.True(match.IsExact);
        Assert.Equal("أحمد محمد", match.MatchedContact!.Name);
    }

    [Fact]
    public void MatchContact_ContainsMatch_ShouldMatch()
    {
        var contacts = new List<ContactLookupDto>
        {
            new() { Id = Guid.NewGuid(), Name = "أحمد محمد علي" },
            new() { Id = Guid.NewGuid(), Name = "سعيد مصطفى" }
        };

        var match = ArabicTextNormalizer.MatchContact("أحمد محمد", contacts);

        Assert.True(match.HasMatch);
        Assert.Equal("أحمد محمد علي", match.MatchedContact!.Name);
    }

    [Fact]
    public void MatchContact_AmbiguousMatch_ShouldReturnMultipleOptions()
    {
        var contacts = new List<ContactLookupDto>
        {
            new() { Id = Guid.NewGuid(), Name = "أحمد محمد" },
            new() { Id = Guid.NewGuid(), Name = "أحمد علي" },
            new() { Id = Guid.NewGuid(), Name = "سعيد مصطفى" }
        };

        var match = ArabicTextNormalizer.MatchContact("أحمد", contacts);

        Assert.True(match.IsAmbiguous);
        Assert.Equal(2, match.AmbiguousMatches.Count);
    }

    [Fact]
    public void MatchContact_FuzzyMatch_ShouldMatchWithMinorTypos()
    {
        var contacts = new List<ContactLookupDto>
        {
            new() { Id = Guid.NewGuid(), Name = "عبد الرحمن" },
            new() { Id = Guid.NewGuid(), Name = "محمود حسن" }
        };

        // Typo: عبدالرحمان
        var match = ArabicTextNormalizer.MatchContact("عبدالرحمان", contacts);

        Assert.True(match.HasMatch);
        Assert.Equal("عبد الرحمن", match.MatchedContact!.Name);
    }

    [Fact]
    public void MatchContact_NoMatch_ShouldReturnNoMatch()
    {
        var contacts = new List<ContactLookupDto>
        {
            new() { Id = Guid.NewGuid(), Name = "أحمد محمد" },
            new() { Id = Guid.NewGuid(), Name = "محمود حسن" }
        };

        var match = ArabicTextNormalizer.MatchContact("جورج وليم", contacts);

        Assert.False(match.HasMatch);
        Assert.False(match.IsAmbiguous);
    }
}
