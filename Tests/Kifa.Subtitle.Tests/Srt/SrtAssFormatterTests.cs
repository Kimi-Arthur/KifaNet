using System;
using Kifa.Subtitle.Ass;
using Kifa.Subtitle.Srt;
using Xunit;

namespace Kifa.Subtitle.Tests.Srt;

public class SrtAssFormatterTests {
    [Fact]
    public void ConvertsInlineItalicTagsAndBilingualTiers() {
        var srt = "1\n00:00:40,416 --> 00:00:41,584\n<i>一张脸……</i>\n<i>A face...</i>";
        var ass = SrtLine.Parse(srt).ToAss();

        Assert.Equal("Subtitle", ass.Style.Name);
        Assert.Equal(
            @"{\i1}一张脸……{\i0}\N{\fnHelvetica Neue\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}{\i1}A face...{\i0}",
            ass.Text.ToString());
    }

    [Fact]
    public void UnwrapsThreeLineBilingualCueAndStripsChineseTrailingPeriod() {
        var srt = "7\n00:03:17,530 --> 00:03:19,910\n我要提醒提醒他们，喝的是谁家的酒。\nI wanna remind them of whose\nwine they're drinking.";
        var ass = SrtLine.Parse(srt).ToAss();

        Assert.Equal(
            @"我要提醒提醒他们，喝的是谁家的酒\N{\fnHelvetica Neue\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}I wanna remind them of whose wine they're drinking.",
            ass.Text.ToString());
    }

    [Fact]
    public void CollapsesFourLineDualSpeakerBilingualTurnsWithPartialItalic() {
        var srt = "55\n00:05:10,000 --> 00:05:12,200\n<i>- 讨……</i>\n- 快搬！\n<i>- Begging...</i>\n- Move it!";
        var ass = SrtLine.Parse(srt).ToAss();

        Assert.Equal(
            "- {\\i1}讨……{\\i0}\u2003- 快搬！\\N{\\fnHelvetica Neue\\fs44\\c&HDCDCDC&\\3c&H181818&\\bord2.2\\shad1.1}- {\\i1}Begging...{\\i0}\u2003- Move it!",
            ass.Text.ToString());
    }

    [Fact]
    public void Uses52PtHelveticaForMonolingualEnglishSrt() {
        var srt = "10\n00:01:00,000 --> 00:01:03,000\n- How did he do that?\n- Made him an offer he couldn't refuse.";
        var ass = SrtLine.Parse(srt).ToAss();

        Assert.Equal(
            "{\\fnHelvetica Neue\\fs52\\bord2.5\\shad1.2}- How did he do that?\u2003- Made him an offer he couldn't refuse.",
            ass.Text.ToString());
    }

    [Fact]
    public void MergesSeparateZhAndEnSrtTracksIntoUnifiedSingleLaneBilingualAss() {
        var zhDoc = SrtDocument.Parse(
            "1\n00:00:10,000 --> 00:00:12,400\n一条计策，足以摧破特洛伊的城墙。\n\n" +
            "2\n00:00:12,200 --> 00:00:14,500\n让它在哀号里烧成焦土！");
        var enDoc = SrtDocument.Parse(
            "1\n00:00:10,050 --> 00:00:12,350\n...a trick to break the walls of Troy.\n\n" +
            "2\n00:00:12,250 --> 00:00:14,450\nAnd burn it screaming to the ground!");

        var merged = SrtAssFormatter.MergeDualSrtTracks(zhDoc.Lines, enDoc.Lines);
        Assert.Equal(2, merged.Count);
        Assert.True(merged[0].End <= merged[1].Start - TimeSpan.FromMilliseconds(30));
        Assert.Equal(
            @"一条计策，足以摧破特洛伊的城墙\N{\fnHelvetica Neue\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}...a trick to break the walls of Troy.",
            merged[0].Text.ToString());
        Assert.Equal(
            @"让它在哀号里烧成焦土！\N{\fnHelvetica Neue\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}And burn it screaming to the ground!",
            merged[1].Text.ToString());
    }

    [Fact]
    public void SubtitleStyleAndScriptInfoMatchGlobal1080PStandard() {
        var style = AssStyle.SubtitleStyle;
        Assert.Equal("PingFang SC", style.FontName);
        Assert.Equal(72, style.FontSize);
        Assert.Equal(3.0, style.Outline);
        Assert.Equal(1.5, style.Shadow);
        Assert.Equal(64, style.MarginL);
        Assert.Equal(64, style.MarginR);
        Assert.Equal(74, style.MarginV);
        Assert.Equal(1, style.Encoding);

        var info = new AssScriptInfoSection {
            Title = "Test",
            PlayResX = 1920,
            PlayResY = 1080,
            WrapStyle = 2,
            ScaledBorderAndShadow = true
        };
        var serialized = info.ToString();
        Assert.Contains("WrapStyle: 2\n", serialized);
        Assert.Contains("ScaledBorderAndShadow: yes\n", serialized);
    }

    [Fact]
    public void CombinedZhJaSrtUsesHiraginoSansAndSplitsPureKanjiCuesViaDocumentOrder() {
        var doc = SrtDocument.Parse(
            "1\n00:00:01,000 --> 00:00:03,000\n今晚见。\nまた<i>今夜</i>\n\n" +
            "2\n00:00:03,200 --> 00:00:05,000\n真好吃。\nすごく美味しい\n\n" +
            "3\n00:00:05,200 --> 00:00:06,800\n老师！\n先生！");

        var cues = doc.ToAss("zh");
        Assert.Equal(3, cues.Count);
        Assert.Equal(
            @"今晚见\N{\fnHiragino Sans\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}また{\i1}今夜{\i0}",
            cues[0].Text.ToString());
        Assert.Equal(
            @"老师！\N{\fnHiragino Sans\fs44\c&HDCDCDC&\3c&H181818&\bord2.2\shad1.1}先生！",
            cues[2].Text.ToString());
    }

    [Fact]
    public void MonolingualJapaneseSrtUsesHiraginoSansEvenOnPureKanjiCues() {
        var doc = SrtDocument.Parse(
            "1\n00:00:01,000 --> 00:00:02,500\nおはようございます\n\n" +
            "2\n00:00:03,000 --> 00:00:04,500\n先生！");

        var cues = doc.ToAss("ja");
        Assert.Equal(@"{\fnHiragino Sans}おはようございます", cues[0].Text.ToString());
        Assert.Equal(@"{\fnHiragino Sans}先生！", cues[1].Text.ToString());
    }
}
