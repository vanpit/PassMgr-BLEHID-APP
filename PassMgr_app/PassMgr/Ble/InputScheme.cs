using System;
using System.Collections.Generic;
using System.Linq;

namespace PassMgr.Ble;

public enum InputSchemeOperationType
{
    Login,
    Password,
    OldPassword,
    Tab,
    Enter,
    Delay
}

public sealed record InputSchemeOperation(InputSchemeOperationType Type, int DelayMs = 0);

public sealed record InputScheme(
    Guid Id,
    string Name,
    IReadOnlyList<InputSchemeOperation> Operations,
    string BackgroundColor,
    string Icon,
    int Order,
    int FormatVersion = 1)
{
    public string Description => InputSchemeRules.Describe(Operations);
};

public static class InputSchemeRules
{
    public const int MaximumSchemesPerEntry = 5;
    public const int MaximumOperations = 32;

    public static readonly Guid LoginPasswordEnterId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445501");
    public static readonly Guid PasswordId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445502");
    public static readonly Guid OldPasswordId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445503");
    public static readonly Guid PasswordEnterId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445504");
    public static readonly Guid LoginEnterDelayPasswordEnterId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445505");
    public static readonly Guid LoginEnterDelayPasswordId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445506");
    public static readonly Guid LoginTabTabPasswordEnterId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445507");
    public static readonly Guid LoginTabTabPasswordId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445508");
    public static readonly Guid LoginId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445509");
    public static readonly Guid LoginEnterId = Guid.Parse("D3B7A7A1-4F23-4C8E-9B71-112233445510");

    public static IReadOnlyList<InputScheme> CreateDefaults()
    {
        return new[]
        {
            Scheme(LoginPasswordEnterId, "Login + TAB + Hasło + ENTER",
                [Op(InputSchemeOperationType.Login), Op(InputSchemeOperationType.Tab), Op(InputSchemeOperationType.Password), Op(InputSchemeOperationType.Enter)],
                "#2563EB", "AccountKeyOutline", 0),
            Scheme(PasswordId, "Hasło", [Op(InputSchemeOperationType.Password)], "#15803D", "KeyOutline", 1),
            Scheme(OldPasswordId, "Stare hasło", [Op(InputSchemeOperationType.OldPassword)], "#C2410C", "KeyOutline", 2),
            Scheme(PasswordEnterId, "Hasło + ENTER",
                [Op(InputSchemeOperationType.Password), Op(InputSchemeOperationType.Enter)], "#7C3AED", "KeyOutline", 3),
            Scheme(LoginEnterDelayPasswordEnterId, "Login + ENTER + opóźnienie 1500 ms + Hasło + ENTER",
                [Op(InputSchemeOperationType.Login), Op(InputSchemeOperationType.Enter), Op(InputSchemeOperationType.Delay, 1500), Op(InputSchemeOperationType.Password), Op(InputSchemeOperationType.Enter)],
                "#A16207", "AccountKeyOutline", 4),
            Scheme(LoginEnterDelayPasswordId, "Login + ENTER + opóźnienie 1500 ms + Hasło",
                [Op(InputSchemeOperationType.Login), Op(InputSchemeOperationType.Enter), Op(InputSchemeOperationType.Delay, 1500), Op(InputSchemeOperationType.Password)],
                "#BE4141", "AccountKeyOutline", 5),
            Scheme(LoginTabTabPasswordEnterId, "Login + TAB + TAB + Hasło + ENTER",
                [Op(InputSchemeOperationType.Login), Op(InputSchemeOperationType.Tab), Op(InputSchemeOperationType.Tab), Op(InputSchemeOperationType.Password), Op(InputSchemeOperationType.Enter)],
                "#0F766E", "AccountKeyOutline", 6),
            Scheme(LoginTabTabPasswordId, "Login + TAB + TAB + Hasło",
                [Op(InputSchemeOperationType.Login), Op(InputSchemeOperationType.Tab), Op(InputSchemeOperationType.Tab), Op(InputSchemeOperationType.Password)],
                "#BE407C", "AccountKeyOutline", 7),
            Scheme(LoginId, "Login", [Op(InputSchemeOperationType.Login)], "#4F46E5", "AccountOutline", 8),
            Scheme(LoginEnterId, "Login + ENTER",
                [Op(InputSchemeOperationType.Login), Op(InputSchemeOperationType.Enter)], "#0E7490", "AccountOutline", 9)
        };
    }

