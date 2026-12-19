using System.Text.Json.Serialization;

namespace PassMgr.Vault;

public sealed record PasswordGeneratorSettings
{
    public bool IncludeLowercase { get; init; } = true;
    public bool IncludeUppercase { get; init; } = true;
    public bool IncludeDigits { get; init; } = true;
    public bool IncludeSpecial { get; init; } = true;
    public string CustomCharacters { get; init; } = "";
    public int Length { get; init; } = 20;

    public static PasswordGeneratorSettings Default { get; } = new();
    [JsonIgnore]
    public bool IsDefault => this == Default;
}
