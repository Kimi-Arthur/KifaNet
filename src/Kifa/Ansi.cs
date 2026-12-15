using System.Diagnostics.CodeAnalysis;

namespace Kifa;

// Standard terminal escape sequences:
// - ECMA-48 (5th ed.) / ISO/IEC 6429: https://ecma-international.org/publications-and-standards/standards/ecma-48/
// - XTerm Control Sequences: https://invisible-island.net/xterm/ctlseqs/ctlseqs.html
public static class Ansi {
    // ECMA-48 Section 8.3.48 (ESC, 0x1B) and Section 8.3.3 (BEL, 0x07, used by XTerm as OSC terminator).
    public const string Esc = "\e";
    public const string Bel = "\a";

    // ECMA-48 Section 8.3.16: Control Sequence Introducer (CSI = ESC '[').
    public const string CsiPrefix = $"{Esc}[";

    public static string Csi(string sequence) => $"{CsiPrefix}{sequence}";

    // ECMA-48 Section 8.3.89: Operating System Command (OSC = ESC ']' ... BEL).
    public const string OscPrefix = $"{Esc}]";

    public static string Osc(string command) => $"{OscPrefix}{command}{Bel}";

    public static string Osc(int code, string payload) => Osc($"{code};{payload}");

    // Strips control characters (ESC, BEL, CR) and flattens LF so arbitrary text cannot break OSC sequences.
    public static string SanitizeOscText(string text)
        => text.Replace(Esc, "").Replace(Bel, "").Replace("\r", "").Replace("\n", " ");

    // XTerm Control Sequences (XTWINOPS): save/restore window title on the terminal title stack.
    public static readonly string PushTitle = Csi("22;2t");
    public static readonly string PopTitle = Csi("23;2t");

    // XTerm Control Sequences (OSC 2): set window / tmux pane title.
    const int SetTitleOscCode = 2;

    public static string SetTitle(string title) => Osc(SetTitleOscCode, SanitizeOscText(title));

    // ECMA-48 Section 8.3.117: Select Graphic Rendition (SGR = CSI n 'm').
    public static readonly string Reset = Sgr(0);

    public static string Sgr(int code) => Csi($"{code}m");

    public static string Foreground(AnsiColor color) => Sgr((int) color);

    // ECMA-48 / aixterm background color SGR codes are offset by +10 from foreground codes (40-47, 100-107).
    const int BackgroundColorOffset = 10;

    public static string Background(AnsiColor color) => Sgr((int) color + BackgroundColorOffset);

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Colored(string? text, AnsiColor color) {
        if (text == null || text.Length == 0) {
            return text;
        }

        var colorCode = Foreground(color);
        // SGR 0 resets all active styles; re-apply outer color after any inner resets so nested colors keep outer styling.
        var content = text.Replace(Reset, $"{Reset}{colorCode}");
        return $"{colorCode}{content}{Reset}";
    }
}
