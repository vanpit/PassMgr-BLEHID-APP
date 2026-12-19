using Android.Content;
using Android.Text;
using System;
using System.Text.RegularExpressions;

namespace PassMgr.Android;

internal static class SharedTextNormalizer
{
    public static string? Read(Intent? intent)
    {
        if (intent?.Action != Intent.ActionSend ||
            (intent.Type != "text/plain" && intent.Type != "text/html")) return null;

        var sequence = intent.GetCharSequenceExtraFormatted(Intent.ExtraText);
        var text = sequence?.ToString();
        var html = intent.GetStringExtra(Intent.ExtraHtmlText);
        if (text is not null && (intent.Type != "text/html" || html is not null ||
            sequence is ISpanned || Uri.TryCreate(text, UriKind.Absolute, out _) || !LooksLikeHtml(text)))
            return text;

        html ??= text;
        return html is null ? null : SharedHtmlText.Convert(html);
    }

    private static bool LooksLikeHtml(string text) =>
        Regex.IsMatch(text, @"</?[a-zA-Z][^>]*>|&(?:[a-zA-Z][a-zA-Z0-9]+|#[0-9]+|#[xX][0-9a-fA-F]+);");
}
