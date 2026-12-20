using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PassMgr.AiShell;

public sealed class LmStudioClient : IDisposable
{
    private static readonly TimeSpan ModelsTimeout = TimeSpan.FromSeconds(30);
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => _http.Dispose();

    public static Uri NormalizeBaseUri(string address)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Niepoprawny adres serwera LM Studio. Podaj adres HTTP lub HTTPS bez danych logowania, parametrów i fragmentu.");
        var path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            path += "/v1";
        return new UriBuilder(uri) { Path = path + "/" }.Uri;
    }

    public async Task<IReadOnlyList<string>> GetModelsAsync(string address, string? apiKey,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, new Uri(NormalizeBaseUri(address), "models"), apiKey);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ModelsTimeout);
        try
        {
            using var response = await _http.SendAsync(request, timeoutSource.Token);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(timeoutSource.Token);
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new LmStudioResponseException("Niepoprawna lista modeli LM Studio.", response.StatusCode);
                var models = new List<string>();
                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new LmStudioResponseException("Niepoprawna lista modeli LM Studio.", response.StatusCode);
                    var model = item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                        ? id.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(model)) models.Add(model);
                }
                if (models.Count == 0)
                    throw new LmStudioResponseException("Serwer nie udostępnia żadnych modeli.", response.StatusCode);
                return models;
            }
            catch (JsonException ex)
            {
                throw new LmStudioResponseException("Niepoprawna odpowiedź JSON z listą modeli.", response.StatusCode, ex);
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            throw new TimeoutException($"Przekroczono limit {ModelsTimeout.TotalSeconds:0} sekund podczas pobierania modeli.", ex);
        }
    }

    public static string FormatConnectionError(string address, string? apiKey, Exception exception)
    {
        string endpoint;
        try
        {
            endpoint = new Uri(NormalizeBaseUri(address), "models").AbsoluteUri;
        }
        catch (ArgumentException)
        {
            endpoint = "niedostępny — niepoprawny adres serwera";
        }

        var details = new StringBuilder();
        details.AppendLine($"Endpoint: {endpoint}");
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            var statusCode = current switch
            {
                HttpRequestException httpError => httpError.StatusCode,
                LmStudioResponseException responseError => responseError.StatusCode,
                _ => null
            };
            if (statusCode is { } status)
                details.AppendLine($"Kod HTTP: {(int)status} ({status})");
            details.AppendLine($"{current.GetType().Name}: {current.Message}");
        }

        var result = details.ToString().TrimEnd();
        if (!string.IsNullOrEmpty(apiKey))
        {
            result = result.Replace(apiKey, "[ukryto]", StringComparison.OrdinalIgnoreCase);
            var encodedKey = Uri.EscapeDataString(apiKey);
            if (!string.Equals(encodedKey, apiKey, StringComparison.Ordinal))
                result = result.Replace(encodedKey, "[ukryto]", StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    public async Task<string> ChatAsync(string address, string? apiKey, string model,
        IReadOnlyList<ChatMessage> messages, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var payload = new
        {
            model,
            messages = messages.Select(message => new { role = message.Role, content = message.Content }).ToArray(),
            temperature = 0.1,
            response_format = new
            {
                type = "json_schema",
                json_schema = new
                {
                    name = "passmgr_ai_shell",
                    strict = true,
                    schema = new
                    {
                        type = "object",
                        properties = new
                        {
                            message = new { type = "string" },
                            action = new { type = "string", @enum = new[] { "execute", "wait", "finish" } },
                            command = new { type = new[] { "string", "null" } }
                        },
                        required = new[] { "message", "action", "command" },
                        additionalProperties = false
                    }
                }
            }
        };
        var uri = new Uri(NormalizeBaseUri(address), "chat/completions");
        using var request = CreateRequest(HttpMethod.Post, uri, apiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token);
        var body = await response.Content.ReadAsStringAsync(timeoutSource.Token);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode is 400 or 422)
            {
                var fallback = new
                {
                    model,
                    messages = messages.Select(message => new { role = message.Role, content = message.Content }).ToArray(),
                    temperature = 0.1
                };
                using var fallbackRequest = CreateRequest(HttpMethod.Post, uri, apiKey);
                fallbackRequest.Content = new StringContent(JsonSerializer.Serialize(fallback), Encoding.UTF8, "application/json");
                using var fallbackResponse = await _http.SendAsync(fallbackRequest, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token);
                var fallbackBody = await fallbackResponse.Content.ReadAsStringAsync(timeoutSource.Token);
                if (!fallbackResponse.IsSuccessStatusCode)
                    throw new InvalidOperationException($"LM Studio zwrócił błąd API: {(int)fallbackResponse.StatusCode}.");
                body = fallbackBody;
            }
            else
            {
                throw new InvalidOperationException($"LM Studio zwrócił błąd API: {(int)response.StatusCode}.");
            }
        }
        using var document = JsonDocument.Parse(body);
        var choices = document.RootElement.GetProperty("choices");
        var content = choices[0].GetProperty("message").GetProperty("content").GetString();
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("Model zwrócił pustą odpowiedź.");
        return content;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string? apiKey)
    {
        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }
}

public sealed class LmStudioResponseException(string message, HttpStatusCode statusCode, Exception? innerException = null)
    : Exception(message, innerException)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

public sealed record ChatMessage(string Role, string Content);