    private static InputScheme Scheme(Guid id, string name, IReadOnlyList<InputSchemeOperation> operations,
        string color, string icon, int order) => new(id, name, operations, color, icon, order);
    private static InputSchemeOperation Op(InputSchemeOperationType type, int delay = 0) => new(type, delay);

    public static IReadOnlyList<InputScheme> Resolve(IReadOnlyList<Guid> ids, IEnumerable<InputScheme> schemes)
    {
        var byId = schemes.ToDictionary(scheme => scheme.Id);
        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
    }

    public static void ValidateIds(IReadOnlyList<Guid> ids, int? maximumCount = null)
    {
        if (ids is null || (maximumCount.HasValue && ids.Count > maximumCount.Value) ||
            ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Lista identyfikatorów schematów jest nieprawidłowa.");
    }

    public static void Validate(InputScheme scheme)
    {
        if (scheme.Id == Guid.Empty) throw new ArgumentException("Identyfikator schematu jest nieprawidłowy.");
        if (string.IsNullOrWhiteSpace(scheme.Name)) throw new ArgumentException("Nazwa schematu nie może być pusta.");
        if (scheme.Operations is null || scheme.Operations.Count is < 1 or > MaximumOperations)
            throw new ArgumentException("Schematu wpisywania zawiera od 1 do 32 operacji.");
        if (scheme.FormatVersion != 1) throw new ArgumentException("Nieobsługiwana wersja schematu.");
        if (scheme.Order < 0) throw new ArgumentException("Kolejność schematu jest nieprawidłowa.");
        if (!new[] { "AccountOutline", "KeyOutline", "AccountKeyOutline" }.Contains(scheme.Icon))
            throw new ArgumentException("Nieobsługiwana ikona schematu.");
        foreach (var operation in scheme.Operations)
        {
            if (operation.Type == InputSchemeOperationType.Delay &&
                operation.DelayMs is < 1 or > 5000)
                throw new ArgumentException("Jawne opóźnienie musi wynosić od 1 do 5000 ms.");
        }
    }

    public static string Describe(IReadOnlyList<InputSchemeOperation> operations)
    {
        return string.Join(" → ", operations.Select(operation => operation.Type switch
        {
            InputSchemeOperationType.Login => "Login",
            InputSchemeOperationType.Password => "Hasło",
            InputSchemeOperationType.OldPassword => "Stare hasło",
            InputSchemeOperationType.Tab => "TAB",
            InputSchemeOperationType.Enter => "ENTER",
            InputSchemeOperationType.Delay => $"{operation.DelayMs} ms",
            _ => throw new ArgumentException("Nieobsługiwana operacja schematu.")
        }));
    }

    public static IReadOnlyList<QuickActionStep> ToQuickActionSteps(
        InputScheme scheme, string username, string password, string? previousPassword)
    {
        var result = new List<QuickActionStep>(scheme.Operations.Count);
        foreach (var operation in scheme.Operations)
        {
            switch (operation.Type)
            {
                case InputSchemeOperationType.Login:
                    result.Add(new QuickActionStep(QuickActionStepType.Text, Text: username));
                    break;
                case InputSchemeOperationType.Password:
                    result.Add(new QuickActionStep(QuickActionStepType.Text, Text: password));
                    break;
                case InputSchemeOperationType.OldPassword:
                    if (string.IsNullOrEmpty(previousPassword))
                        throw new InvalidOperationException("Brak starego hasła.");
                    result.Add(new QuickActionStep(QuickActionStepType.Text, Text: previousPassword));
                    break;
                case InputSchemeOperationType.Tab:
                    result.Add(new QuickActionStep(QuickActionStepType.Key, "TAB"));
                    break;
                case InputSchemeOperationType.Enter:
                    result.Add(new QuickActionStep(QuickActionStepType.Key, "ENTER"));
                    break;
                case InputSchemeOperationType.Delay:
                    result.Add(new QuickActionStep(QuickActionStepType.Delay, DelayMs: operation.DelayMs));
                    break;
            }
        }
        return result;
    }
}
