namespace MailChecker.Core.Models;

/// <summary>
/// Typography and spacing metrics (at 96 DPI) for a tray context menu size preset.
/// </summary>
public readonly record struct TrayMenuSizeSpec(
    float FontSizePt,
    int ItemVerticalPadding96,
    int MenuVerticalPadding96,
    int SeparatorVerticalMargin96,
    int IconSize96);

/// <summary>
/// Supported tray menu size presets with Small as the default.
/// </summary>
public static class TrayMenuSizes
{
    public const string Small = "small";
    public const string Medium = "medium";
    public const string Large = "large";
    public const string Default = Small;

    public static readonly TrayMenuSizeSpec SmallSpec = new(
        FontSizePt: 8.5f,
        ItemVerticalPadding96: 2,
        MenuVerticalPadding96: 3,
        SeparatorVerticalMargin96: 0,
        IconSize96: 14);

    public static readonly TrayMenuSizeSpec MediumSpec = new(
        FontSizePt: 10f,
        ItemVerticalPadding96: 5,
        MenuVerticalPadding96: 4,
        SeparatorVerticalMargin96: 0,
        IconSize96: 16);

    public static readonly TrayMenuSizeSpec LargeSpec = new(
        FontSizePt: 11.5f,
        ItemVerticalPadding96: 7,
        MenuVerticalPadding96: 5,
        SeparatorVerticalMargin96: 2,
        IconSize96: 18);

    public static string Normalize(string? size)
    {
        if (string.IsNullOrWhiteSpace(size))
        {
            return Default;
        }

        var trimmed = size.Trim();
        if (trimmed.Equals(Medium, StringComparison.OrdinalIgnoreCase))
        {
            return Medium;
        }

        if (trimmed.Equals(Large, StringComparison.OrdinalIgnoreCase))
        {
            return Large;
        }

        return Default;
    }

    public static TrayMenuSizeSpec GetSpec(string? size) =>
        Normalize(size) switch
        {
            Medium => MediumSpec,
            Large => LargeSpec,
            _ => SmallSpec
        };
}
