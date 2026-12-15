namespace Kifa;

// Standard foreground SGR color codes:
// - ECMA-48 (5th ed.) Section 8.3.117 (30-37): https://ecma-international.org/publications-and-standards/standards/ecma-48/
// - XTerm / aixterm 16-color bright foregrounds (90-97): https://invisible-island.net/xterm/ctlseqs/ctlseqs.html
public enum AnsiColor {
    Black = 30,
    Red = 31,
    Green = 32,
    Yellow = 33,
    Blue = 34,
    Magenta = 35,
    Cyan = 36,
    White = 37,
    BrightBlack = 90,
    BrightRed = 91,
    BrightGreen = 92,
    BrightYellow = 93,
    BrightBlue = 94,
    BrightMagenta = 95,
    BrightCyan = 96,
    BrightWhite = 97
}
