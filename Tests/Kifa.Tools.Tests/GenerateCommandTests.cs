using System.Collections.Generic;
using System.Linq;
using Kifa.Subtitle.Ass;
using Kifa.Subtitle.Srt;
using Kifa.Tools.SubUtil.Commands;
using Xunit;

namespace Kifa.Tools.Tests;

public class GenerateCommandTests {
    [Fact]
    public void BuildGeneratedDocument_MergesDualSrtAndNormalizesPrimaryLangFilenameTag() {
        var zhDoc = SrtDocument.Parse(
            "1\n00:00:05,000 --> 00:00:07,200\n<i>一张脸……</i>\n\n" +
            "2\n00:00:07,100 --> 00:00:09,500\n一条计策，足以摧破特洛伊的城墙。");
        var enDoc = SrtDocument.Parse(
            "1\n00:00:05,020 --> 00:00:07,150\n<i>A face...</i>\n\n" +
            "2\n00:00:07,120 --> 00:00:09,450\n...a trick to break the walls of Troy.");

        var subList =
            new List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>?
                SrtLines)> {
                ("subcat.en", enDoc.Lines.Select(l => l.ToAss()).ToList(), [], enDoc.Lines),
                ("subcat.zh", zhDoc.Lines.Select(l => l.ToAss()).ToList(), [], zhDoc.Lines)
            };

        var (doc, filenameTag) =
            GenerateCommand.BuildGeneratedDocument("The.Odyssey.2026", subList, [], []);

        Assert.Equal("subcat.zh", filenameTag);
        var info = doc.Sections.OfType<AssScriptInfoSection>().Single();
        Assert.Equal("subcat.en, subcat.zh", info.OriginalScript);
        Assert.Equal(2, info.WrapStyle);
        Assert.True(info.ScaledBorderAndShadow);

        var events = doc.Sections.OfType<AssEventsSection>().Single().Events.OfType<AssDialogue>()
            .ToList();
        Assert.Equal(2, events.Count);
        Assert.Equal(
            @"{\i1}一张脸……{\i0}\N{\fnHelvetica Neue\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}{\i1}A face...{\i0}",
            events[0].Text.ToString());
    }

    [Fact]
    public void BuildGeneratedDocument_DeduplicatesStylesAndPreservesIncomingDefaultStyle() {
        var customAss =
            "[Script Info]\nScriptType: v4.00+\nPlayResX: 1440\nPlayResY: 1080\n\n" +
            "[V4+ Styles]\n" +
            "Format: Name,Fontname,Fontsize,PrimaryColour,SecondaryColour,OutlineColour,BackColour,Bold,Italic,Underline,StrikeOut,ScaleX,ScaleY,Spacing,Angle,BorderStyle,Outline,Shadow,Alignment,MarginL,MarginR,MarginV,Encoding\n" +
            "Style: Default,PingFang SC,72,&H00FFFFFF,&H000000FF,&H00141414,&H64000000,0,0,0,0,100,100,0.4,0,1,3,1.5,2,48,48,74,1\n\n" +
            "[Events]\n" +
            "Format: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text\n" +
            "Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,你好\n";

        var parsed = AssDocument.Parse(customAss);
        // Rescale 1440x1080 4:3 -> 1920x1080 pillarboxed (+240px horizontal margin)
        var styles = parsed.Sections.OfType<AssStylesSection>().Single().Styles;
        styles[0].MarginL += 240;
        styles[0].MarginR += 240;
        var dialogs = parsed.Sections.OfType<AssEventsSection>().Single().Events
            .OfType<AssDialogue>().ToList();

        var (doc, tag) = GenerateCommand.BuildGeneratedDocument("Growing Pains S01E05",
            [("vforge.zh", dialogs, styles, null)], [("c123-bilibili", [])], []);

        Assert.Equal("^bilibili^.vforge.zh", tag);
        var outStyles = doc.Sections.OfType<AssStylesSection>().Single().Styles;
        Assert.Equal(1, outStyles.Count(s => s.Name == "Default"));
        Assert.Equal(288, outStyles.First(s => s.Name == "Default").MarginL);
    }

    [Fact]
    public void BuildGeneratedDocument_MergesDualZhAndJaSrtWithHiraginoSansSecondary() {
        var zhDoc = SrtDocument.Parse(
            "1\n00:00:05,000 --> 00:00:07,000\n今晚见。\n\n" +
            "2\n00:00:07,200 --> 00:00:08,800\n老师！");
        var jaDoc = SrtDocument.Parse(
            "1\n00:00:05,020 --> 00:00:06,950\nまた今夜\n\n" +
            "2\n00:00:07,220 --> 00:00:08,750\n先生！");

        var subList =
            new List<(string Id, List<AssDialogue> Dialogs, List<AssStyle> Styles, List<SrtLine>?
                SrtLines)> {
                ("subcat.ja", jaDoc.ToAss("ja"), [], jaDoc.Lines),
                ("subcat.zh", zhDoc.ToAss("zh"), [], zhDoc.Lines)
            };

        var (doc, filenameTag) =
            GenerateCommand.BuildGeneratedDocument("Test.Jav.2026", subList, [], []);

        Assert.Equal("subcat.zh", filenameTag);
        var events = doc.Sections.OfType<AssEventsSection>().Single().Events.OfType<AssDialogue>()
            .ToList();
        Assert.Equal(2, events.Count);
        Assert.Equal(
            @"今晚见\N{\fnHiragino Sans\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}また今夜",
            events[0].Text.ToString());
        Assert.Equal(
            @"老师！\N{\fnHiragino Sans\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}先生！",
            events[1].Text.ToString());
    }
}
