using System;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PassMgr;

public static class SharedHtmlText
{
    private static readonly Regex Tags = new(
        "<!--[\\s\\S]*?-->|<![^>]*>|</?(?<tag>[a-zA-Z][a-zA-Z0-9:-]*)(?:\"[^\"]*\"|'[^']*'|[^'\">])*>",
        RegexOptions.CultureInvariant);

    public static string Convert(string html)
    {
        var result = new StringBuilder(html.Length);
        var position = 0;
        foreach (Match match in Tags.Matches(html))
        {
            result.Append(html, position, match.Index - position);
            position = match.Index + match.Length;
            var tag = match.Groups["tag"].Value;
            if (tag.Equals("br", StringComparison.OrdinalIgnoreCase))
                result.Append('\n');
            else if (match.Value.StartsWith("</", StringComparison.Ordinal))
            {
                if (tag.Equals("p", StringComparison.OrdinalIgnoreCase))
                    AppendNewlines(result, 2);
                else if (tag.Equals("div", StringComparison.OrdinalIgnoreCase) ||
                         tag.Equals("li", StringComparison.OrdinalIgnoreCase) ||
                         tag.Equals("tr", StringComparison.OrdinalIgnoreCase) ||
                         tag.Equals("pre", StringComparison.OrdinalIgnoreCase) ||
                         tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase) ||
                         Regex.IsMatch(tag, @"^h[1-6]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    AppendNewlines(result, 1);
            }
        }
        result.Append(html, position, html.Length - position);
        return WebUtility.HtmlDecode(result.ToString());
    }

    private static void AppendNewlines(StringBuilder text, int count)
    {
        var existing = 0;
        for (var i = text.Length - 1; i >= 0 && text[i] == '\n'; i--) existing++;
        for (var i = existing; i < count; i++) text.Append('\n');
    }
}
