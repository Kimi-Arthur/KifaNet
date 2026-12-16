using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using CommandLine;
using Kifa.Api.Files;
using Kifa.Bilibili;
using Kifa.Jobs;
using Kifa.Service;
using Kifa.Subtitle.Ass;
using Kifa.Subtitle.Srt;
using Kifa.Tencent;
using NLog;

namespace Kifa.Tools.SubUtil.Commands;

[Verb("generate", HelpText = "Generate subtitle.")]
public class GenerateCommand : KifaCommand {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    [Value(0, Required = true, HelpText = "Target files to generate subtitle for.")]
    public IEnumerable<string> FileNames { get; set; }

    [Option('f', "force", HelpText = "Forcing generating the subtitle.")]
    public bool Force { get; set; }

    public override int Execute(KifaTask? task = null) {
        var selected = SelectMany(KifaFile.FindExistingFiles(FileNames), file => file.ToString(),
            "files to generate merged subtitle for");
        if (selected.Status != KifaActionStatus.OK) {
            ExecuteItem("files to generate merged subtitle for", () => selected);
            return LogSummary();
        }

        foreach (var file in selected.Value) {
            ExecuteItem(file.ToString(), () => GenerateSubtitle(file));
        }

        return LogSummary();
    }

    public const string SubxGeneratorIndicator = "Generated with `subx generate`";

    KifaActionResult GenerateSubtitle(KifaFile file) {
        var rawSubtitles = GetSrtSubtitles(file);
        rawSubtitles.AddRange(GetAssSubtitles(file));
        var selectedSubtitles = SelectMany(rawSubtitles,
            subtitle => $"{subtitle.Id} ({subtitle.Dialogs.Count} lines)", "subtitles to include");
        var subList = selectedSubtitles.Status == KifaActionStatus.OK
            ? selectedSubtitles.Value
            : [];

        var bilibiliChats = SelectMany(GetBilibiliChats(file),
            chat => $"{chat.Id} ({chat.Comments.Count} chats)", "Bilibili chats to include");
        var biliChatList = bilibiliChats.Status == KifaActionStatus.OK ? bilibiliChats.Value : [];

        var qqChats = SelectMany(GetTencentChats(file),
            chat => $"{chat.Id} ({chat.Comments.Count} chats)", "QQ chats to include");
        var qqChatList = qqChats.Status == KifaActionStatus.OK ? qqChats.Value : [];

        if (subList.Count == 0 && biliChatList.Count == 0 && qqChatList.Count == 0) {
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message = $"No subtitles or danmaku selected for {file}."
            };
        }

        var (document, filenameTag) =
            BuildGeneratedDocument(file.BaseName, subList, biliChatList, qqChatList);

        var finalFile = file.GetSubtitleFile($"{filenameTag}.ass");

