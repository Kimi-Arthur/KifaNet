using System;

namespace Kifa.Tools;

public static class ConsoleProgressManager {
    const long MinUpdateIntervalMs = 200;

    static readonly object Lock = new();
    static bool titleSaved;
    static long lastUpdateTick;

    public static bool IsEnabled => !Console.IsErrorRedirected && Environment.UserInteractive;

    public static void Update(int current, int total, string? message = null, bool force = false) {
        if (total <= 0) {
            return;
        }

        var percent = current * 100 / total;
        Update($"{current}/{total} ({percent}%){string.FormatOrEmpty($" {message}")}",
            force: force || current >= total);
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
                Console.Error.Write(Ansi.PushTitle);
                titleSaved = true;
            }

            lastUpdateTick = now;
            Console.Error.Write(Ansi.SetTitle(status));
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

            Console.Error.Write(Ansi.PopTitle);
            titleSaved = false;
        }
    }
}
