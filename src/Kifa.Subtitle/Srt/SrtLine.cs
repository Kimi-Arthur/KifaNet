using System;
using Kifa.Subtitle.Ass;
using NLog;

namespace Kifa.Subtitle.Srt;

public class SrtLine {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public int Index { get; set; }
    public TimeSpan StartTime { get; set; }
    public TimeSpan EndTime { get; set; }
    public SrtTextElement Text { get; set; } = new();

    public static SrtLine Parse(string s) {
        Logger.Trace($"Parsing srt line: {s}");
        var normalized = s.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
        var lines = normalized.Split('\n', 3, StringSplitOptions.RemoveEmptyEntries);
        var times = lines[1].Replace(',', '.').Split(new[] { " --> " }, StringSplitOptions.None);
        return new SrtLine {
            Index = int.Parse(lines[0].Trim()),
            StartTime = TimeSpan.Parse(times[0].Trim()),
            EndTime = TimeSpan.Parse(times[1].Trim().Split(' ')[0]),
            Text = new SrtTextElement {
                Content = lines.Length == 3 ? lines[2] : ""
            }
        };
    }

    public AssDialogue ToAss() => SrtAssFormatter.FormatSrtCueToAss(StartTime, EndTime, Text.ToString());

    public override string ToString()
        => $"{Index}\n" + $"{StartTime:hh\\:mm\\:ss\\,fff} --> {EndTime:hh\\:mm\\:ss\\,fff}\n" +
           $"{string.Join("", Text)}";
}
