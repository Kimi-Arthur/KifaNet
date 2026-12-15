using System;
using System.Diagnostics.CodeAnalysis;

namespace Kifa;

public static class ConsoleColorExtensions {
    public static bool? ForceEnabled { get; set; }

    public static bool Enabled =>
        ForceEnabled ?? (!Console.IsOutputRedirected &&
                        Environment.GetEnvironmentVariable("NO_COLOR") == null);

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Colored(this string? text, AnsiColor color)
        => Enabled ? Ansi.Colored(text, color) : text;

    const AnsiColor TraceColor = AnsiColor.White;

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Trace(this string? text) => text.Colored(TraceColor);

    const AnsiColor DebugColor = AnsiColor.BrightWhite;

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Debug(this string? text) => text.Colored(DebugColor);

    const AnsiColor InfoColor = AnsiColor.Green;

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Info(this string? text) => text.Colored(InfoColor);

    const AnsiColor WarnColor = AnsiColor.Yellow;

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Warn(this string? text) => text.Colored(WarnColor);

    const AnsiColor ErrorColor = AnsiColor.Magenta;

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Error(this string? text) => text.Colored(ErrorColor);

    const AnsiColor FatalColor = AnsiColor.Red;

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Fatal(this string? text) => text.Colored(FatalColor);
}
