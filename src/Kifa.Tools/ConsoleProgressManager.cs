using System;

namespace Kifa.Tools;

public static class ConsoleProgressManager {
    const long MinUpdateIntervalMs = 200;

    static readonly object Lock = new();
    static bool titleSaved;
    static long lastUpdateTick;

    public static bool IsEnabled => !Console.IsErrorRedirected && Environment.UserInteractive;

    public static void Update(int current, int total, string? message = null) {
        if (total <= 0) {
            return;
        }

        var percent = current * 100 / total;
        Update($"{current}/{total} ({percent}%){string.FormatOrEmpty($" {message}")}",
            force: current >= total);
    }

    public static void Update(string status, bool force = false) {
        if (!IsEnabled) {
            return;
        }

        lock (Lock) {
            var now = Environment.TickCount64;
            if (!force && titleSaved && now - lastUpdateTick < MinUpdateIntervalMs) {
                return;
            }

            if (!titleSaved) {
                Console.Error.Write("\x1b[22;2t");
                titleSaved = true;
            }

            lastUpdateTick = now;
            // Strip control characters so they cannot break the OSC 2 sequence.
            var sanitized = status.Replace("\x1b", "").Replace("\x07", "").Replace("\n", " ")
                .Replace("\r", "");
            Console.Error.Write($"\x1b]2;{sanitized}\x07");
        }
    }

    public static void Clear() {
        if (!IsEnabled) {
            return;
        }

        lock (Lock) {
            if (!titleSaved) {
                return;
            }

            Console.Error.Write("\x1b[23;2t");
            titleSaved = false;
        }
    }
}
