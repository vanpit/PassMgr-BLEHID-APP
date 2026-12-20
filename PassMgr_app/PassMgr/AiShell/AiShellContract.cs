using System;
using System.Text.Json;

namespace PassMgr.AiShell;

public enum AiShellAction
{
    Execute,
    Wait,
    Finish
}

public sealed record AiShellResponse(AiShellAction Action, string Message, string? Command);

public static class AiShellContract
{
    public static AiShellResponse Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Model nie zwrócił odpowiedzi.");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Niepoprawna odpowiedź JSON modelu.");

        if (!root.TryGetProperty("action", out var actionElement) ||
            actionElement.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Odpowiedź modelu nie zawiera pola action.");
        var actionText = actionElement.GetString();
        var action = actionText switch
        {
            "execute" => AiShellAction.Execute,
            "wait" => AiShellAction.Wait,
            "finish" => AiShellAction.Finish,
            _ => throw new InvalidOperationException("Nieznana akcja odpowiedzi modelu.")
        };

        var message = root.TryGetProperty("message", out var messageElement) &&
                      messageElement.ValueKind == JsonValueKind.String
            ? messageElement.GetString() ?? ""
            : "";
        var command = root.TryGetProperty("command", out var commandElement) &&
                      commandElement.ValueKind == JsonValueKind.String
            ? commandElement.GetString()
            : null;

        if (action == AiShellAction.Execute)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new InvalidOperationException("Akcja execute nie zawiera polecenia.");
        }
        else if (!string.IsNullOrEmpty(command))
        {
            throw new InvalidOperationException("Akcja wait lub finish nie może zawierać pola command.");
        }
        return new AiShellResponse(action, message, command);
    }
}
