using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Kifa.Subtitle.Ass;

namespace Kifa.Subtitle.Srt;

public enum ZhJaLineOrder {
    None = 0,
    ZhFirst = 1,
    JaFirst = 2
}

public static class SrtAssFormatter {
    static readonly Regex HtmlTagPattern =
        new(@"<(/?)([A-Za-z][A-Za-z0-9]*)\b([^>]*)>", RegexOptions.Compiled);

    static readonly Regex AssTagStripPattern = new(@"\{[^}]*\}", RegexOptions.Compiled);

    public static string StripTags(string text)
        => HtmlTagPattern.Replace(AssTagStripPattern.Replace(text, ""), "").Trim();

    static readonly Regex HanPattern =
        new(@"[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]", RegexOptions.Compiled);

    public static bool HasHan(string text) => HanPattern.IsMatch(text);

    static readonly Regex KanaPattern =
        new(@"[\u3040-\u309F\u30A0-\u30FF]", RegexOptions.Compiled);

    public static bool HasKana(string text) => KanaPattern.IsMatch(text);

    static readonly Regex LatinOrCyrillicPattern =
        new(@"[A-Za-z\u00C0-\u024F\u0400-\u04FF]", RegexOptions.Compiled);

    public static bool HasLatinOrCyrillic(string text) => LatinOrCyrillicPattern.IsMatch(text);

    public static bool IsJapaneseLangCode(string? langCode) {
        if (string.IsNullOrWhiteSpace(langCode)) {
            return false;
        }

        var norm = langCode.Trim().ToLowerInvariant();
        return norm is "ja" or "jp" or "jpn" or "jap" || norm.StartsWith("ja-") ||
               norm.StartsWith("ja_");
    }

    public static bool IsChineseLangCode(string? langCode) {
        if (string.IsNullOrWhiteSpace(langCode)) {
            return false;
        }

        var norm = langCode.Trim().ToLowerInvariant();
        return norm is "zh" or "chi" or "zho" or "chs" or "cht" or "cn" ||
               norm.StartsWith("zh-") || norm.StartsWith("zh_");
    }

    public static AssDialogue FormatSrtCueToAss(TimeSpan start, TimeSpan end, string rawContent,
        int playResX = AssScriptInfoSection.PreferredPlayResX,
        int playResY = AssScriptInfoSection.PreferredPlayResY, int? marginLrOverride = null,
        string? langHint = null, ZhJaLineOrder zhJaOrder = ZhJaLineOrder.None) {
        var (primary, secondary, posTag, secIsJa) =
            ExtractFormattedTiers(rawContent, langHint, zhJaOrder);
        var effectiveSecLang = secIsJa ? "ja" : null;
        return CreateStyledDialogue(start, end, primary, secondary, posTag, playResX, playResY,
            marginLrOverride, primaryLang: langHint, secondaryLang: effectiveSecLang);
    }

    public static List<AssDialogue> FormatSrtDocumentToAss(SrtDocument doc,
        string? langHint = null, int playResX = AssScriptInfoSection.PreferredPlayResX,
        int playResY = AssScriptInfoSection.PreferredPlayResY, int? marginLrOverride = null) {
        var zhJaOrder = InferZhJaLineOrder(doc.Lines);
        var effectivePrimaryLang = zhJaOrder != ZhJaLineOrder.None ? "zh" : langHint;
        return doc.Lines.Select(line
            => FormatSrtCueToAss(line.StartTime, line.EndTime, line.Text.ToString(), playResX,
                playResY, marginLrOverride, effectivePrimaryLang, zhJaOrder)).ToList();
    }

    static readonly Regex LeadingAssAlignPattern =
        new(@"^\s*(\{\\an?[1-9]\d*\})\s*", RegexOptions.Compiled);

    public static ZhJaLineOrder InferZhJaLineOrder(IReadOnlyList<SrtLine> lines) {
        var zhFirst = 0;
        var jaFirst = 0;
        foreach (var cue in lines) {
            var normalized = (cue.Text.ToString() ?? "").Replace("\r\n", "\n").Replace('\r', '\n')
                .Trim();
            if (normalized.Length == 0) {
                continue;
            }

            var alignMatch = LeadingAssAlignPattern.Match(normalized);
            if (alignMatch.Success) {
                normalized = normalized[alignMatch.Length..].TrimStart();
            }

            var plains = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(StripTags).Where(l => l.Length > 0).ToList();
            if (plains.Count < 2) {
                continue;
            }

            var firstZh = HasHan(plains[0]) && !HasKana(plains[0]);
            var firstJa = HasKana(plains[0]);
            var lastZh = HasHan(plains[^1]) && !HasKana(plains[^1]);
            var lastJa = HasKana(plains[^1]);

            if (firstZh && lastJa) {
                zhFirst++;
            } else if (firstJa && lastZh) {
                jaFirst++;
            }
        }

        if (zhFirst >= 2 && zhFirst >= jaFirst * 2) {
            return ZhJaLineOrder.ZhFirst;
        }

        if (jaFirst >= 2 && jaFirst >= zhFirst * 2) {
            return ZhJaLineOrder.JaFirst;
        }

        return ZhJaLineOrder.None;
    }

