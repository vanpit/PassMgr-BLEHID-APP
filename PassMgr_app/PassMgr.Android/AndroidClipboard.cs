using System;
using System.Collections.Generic;
using Android.App;
using Android.Content;
using Android.Text;

namespace PassMgr.Android;

internal static class AndroidClipboard
{
    public static string? ReadText(Activity activity)
    {
        var focused = activity.HasWindowFocus;
        bool? hasPrimaryClip = null;
        int? itemCount = null;
        var mimeTypes = new List<string>();
        var result = "error";
        try
        {
            var clipboard = (global::Android.Content.ClipboardManager?)activity.GetSystemService(Context.ClipboardService)
                ?? throw new InvalidOperationException("Schowek Androida jest niedostępny.");
            var clip = clipboard.PrimaryClip;
            hasPrimaryClip = clip is not null;
            if (clip is null)
            {
                result = "no-clip";
                return null;
            }

            var description = clip.Description;
            if (description is not null)
                for (var i = 0; i < description.MimeTypeCount; i++)
                    mimeTypes.Add(description.GetMimeType(i) ?? "(unknown)");

            itemCount = clip.ItemCount;
            string? emptyText = null;
            for (var i = 0; i < itemCount; i++)
            {
                var item = clip.GetItemAt(i);
                if (item is null ||
                    (description?.HasMimeType("text/*") != true && item.Text is null && item.HtmlText is null))
                    continue;

                var text = item.CoerceToText(activity)?.ToString();
                if (string.IsNullOrEmpty(text) && item.Text is null && item.HtmlText is { Length: > 0 } html)
                    text = Html.FromHtml(html, FromHtmlOptions.ModeCompact)?.ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    result = "text";
                    return text;
                }
                if (text is not null) emptyText = text;
            }

            result = emptyText is null ? "no-text" : "empty-text";
            return emptyText;
        }
        finally
        {
            global::Android.Util.Log.Info("PassMgr.Clipboard",
                $"Fallback; windowFocus={focused}; primaryClip={hasPrimaryClip}; items={itemCount}; " +
                $"mimeTypes=[{string.Join(", ", mimeTypes)}]; nativeResult={result}.");
        }
    }
}
