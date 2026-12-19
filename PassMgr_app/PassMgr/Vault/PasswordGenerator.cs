using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PassMgr.Ble;

namespace PassMgr.Vault;

public static class PasswordGenerator
{
    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Digits = "0123456789";
    private const string Special = "!@#$%^&*()-_=+[]{};:,.?/\\|~";

    public static string? GetValidationError(PasswordGeneratorSettings settings)
    {
        if (settings.CustomCharacters is null)
            return "Pole własnych znaków zawiera nieprawidłową wartość.";
        if (settings.Length is < 8 or > 64)
            return "Długość hasła musi wynosić od 8 do 64 znaków.";
        var unsupported = HidCharacterRules.DescribeUnsupportedCharacters(settings.CustomCharacters);
        if (unsupported.Length > 0)
            return "Nieobsługiwane znaki: " + unsupported + ". Dongiel obsługuje drukowalne ASCII.";
        if (GetEffectiveCharacterPool(settings).Length == 0)
            return "Wybierz co najmniej jedną kategorię lub wpisz własne znaki.";
        return null;
    }

    public static string GetEffectiveCharacterPool(PasswordGeneratorSettings settings)
    {
        var pool = new StringBuilder();
        if (settings.IncludeLowercase) pool.Append(Lower);
        if (settings.IncludeUppercase) pool.Append(Upper);
        if (settings.IncludeDigits) pool.Append(Digits);
        if (settings.IncludeSpecial) pool.Append(Special);
        pool.Append(settings.CustomCharacters);
        return new string(pool.ToString().Distinct().ToArray());
    }

    public static string Generate() => Generate(PasswordGeneratorSettings.Default);

    public static string Generate(PasswordGeneratorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var error = GetValidationError(settings);
        if (error is not null) throw new ArgumentException(error, nameof(settings));

        var required = new StringBuilder();
        if (settings.IncludeLowercase) required.Append(Pick(Lower));
        if (settings.IncludeUppercase) required.Append(Pick(Upper));
        if (settings.IncludeDigits) required.Append(Pick(Digits));
        if (settings.IncludeSpecial) required.Append(Pick(Special));
        if (settings.CustomCharacters.Length > 0) required.Append(Pick(settings.CustomCharacters.Distinct().ToArray()));

        var pool = GetEffectiveCharacterPool(settings);
        var chars = new char[settings.Length];
        required.CopyTo(0, chars, 0, required.Length);
        for (var i = required.Length; i < chars.Length; i++) chars[i] = Pick(pool);
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars);
    }

    private static char Pick(string alphabet) => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
    private static char Pick(char[] alphabet) => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
}
