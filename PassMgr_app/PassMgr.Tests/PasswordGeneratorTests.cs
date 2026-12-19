using PassMgr.Vault;

namespace PassMgr.Tests;

public class PasswordGeneratorTests
{
    [Fact]
    public void DefaultAndBoundaryLengthsAreExactAndIncludeEnabledCategories()
    {
        var defaults = PasswordGenerator.Generate();
        Assert.Equal(20, defaults.Length);
        Assert.Contains(defaults, char.IsAsciiLetterLower);
        Assert.Contains(defaults, char.IsAsciiLetterUpper);
        Assert.Contains(defaults, char.IsAsciiDigit);
        Assert.Contains(defaults, c => !char.IsAsciiLetterOrDigit(c));

        foreach (var length in new[] { 8, 64 })
            Assert.Equal(length, PasswordGenerator.Generate(new PasswordGeneratorSettings { Length = length }).Length);
    }

    [Theory]
    [InlineData(true, false, false, false, "abcdefghijklmnopqrstuvwxyz")]
    [InlineData(false, true, false, false, "ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
    [InlineData(false, false, true, false, "0123456789")]
    [InlineData(false, false, false, true, "!@#$%^&*()-_=+[]{};:,.?/\\|~")]
    public void EachStandardCategoryCanBeGeneratedIndependently(
        bool lowercase, bool uppercase, bool digits, bool special, string expectedPool)
    {
        var settings = new PasswordGeneratorSettings
        {
            IncludeLowercase = lowercase,
            IncludeUppercase = uppercase,
            IncludeDigits = digits,
            IncludeSpecial = special
        };

        var password = PasswordGenerator.Generate(settings);
        Assert.Equal(20, password.Length);
        Assert.All(password, character => Assert.Contains(character, expectedPool));
    }

    [Fact]
    public void CustomPoolIsSupportedAloneAndCombinedWithoutDuplicates()
    {
        var customOnly = new PasswordGeneratorSettings
        {
            IncludeLowercase = false,
            IncludeUppercase = false,
            IncludeDigits = false,
            IncludeSpecial = false,
            CustomCharacters = "@#$%&!?123",
            Length = 8
        };
        var customPassword = PasswordGenerator.Generate(customOnly);
        Assert.Equal(8, customPassword.Length);
        Assert.Contains(customPassword, customOnly.CustomCharacters.Contains);

        var combined = new PasswordGeneratorSettings { CustomCharacters = "aaA!!1" };
        var pool = PasswordGenerator.GetEffectiveCharacterPool(combined);
        Assert.Equal(pool.Length, pool.Distinct().Count());
        var generated = PasswordGenerator.Generate(combined);
        Assert.Contains(generated, char.IsAsciiLetterLower);
        Assert.Contains(generated, char.IsAsciiLetterUpper);
        Assert.Contains(generated, char.IsAsciiDigit);
        Assert.Contains(generated, c => "!@#$%^&*()-_=+[]{};:,.?/\\|~".Contains(c));
        Assert.Contains(generated, combined.CustomCharacters.Contains);
    }

    [Theory]
    [InlineData("é")]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\t")]
    [InlineData("🙂")]
    public void RejectsUnsupportedOrControlCharacters(string customCharacters)
    {
        var settings = new PasswordGeneratorSettings { CustomCharacters = customCharacters };
        var error = PasswordGenerator.GetValidationError(settings);

        Assert.NotNull(error);
        Assert.Contains("Nieobsługiwane znaki", error);
        Assert.Throws<ArgumentException>(() => PasswordGenerator.Generate(settings));
    }

    [Fact]
    public void RejectsAnEmptyEffectivePool()
    {
        var settings = new PasswordGeneratorSettings
        {
            IncludeLowercase = false,
            IncludeUppercase = false,
            IncludeDigits = false,
            IncludeSpecial = false
        };

        Assert.Contains("Wybierz", PasswordGenerator.GetValidationError(settings));
        Assert.Throws<ArgumentException>(() => PasswordGenerator.Generate(settings));
    }
}