        if (finalFile.Exists() && !Force) {
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message =
                    $"No subtitle generated for {file} as {finalFile} exists. Overwrite with '-f'."
            };
        }

        finalFile.Delete();
        finalFile.Write(document.ToString());

        return new KifaActionResult {
            Status = KifaActionStatus.OK,
            Message =
                $"Created {finalFile} with {subList.Count} subtitles, {biliChatList.Count} Bilibili chats."
        };
    }

    public static (AssDocument Document, string FilenameTag) BuildGeneratedDocument(string baseName,
        List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>? SrtLines)>
            subList, List<(string Id, List<AssDialogue> Comments)> biliChatList,
        List<(string Id, List<AssDialogue> Comments)> qqChatList) {
        var document = new AssDocument();

        var scriptInfo = new AssScriptInfoSection {
            Title = baseName,
            PlayResX = AssScriptInfoSection.PreferredPlayResX,
            PlayResY = AssScriptInfoSection.PreferredPlayResY,
            WrapStyle = 2,
            ScaledBorderAndShadow = true,
            UpdateDetails = SubxGeneratorIndicator
        };
        document.Sections.Add(scriptInfo);

        var stylesSection = new AssStylesSection();
        document.Sections.Add(stylesSection);

        var events = new AssEventsSection();
        var (mergedDialogs, incomingStyles, effectiveSubIds) = MergeSelectedSubtitles(subList);
        events.Events.AddRange(mergedDialogs);

        // Preserve incoming ASS styles first (e.g. custom Default or fansub styles), then add missing standard styles
        var finalStyles = new List<AssStyle>();
        var seenStyleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in incomingStyles.Concat(AssStyle.Styles)) {
            if (seenStyleNames.Add(st.Name)) {
                finalStyles.Add(st);
            }
        }

        stylesSection.Styles = finalStyles;

        var comments = biliChatList.SelectMany(chat => chat.Comments).ToList();
        PositionNormalComments(comments.Where(c => c.Style.Name == AssStyle.NormalCommentStyle.Name)
            .OrderBy(c => c.Start).ToList());
        PositionTopComments(comments.Where(c => c.Style.Name == AssStyle.TopCommentStyle.Name)
            .OrderBy(c => c.Start).ToList());
        PositionBottomComments(comments.Where(c => c.Style.Name == AssStyle.BottomCommentStyle.Name)
            .OrderBy(c => c.Start).ToList());
        events.Events.AddRange(comments);

        if (qqChatList.Count > 0) {
            PositionNormalComments(qqChatList[0].Comments.OrderBy(c => c.Start).ToList());
            events.Events.AddRange(qqChatList[0].Comments);
        }

        document.Sections.Add(events);

        var allSourceSubIds = subList.Select(sub => sub.Id).ToList();
        var danmakuGroups = new List<string>();
        foreach (var chat in biliChatList) {
            var parts = chat.Id.Split('-');
            var group = parts.Length > 1 ? parts[1] : "bilibili";
            if (!danmakuGroups.Contains(group)) {
                danmakuGroups.Add(group);
            }
        }

        foreach (var chat in qqChatList) {
            var group = "qq";
            if (!danmakuGroups.Contains(group)) {
                danmakuGroups.Add(group);
            }
        }

        var danmakuTag = danmakuGroups.Count > 0 ? $"^{string.Join("+", danmakuGroups)}^" : null;
        var langTag = effectiveSubIds.Count > 0 ? string.Join("+", effectiveSubIds) : null;
        var filenameTag = string.Join(".", new[] { danmakuTag, langTag }.Where(t => t != null));

        scriptInfo.OriginalScript =
            string.Join(", ", allSourceSubIds.Concat(biliChatList.Select(c => c.Id)));

        return (document, filenameTag);
    }

    internal static (List<AssDialogue> Dialogs, List<AssStyle> Styles, List<string> EffectiveIds)
        MergeSelectedSubtitles(
            List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>? SrtLines)>
                selected) {
        if (selected.Count == 0) {
            return ([], [], []);
        }

        // Case 1: Two SRT tracks selected together (e.g. subcat.zh + subcat.en) -> merge into unified 72/44 bilingual ASS
        if (selected.Count == 2 && selected[0].SrtLines != null && selected[1].SrtLines != null) {
            var lang0 = ExtractLangCode(selected[0].Id);
            var lang1 = ExtractLangCode(selected[1].Id);
            if (!string.Equals(lang0, lang1, StringComparison.OrdinalIgnoreCase)) {
                var priIdx = IsPreferredPrimaryLang(lang0, lang1) ? 0 : 1;
                var secIdx = 1 - priIdx;
                var priTrack = selected[priIdx];
                var secTrack = selected[secIdx];
                var priLang = ExtractLangCode(priTrack.Id);
                var secLang = ExtractLangCode(secTrack.Id);
                var merged = SrtAssFormatter.MergeDualSrtTracks(priTrack.SrtLines.Checked(),
                    secTrack.SrtLines.Checked(), primaryLang: priLang, secondaryLang: secLang);
                return (merged, [], [priTrack.Id]);
            }
        }

        var allDialogs = new List<AssDialogue>();
        var allStyles = new List<AssStyle>();
        foreach (var sub in selected) {
            if (sub.SrtLines != null) {
                allDialogs.AddRange(SrtAssFormatter.ResolveSingleLaneOverlaps(sub.Dialogs));
            } else {
                allDialogs.AddRange(sub.Dialogs);
                allStyles.AddRange(sub.Styles);
            }
        }

        return (allDialogs, allStyles, selected.Select(s => s.Id).ToList());
    }

    static string ExtractLangCode(string id) => id.Split('.').Last().ToLowerInvariant();

    static bool IsPreferredPrimaryLang(string langA, string langB) {
        if (SrtAssFormatter.IsChineseLangCode(langA)) {
            return true;
        }

        if (SrtAssFormatter.IsChineseLangCode(langB)) {
            return false;
        }

        if (SrtAssFormatter.IsJapaneseLangCode(langA)) {
            return true;
        }

        if (SrtAssFormatter.IsJapaneseLangCode(langB)) {
            return false;
        }

        return true;
    }

    static void PositionNormalComments(List<AssDialogue> comments) {
        var screenWidth = 1920;

        var sizes = comments.Select(x
            => x.Text.TextElements.Where(e => e is AssDialogueRawTextElement)
                .Sum(e => ((AssDialogueRawTextElement) e).Content.Length) * 50F).ToList();

        var speeds = sizes.Zip(comments,
            (s, c) => (screenWidth + s) / (c.End - c.Start).TotalSeconds).ToList();

        AddFunction(comments,
            (a, b) => Math.Max(
                sizes[a] / speeds[a] - (comments[b].Start - comments[a].Start).TotalSeconds,
                (comments[a].End - comments[b].Start).TotalSeconds - screenWidth / speeds[b]),
            (c, row) => new AssDialogueControlTextElement {
                Elements = new List<AssControlElement> {
                    new MoveFunction {
                        StartPosition = new PointF(screenWidth + sizes[c] / 2, row * 50),
                        EndPosition = new PointF(-sizes[c] / 2, row * 50)
                    }
                }
            });
    }

    static void PositionTopComments(List<AssDialogue> comments) {
        AddFunction(comments, (a, b) => (comments[a].End - comments[b].Start).Seconds, (c, row)
            => new AssDialogueControlTextElement {
                Elements = new List<AssControlElement> {
                    new PositionFunction {
                        Position = new PointF(960, row * 50)
                    }
                }
            });
    }

    static void PositionBottomComments(List<AssDialogue> comments) {
        AddFunction(comments, (a, b) => (comments[a].End - comments[b].Start).TotalSeconds, (c, row)
            => new AssDialogueControlTextElement {
                Elements = new List<AssControlElement> {
                    new PositionFunction {
                        Position = new PointF(960, 1080 - 210 - row * 50)
                    }
                }
            });
    }

    static void AddFunction(List<AssDialogue> comments, Func<int, int, double> getOverlap,
        Func<int, int, AssDialogueTextElement> getFunction) {
        var rows = new List<int>();
        var maxRows = 30;
        for (var i = 0; i < maxRows; i++) {
            rows.Add(-1);
        }

        var totalMoved = 0;
        var totalMovement = 0.0;
        var totalBigMove = 0;
        for (var i = 0; i < comments.Count; i++) {
            var movement = 100000.0;
            var minRow = -1;
            for (var r = 0; r < maxRows; ++r) {
                if (rows[r] >= 0) {
                    var o = getOverlap(rows[r], i);
                    if (o > 0) {
                        if (o < movement) {
                            movement = Math.Min(movement, o);
                            minRow = r;
                        }

                        continue;
                    }
                }

                comments[i].Text.TextElements.Insert(0, getFunction(i, r));
                rows[r] = i;
                movement = -1;
                break;
            }

            if (movement > 0) {
                if (movement > 10) {
                    totalBigMove++;
                    Logger.Warn($"Comment {comments[i].Text} moved by {movement}.");
                }

                comments[i].Start += TimeSpan.FromSeconds(movement);
                comments[i].End += TimeSpan.FromSeconds(movement);

                comments[i].Text.TextElements.Insert(0, getFunction(i, minRow));
                rows[minRow] = i;

                totalMoved++;
                totalMovement += movement;
            }
        }

        Logger.Trace($"{totalMoved} comments moved, by {totalMovement} in total.");
        if (totalBigMove > 0) {
            Logger.Debug($"{totalBigMove} comments are moved by more than 10 seconds!");
        }
    }

    static List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>? SrtLines)>
        GetSrtSubtitles(KifaFile rawFile)
        => rawFile.GetSubtitleFiles("*.srt").Select(file => {
            using var sr = new StreamReader(file.OpenRead());
            var srtDoc = SrtDocument.Parse(sr.ReadToEnd());
            var id = file.BaseName[(rawFile.BaseName.Length + 1)..];
            return (id, srtDoc.ToAss(ExtractLangCode(id)), new List<AssStyle>(),
                (List<SrtLine>?) srtDoc.Lines);
        }).ToList();

    static List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>? SrtLines)>
        GetAssSubtitles(KifaFile rawFile) {
        var subtitles =
            new List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>? SrtLines)>();
        foreach (var file in rawFile.GetSubtitleFiles("*.ass")) {
            var document = AssDocument.Parse(file.OpenRead());
            var scriptInfo = document.Sections.OfType<AssScriptInfoSection>().FirstOrDefault();
            if (scriptInfo?.UpdateDetails == SubxGeneratorIndicator) {
                Logger.Debug($"Skipping subtitle {file} as it was generated by `subx generate`.");
                continue;
            }

            document = ImportCommand.FixSubtitleResolution(document);
            subtitles.Add((file.BaseName[(rawFile.BaseName.Length + 1)..],
                document.Sections.OfType<AssEventsSection>().First().Events.OfType<AssDialogue>()
                    .ToList(), document.Sections.OfType<AssStylesSection>().First().Styles, null));
        }

        return subtitles;
    }

    static List<(string Id, List<AssDialogue> Comments)> GetBilibiliChats(KifaFile rawFile) {
        var result = new List<(string Id, List<AssDialogue> Comments)>();
        foreach (var file in rawFile.GetSubtitleFiles("*.xml")) {
            var chat = new BilibiliChat();
            chat.Load(file.OpenRead());
            result.Add((file.BaseName.Split('.').Last(),
                chat.Comments.Select(x => x.GenerateAssDialogue()).ToList()));
        }

        return result;
    }

    static List<(string Id, List<AssDialogue> Comments)> GetTencentChats(KifaFile rawFile) {
        return rawFile.GetSubtitleFiles("*.json").Select(file => (file.BaseName.Split('.').Last(),
                file.ReadAsString().FromJson<List<TencentDanmu>>()!
                    .Select(x => x.GenerateAssDialogue()).ToList())).ToList();
    }
}
