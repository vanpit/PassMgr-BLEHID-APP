using System.Text;
using PassMgr.Themes;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace PassMgr.ViewModels;

internal static class EntryColorPalette
{
    internal readonly record struct Colors(IBrush Foreground, IBrush Background, IBrush Border);

    private static readonly Colors[] Palette =
    {
        Create("#2DD4BF", "#173C40"),
        Create("#60A5FA", "#1C3555"),
        Create("#A78BFA", "#32294E"),
        Create("#F472B6", "#48283F"),
        Create("#FB923C", "#473022"),
        Create("#4ADE80", "#193D30"),
        Create("#FBBF24", "#43371F"),
        Create("#22D3EE", "#163B49"),
        Create("#FB7185", "#482A35"),
        Create("#818CF8", "#292F50"),
        Create("#A3E635", "#303D23"),
        Create("#C084FC", "#3B2850")
    };

    internal static Colors ForEntry(string? title, string? username) =>
        ForKey(Normalize(title) + "\0" + Normalize(username), mixBits: true);

    internal static Colors ForAction(string? name) => ForKey(Normalize(name), mixBits: false);

    private static string Normalize(string? value) => value?.Trim().ToUpperInvariant() ?? "";

    private static Colors Create(string foreground, string background)
    {
        var color = Color.Parse(foreground);
        return new Colors(new ImmutableSolidColorBrush(color), SurfaceBrushes.Get(Color.Parse(background)),
            new ImmutableSolidColorBrush(color, 0.4));
    }

    private static Colors ForKey(string key, bool mixBits)
    {
        uint hash = 2166136261;
        foreach (var value in Encoding.UTF8.GetBytes(key))
            hash = unchecked((hash ^ value) * 16777619);
        if (mixBits) hash ^= hash >> 13;
        int index = (int)(hash % (uint)Palette.Length);
        return Palette[index];
    }
}