    public static (string Primary, string Secondary, string PosTag) ExtractFormattedTiers(
        string rawContent) {
        var (pri, sec, pos, _) = ExtractFormattedTiers(rawContent, null, ZhJaLineOrder.None);
        return (pri, sec, pos);
    }

    public static (string Primary, string Secondary, string PosTag, bool SecondaryIsJapanese)
        ExtractFormattedTiers(string rawContent, string? langHint, ZhJaLineOrder zhJaOrder) {
        var normalized = (rawContent ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (normalized.Length == 0) {
            return ("", "", "", false);
        }

        var posTag = "";
        var alignMatch = LeadingAssAlignPattern.Match(normalized);
        if (alignMatch.Success) {
            posTag = alignMatch.Groups[1].Value;
            normalized = normalized[alignMatch.Length..].TrimStart();
        }

        var rawLines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (rawLines.Count == 0) {
            return ("", "", posTag, false);
        }

        var taggedLines = ConvertSrtLinesTagsToAss(rawLines);
        var (priLines, secLines, secIsJa) = PartitionBilingualLines(taggedLines, zhJaOrder);

        var priPlainProbe = string.Join(" ", priLines.Select(StripTags));
        var secPlainProbe = string.Join(" ", secLines.Select(StripTags));
        var priIsChinese = !IsJapaneseLangCode(langHint) && HasHan(priPlainProbe) &&
                           !HasKana(priPlainProbe);
        var secIsChinese = !secIsJa && HasHan(secPlainProbe) && !HasKana(secPlainProbe);

        var primary = CollapseTierLines(priLines, priIsChinese);
        var secondary = CollapseTierLines(secLines, secIsChinese);
        return (primary, secondary, posTag, secIsJa);
    }

    public static AssDialogue CreateStyledDialogue(TimeSpan start, TimeSpan end, string primary,
        string secondary, string posTag = "",
        int playResX = AssScriptInfoSection.PreferredPlayResX,
        int playResY = AssScriptInfoSection.PreferredPlayResY, int? marginLrOverride = null,
        string? primaryLang = null, string? secondaryLang = null) {
        var scaleY = playResY / 1080.0;
        var zhFs = Math.Max(36, (int) Math.Round(72 * scaleY));
        var secFs = Math.Max(22, (int) Math.Round(44 * scaleY));
        var monoLatinFs = Math.Max(28, (int) Math.Round(52 * scaleY));
        var marginLr = marginLrOverride ??
                       Math.Max(24, (int) Math.Round((playResX <= 1500 ? 48 : 64) * scaleY));
        var boxW = Math.Max(400.0, playResX - 2.0 * marginLr);

        var secBord = Math.Round(2.2 * scaleY, 1).ToString("0.##", CultureInfo.InvariantCulture);
        var secShad = Math.Round(1.1 * scaleY, 1).ToString("0.##", CultureInfo.InvariantCulture);
        var monoLatBord = Math.Round(2.5 * scaleY, 1)
            .ToString("0.##", CultureInfo.InvariantCulture);
        var monoLatShad = Math.Round(1.2 * scaleY, 1)
            .ToString("0.##", CultureInfo.InvariantCulture);

        var minZhFs = Math.Max(32, (int) Math.Round(48 * scaleY));
        var minSecFs = Math.Max(20, (int) Math.Round(28 * scaleY));
        var minMonoLatFs = Math.Max(24, (int) Math.Round(34 * scaleY));

        var priPlain = StripTags(primary);
        var secPlain = StripTags(secondary);
        var priIsJa = IsJapaneseLangCode(primaryLang) ||
                      (!IsChineseLangCode(primaryLang) && HasKana(priPlain));
        var secIsJa = IsJapaneseLangCode(secondaryLang) || HasKana(secPlain);

        string FormatPrimaryCjk(int effFs) {
            if (priIsJa) {
                return effFs < zhFs
                    ? $"{{\\fn{AssStyle.JapaneseFontName}\\fs{effFs}}}{primary}"
                    : $"{{\\fn{AssStyle.JapaneseFontName}}}{primary}";
            }

            return effFs < zhFs ? $"{{\\fs{effFs}}}{primary}" : primary;
        }

        string ResolveSecondaryFont()
            => secIsJa
                ? AssStyle.JapaneseFontName
                : HasHan(secPlain)
                    ? AssStyle.PrimaryCjkFontName
                    : AssStyle.SecondaryLatinFontName;

        string assBody;
        if (primary.Length > 0 && secondary.Length > 0) {
            var effZhFs = FitFontSize(priPlain, zhFs, minZhFs, boxW);
            var effSecFs = FitFontSize(secPlain, secFs, minSecFs, boxW);
            var secFont = ResolveSecondaryFont();
            var priStyled = FormatPrimaryCjk(effZhFs);
            var secStyleTag =
                $"{{\\fn{secFont}\\fs{effSecFs}\\1c&HDCDCDC&\\3c&H181818&\\bord{secBord}\\shad{secShad}}}";
            assBody = $"{posTag}{priStyled}\\N{secStyleTag}{secondary}";
        } else if (primary.Length > 0) {
            if (priIsJa || HasHan(priPlain) || HasKana(priPlain) ||
                !HasLatinOrCyrillic(priPlain)) {
                var effZhFs = FitFontSize(priPlain, zhFs, minZhFs, boxW);
                assBody = $"{posTag}{FormatPrimaryCjk(effZhFs)}";
            } else {
                var effLatFs = FitFontSize(priPlain, monoLatinFs, minMonoLatFs, boxW);
                assBody =
                    $"{posTag}{{\\fn{AssStyle.SecondaryLatinFontName}\\fs{effLatFs}\\bord{monoLatBord}\\shad{monoLatShad}}}{primary}";
            }
        } else if (secondary.Length > 0) {
            var effSecFs = FitFontSize(secPlain, secFs, minSecFs, boxW);
            var secFont = ResolveSecondaryFont();
            var secStyleTag =
                $"{{\\fn{secFont}\\fs{effSecFs}\\1c&HDCDCDC&\\3c&H181818&\\bord{secBord}\\shad{secShad}}}";
            assBody = $"{posTag}{secStyleTag}{secondary}";
        } else {
            assBody = "";
        }

        return new AssDialogue {
            Layer = 2,
            Start = start,
            End = end,
            Style = AssStyle.SubtitleStyle,
            Text = AssDialogueText.Parse(assBody)
        };
    }

    static int FitFontSize(string plainText, int baseFs, int minFs, double boxW) {
        if (plainText.Length == 0) {
            return baseFs;
        }

        var est = 0.0;
        foreach (var ch in plainText) {
            est += IsWideGlyph(ch) ? 46.57 * baseFs / 64.0 : 15.87 * baseFs / 40.0;
        }

        if (est <= boxW) {
            return baseFs;
        }

        return Math.Max(minFs, (int) (baseFs * (boxW - 12.0) / est));
    }

    static bool IsWideGlyph(char ch)
        => ch >= '\u2E80' && ch != '\u2013' && ch != '\u2014' && ch != '\u2026' || ch == '\u2003';

    static readonly Regex ColorAttrPattern =
        new(@"color\s*=\s*[""']?#?([0-9A-Fa-f]{6})[""']?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static List<string> ConvertSrtLinesTagsToAss(List<string> rawLines) {
        var openI = false;
        var openB = false;
        var openU = false;
        var openS = false;
        string? openColor = null;

        var result = new List<string>(rawLines.Count);
        foreach (var rawLine in rawLines) {
            var sb = new StringBuilder();
            if (openI) {
                sb.Append(@"{\i1}");
            }

            if (openB) {
                sb.Append(@"{\b1}");
            }

            if (openU) {
                sb.Append(@"{\u1}");
            }

            if (openS) {
                sb.Append(@"{\s1}");
            }

            if (openColor != null) {
                sb.Append($@"{{\c&H{openColor}&}}");
            }

            var lastIdx = 0;
            foreach (Match m in HtmlTagPattern.Matches(rawLine)) {
                if (m.Index > lastIdx) {
                    sb.Append(rawLine, lastIdx, m.Index - lastIdx);
                }

                var isClose = m.Groups[1].Value == "/";
                var tag = m.Groups[2].Value.ToLowerInvariant();
                var attrs = m.Groups[3].Value;

                switch (tag) {
                    case "i":
                        openI = !isClose;
                        sb.Append(isClose ? @"{\i0}" : @"{\i1}");
                        break;
                    case "b":
                        openB = !isClose;
                        sb.Append(isClose ? @"{\b0}" : @"{\b1}");
                        break;
                    case "u":
                        openU = !isClose;
                        sb.Append(isClose ? @"{\u0}" : @"{\u1}");
                        break;
                    case "s":
                        openS = !isClose;
                        sb.Append(isClose ? @"{\s0}" : @"{\s1}");
                        break;
                    case "font":
                        if (isClose) {
                            openColor = null;
                            sb.Append(@"{\c}");
                        } else {
                            var cm = ColorAttrPattern.Match(attrs);
                            if (cm.Success) {
                                var hex = cm.Groups[1].Value.ToUpperInvariant();
                                openColor = $"{hex[4..6]}{hex[2..4]}{hex[0..2]}";
                                sb.Append($@"{{\c&H{openColor}&}}");
                            }
                        }

                        break;
                }

                lastIdx = m.Index + m.Length;
            }

            if (lastIdx < rawLine.Length) {
                sb.Append(rawLine, lastIdx, rawLine.Length - lastIdx);
            }

            if (openColor != null) {
                sb.Append(@"{\c}");
            }

            if (openS) {
                sb.Append(@"{\s0}");
            }

            if (openU) {
                sb.Append(@"{\u0}");
            }

            if (openB) {
                sb.Append(@"{\b0}");
            }

            if (openI) {
                sb.Append(@"{\i0}");
            }

            var cleaned = sb.ToString().Replace(@"{\i1}{\i0}", "").Replace(@"{\b1}{\b0}", "")
                .Replace(@"{\u1}{\u0}", "").Trim();
            if (cleaned.Length > 0) {
                result.Add(cleaned);
            }
        }

        return result;
    }

    static (List<string> Primary, List<string> Secondary, bool SecondaryIsJapanese)
        PartitionBilingualLines(List<string> lines, ZhJaLineOrder zhJaOrder) {
        if (lines.Count <= 1) {
            return (lines, [], false);
        }

        var plains = lines.Select(StripTags).ToList();
        var isCjkOrKana = plains.Select(p => HasHan(p) || HasKana(p)).ToList();
        var isForeignLatin = plains
            .Select(p => !HasHan(p) && !HasKana(p) && HasLatinOrCyrillic(p)).ToList();

        if (isCjkOrKana.Any(x => x) && isForeignLatin.Any(x => x)) {
            var pri = new List<string>();
            var sec = new List<string>();
            for (var i = 0; i < lines.Count; i++) {
                if (isForeignLatin[i]) {
                    sec.Add(lines[i]);
                } else {
                    pri.Add(lines[i]);
                }
            }

            return (pri, sec, false);
        }

        // Check Chinese (Han without Kana) + Japanese (contains Kana) bilingual pair
        var isChineseOnly = plains.Select(p => HasHan(p) && !HasKana(p)).ToList();
        var hasKanaLine = plains.Select(HasKana).ToList();
        if (isChineseOnly.Any(x => x) && hasKanaLine.Any(x => x)) {
            var pri = new List<string>();
            var sec = new List<string>();
            for (var i = 0; i < lines.Count; i++) {
                if (hasKanaLine[i]) {
                    sec.Add(lines[i]);
                } else {
                    pri.Add(lines[i]);
                }
            }

            return (pri, sec, true);
        }

        // Pure-Kanji 2-line cue inside a document confirmed to be bilingual zh+ja (e.g. "老师！\n先生！")
        if (zhJaOrder != ZhJaLineOrder.None && lines.Count == 2 && isChineseOnly[0] &&
            isChineseOnly[1] && !StartsWithSpeakerDash(lines[0]) &&
            !StartsWithSpeakerDash(lines[1])) {
            return zhJaOrder == ZhJaLineOrder.ZhFirst
                ? ([lines[0]], [lines[1]], true)
                : ([lines[1]], [lines[0]], true);
        }

        return (lines, [], false);
    }

    static readonly Regex LeadingSpeakerDashPattern =
        new(@"^((?:\{[^}]*\})*)\s*[-–—]\s*", RegexOptions.Compiled);

    static string CollapseTierLines(List<string> lines, bool isChinese) {
        if (lines.Count == 0) {
            return "";
        }

        if (lines.Count == 1) {
            var single = lines[0];
            var plainSingle = StripTags(single);
            if (plainSingle.StartsWith('-') || plainSingle.StartsWith('–') ||
                plainSingle.StartsWith('—')) {
                single = LeadingSpeakerDashPattern.Replace(single, "$1", 1).Trim();
            }

            return isChinese ? StripChineseTerminalPunct(single) : single;
        }

        var dashFlags = lines.Select(StartsWithSpeakerDash).ToList();
        var isMultiSpeaker = dashFlags.Skip(1).Any(x => x) || dashFlags.Count(x => x) >= 2;
        if (isMultiSpeaker) {
            var turns = lines.Select(l => {
                var stripped = LeadingSpeakerDashPattern.Replace(l, "$1", 1).Trim();
                return isChinese ? StripChineseTerminalPunct(stripped) : stripped;
            }).Where(t => StripTags(t).Length > 0).ToList();

            if (turns.Count == 0) {
                return "";
            }

            return turns.Count == 1 ? turns[0] : "- " + string.Join("\u2003- ", turns);
        }

        // Unwrap hard-wrapped single-speaker lines smoothly
        var acc = lines[0];
        for (var i = 1; i < lines.Count; i++) {
            var prevPlain = StripTags(acc);
            var nextPlain = StripTags(lines[i]);
            var needSpace = prevPlain.Length > 0 && nextPlain.Length > 0 &&
                            !IsWideGlyph(prevPlain[^1]) && !IsWideGlyph(nextPlain[0]);
            acc = needSpace ? $"{acc} {lines[i]}" : $"{acc}{lines[i]}";
        }

        return isChinese ? StripChineseTerminalPunct(acc) : acc;
    }

    static bool StartsWithSpeakerDash(string taggedLine) {
        var plain = StripTags(taggedLine).TrimStart();
        return plain.StartsWith('-') || plain.StartsWith('–') || plain.StartsWith('—');
    }

    static readonly Regex ChineseTrailingPunctPattern =
        new(@"[。，、；;,]+((?:[”’」』""'\)]|\{[^}]*\})*)$", RegexOptions.Compiled);

    public static string StripChineseTerminalPunct(string text) {
        if (text.Length == 0 || text.Contains('♪')) {
            return text;
        }

        return ChineseTrailingPunctPattern.Replace(text.Trim(), "$1");
    }

    public static List<AssDialogue> MergeDualSrtTracks(List<SrtLine> primaryLines,
        List<SrtLine> secondaryLines, int playResX = AssScriptInfoSection.PreferredPlayResX,
        int playResY = AssScriptInfoSection.PreferredPlayResY, string? primaryLang = null,
        string? secondaryLang = null) {
        var priExtracted = primaryLines.OrderBy(l => l.StartTime).Select(l => {
            var (pri, sec, pos, _) =
                ExtractFormattedTiers(l.Text.ToString(), primaryLang, ZhJaLineOrder.None);
            return (Start: l.StartTime, End: l.EndTime, Text: pri.Length > 0 ? pri : sec, Pos: pos,
                SecParts: new List<string>());
        }).ToList();

        var unmatchedSec = new List<(TimeSpan Start, TimeSpan End, string Text, string Pos)>();
        foreach (var sLine in secondaryLines.OrderBy(l => l.StartTime)) {
            var (sPri, sSec, sPos, _) =
                ExtractFormattedTiers(sLine.Text.ToString(), secondaryLang, ZhJaLineOrder.None);
            var secTxt = sSec.Length > 0 ? sSec : sPri;
            if (secTxt.Length == 0) {
                continue;
            }

            var bestIdx = -1;
            var bestScore = 0.0;
            var sMid = (sLine.StartTime + sLine.EndTime).TotalSeconds * 0.5;
            var sDur = Math.Max(0.1, (sLine.EndTime - sLine.StartTime).TotalSeconds);

            for (var i = 0; i < priExtracted.Count; i++) {
                var p = priExtracted[i];
                var inter = (Math.Min(p.End.Ticks, sLine.EndTime.Ticks) -
                             Math.Max(p.Start.Ticks, sLine.StartTime.Ticks)) /
                            (double) TimeSpan.TicksPerSecond;
                var pDur = Math.Max(0.1, (p.End - p.Start).TotalSeconds);
                var ovRatio = inter / Math.Min(pDur, sDur);
                var pMid = (p.Start + p.End).TotalSeconds * 0.5;
                var midDiff = Math.Abs(pMid - sMid);

                if (ovRatio >= 0.35 || inter > -0.15 && midDiff <= 0.50) {
                    var score = ovRatio - 0.15 * midDiff;
                    if (score > bestScore || bestIdx < 0) {
                        bestScore = score;
                        bestIdx = i;
                    }
                }
            }

            if (bestIdx >= 0) {
                priExtracted[bestIdx].SecParts.Add(secTxt);
            } else {
                unmatchedSec.Add((sLine.StartTime, sLine.EndTime, secTxt, sPos));
            }
        }

        var outDialogs = new List<AssDialogue>(priExtracted.Count + unmatchedSec.Count);
        foreach (var p in priExtracted) {
            var secCombined = p.SecParts.Count == 0 ? "" : string.Join(" ", p.SecParts);
            outDialogs.Add(CreateStyledDialogue(p.Start, p.End, p.Text, secCombined, p.Pos,
                playResX, playResY, primaryLang: primaryLang, secondaryLang: secondaryLang));
        }

        foreach (var u in unmatchedSec) {
            outDialogs.Add(CreateStyledDialogue(u.Start, u.End, "", u.Text, u.Pos, playResX,
                playResY, primaryLang: primaryLang, secondaryLang: secondaryLang));
        }

        return ResolveSingleLaneOverlaps(outDialogs);
    }

    public static List<AssDialogue> ResolveSingleLaneOverlaps(List<AssDialogue> cues) {
        if (cues.Count <= 1) {
            return cues;
        }

        var ordered = cues.OrderBy(c => c.Start).ThenBy(c => c.End).ToList();
        var gap = TimeSpan.FromMilliseconds(40);
        var outList = new List<AssDialogue>(ordered.Count);

        foreach (var c in ordered) {
            if (c.End <= c.Start + TimeSpan.FromMilliseconds(200)) {
                c.End = c.Start + TimeSpan.FromMilliseconds(500);
            }

            if (outList.Count == 0) {
                outList.Add(c);
                continue;
            }

            var prev = outList[^1];
            if (prev.End <= c.Start - TimeSpan.FromMilliseconds(10) ||
                IsTopAligned(prev) != IsTopAligned(c)) {
                outList.Add(c);
                continue;
            }

            var prevPlain = StripTags(prev.Text.ToString().Split(@"\N")[0]);
            var cjkCount = HanPattern.Matches(prevPlain).Count +
                           KanaPattern.Matches(prevPlain).Count;
            var prevMinMs = cjkCount >= 5 ? Math.Max(650.0, 78.0 * cjkCount + 20.0) : 500.0;
            var prevMinDur = TimeSpan.FromMilliseconds(prevMinMs);
            var trimmedDur = c.Start - gap - prev.Start;

            if (trimmedDur < prevMinDur) {
                var floorPrev = outList.Count >= 2 ? outList[^2].End + gap : TimeSpan.Zero;
                var deficit = prevMinDur - trimmedDur;
                var maxBorrow = TimeSpan.FromMilliseconds(250);
                var avail = prev.Start > floorPrev ? prev.Start - floorPrev : TimeSpan.Zero;
                var borrow = TimeSpan.FromTicks(
                    Math.Min(deficit.Ticks, Math.Min(maxBorrow.Ticks, avail.Ticks)));
                if (borrow > TimeSpan.FromMilliseconds(5)) {
                    prev.Start -= borrow;
                }
            }

            var newPrevEnd = c.Start - gap;
            if (newPrevEnd < prev.Start + prevMinDur) {
                newPrevEnd = prev.Start + prevMinDur;
            }

            if (newPrevEnd > prev.Start + TimeSpan.FromSeconds(7.95)) {
                newPrevEnd = prev.Start + TimeSpan.FromSeconds(7.95);
            }

            prev.End = newPrevEnd;
            if (c.Start < prev.End + gap) {
                var minCurDur = TimeSpan.FromMilliseconds(500);
                c.Start = prev.End + gap;
                if (c.End < c.Start + minCurDur) {
                    c.End = c.Start + minCurDur;
                }
            }

            outList.Add(c);
        }

        return outList;
    }

    static bool IsTopAligned(AssDialogue d) {
        if (d.Style.Alignment is AssAlignment.TopLeft or AssAlignment.TopCenter
            or AssAlignment.TopRight) {
            return true;
        }

        var raw = d.Text.ToString();
        return raw.Contains(@"\an7") || raw.Contains(@"\an8") || raw.Contains(@"\an9");
    }
}
