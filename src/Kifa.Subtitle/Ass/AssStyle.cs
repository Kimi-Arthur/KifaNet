using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using NLog;

namespace Kifa.Subtitle.Ass;

public class AssStyle : AssLine {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public enum BorderStyleType {
        OutlineWithDropShadow = 1,
        OpaqueBox = 3
    }

    public const string DefaultFontName = "Arial";
    public const string PrimaryCjkFontName = "PingFang SC";
    public const string JapaneseFontName = "Hiragino Sans";
    public const string SecondaryLatinFontName = "Helvetica Neue";
    public const int DefaultSemiAlpha = 224;
    public const int SubtitleBackAlpha = 155; // 255 - 155 = 100 (0x64 => &H64000000)

    double shadow = 1;

    public static AssStyle DefaultStyle { get; set; } = new() {
        Name = "Default",
        FontName = PrimaryCjkFontName,
        FontSize = 72,
        PrimaryColour = Color.White,
        SecondaryColour = Color.FromArgb(255, 255, 0, 0),
        OutlineColour = Color.FromArgb(255, 20, 20, 20),
        BackColour = Color.FromArgb(SubtitleBackAlpha, Color.Black),
        Spacing = 0.4,
        Outline = 3.0,
        Shadow = 1.5,
        Alignment = AssAlignment.BottomCenter,
        MarginL = 64,
        MarginR = 64,
        MarginV = 74,
        Encoding = 1
    };

    public static AssStyle SubtitleStyle { get; set; } = new() {
        Name = "Subtitle",
        FontName = PrimaryCjkFontName,
        FontSize = 72,
        PrimaryColour = Color.White,
        SecondaryColour = Color.FromArgb(255, 255, 0, 0),
        OutlineColour = Color.FromArgb(255, 20, 20, 20),
        BackColour = Color.FromArgb(SubtitleBackAlpha, Color.Black),
        Spacing = 0.4,
        Outline = 3.0,
        Shadow = 1.5,
        Alignment = AssAlignment.BottomCenter,
        MarginL = 64,
        MarginR = 64,
        MarginV = 74,
        Encoding = 1
    };

    public static AssStyle ToptitleStyle { get; set; } = new() {
        Name = "Toptitle",
        FontName = PrimaryCjkFontName,
        FontSize = 64,
        PrimaryColour = Color.White,
        SecondaryColour = Color.FromArgb(255, 255, 0, 0),
        OutlineColour = Color.FromArgb(255, 20, 20, 20),
        BackColour = Color.FromArgb(SubtitleBackAlpha, Color.Black),
        Spacing = 0.4,
        Outline = 2.8,
        Shadow = 1.4,
        Alignment = AssAlignment.TopCenter,
        MarginL = 64,
        MarginR = 64,
        MarginV = 48,
        Encoding = 1
    };

    public static AssStyle NormalCommentStyle { get; set; } = new() {
        Name = "NormalComment",
        Alignment = AssAlignment.TopCenter,
        PrimaryColour = Color.FromArgb(DefaultSemiAlpha, Color.White),
        SecondaryColour = Color.FromArgb(DefaultSemiAlpha, Color.White),
        OutlineColour = Color.FromArgb(DefaultSemiAlpha, Color.Black),
        BackColour = Color.FromArgb(DefaultSemiAlpha, Color.Black)
    };

    public static AssStyle RtlCommentStyle { get; set; } = new() {
        Name = "RtlComment",
        Alignment = AssAlignment.TopCenter,
        PrimaryColour = Color.FromArgb(DefaultSemiAlpha, Color.White),
        SecondaryColour = Color.FromArgb(DefaultSemiAlpha, Color.White),
        OutlineColour = Color.FromArgb(DefaultSemiAlpha, Color.Black),
        BackColour = Color.FromArgb(DefaultSemiAlpha, Color.Black)
    };

    public static AssStyle TopCommentStyle { get; set; } = new() {
        Name = "TopComment",
        Alignment = AssAlignment.TopCenter,
        PrimaryColour = Color.White,
        SecondaryColour = Color.White,
        OutlineColour = Color.Black,
        BackColour = Color.Black
    };

    public static AssStyle BottomCommentStyle { get; set; } = new() {
        Name = "BottomComment",
        Alignment = AssAlignment.BottomCenter,
        PrimaryColour = Color.White,
        SecondaryColour = Color.White,
        OutlineColour = Color.Black,
        BackColour = Color.Black
    };

    public static List<AssStyle> Styles
        => new() {
            DefaultStyle.Clone(),
            SubtitleStyle.Clone(),
            ToptitleStyle.Clone(),
            NormalCommentStyle.Clone(),
            TopCommentStyle.Clone(),
            BottomCommentStyle.Clone(),
            RtlCommentStyle.Clone()
        };

    public string Name { get; set; } = "";

    public string FontName { get; set; } = DefaultFontName;

    public int FontSize { get; set; } = 50;

    public Color PrimaryColour { get; set; } = Color.White;

    public Color SecondaryColour { get; set; } = Color.White;

    public Color OutlineColour { get; set; } = Color.Black;

    public Color BackColour { get; set; } = Color.Black;

    public bool Bold { get; set; }

    public bool Italic { get; set; }

    public bool Underline { get; set; }

    public bool StrikeOut { get; set; }

    public int ScaleX { get; set; } = 100;

    public int ScaleY { get; set; } = 100;

    public double Spacing { get; set; }

    public double Angle { get; set; }

    public BorderStyleType BorderStyle { get; set; } = BorderStyleType.OutlineWithDropShadow;

    public double Outline { get; set; } = 1;

    public double Shadow {
        get => shadow;
        set {
            if (value < 0 || value > 4) {
                var newValue = value < 0 ? 0 : 4;
                Logger.Warn($"Shadow value out of range: {value}, setting it to {newValue}");
                value = newValue;
            }

            shadow = value;
        }
    }

    public AssAlignment Alignment { get; set; }

    public int MarginL { get; set; }

    public int MarginR { get; set; }

    public int MarginV { get; set; }

    public int Encoding { get; set; }

    public override string Key => "Style";

    public override IEnumerable<string> Values
        => new List<string> {
            Name,
            FontName,
            FontSize.ToString(CultureInfo.InvariantCulture),
            PrimaryColour.ToAss(),
            SecondaryColour.ToAss(),
            OutlineColour.ToAss(),
            BackColour.ToAss(),
            Bold.ToAss(),
            Italic.ToAss(),
            Underline.ToAss(),
            StrikeOut.ToAss(),
            ScaleX.ToString(CultureInfo.InvariantCulture),
            ScaleY.ToString(CultureInfo.InvariantCulture),
            Spacing.ToString("0.##", CultureInfo.InvariantCulture),
            Angle.ToString("0.00", CultureInfo.InvariantCulture),
            $"{BorderStyle:d}",
            Outline.ToString("0.##", CultureInfo.InvariantCulture),
            Shadow.ToString("0.##", CultureInfo.InvariantCulture),
            $"{Alignment:d}",
            MarginL.ToString(CultureInfo.InvariantCulture),
            MarginR.ToString(CultureInfo.InvariantCulture),
            MarginV.ToString(CultureInfo.InvariantCulture),
            Encoding.ToString(CultureInfo.InvariantCulture)
        };

    public AssStyle Clone() => (AssStyle) MemberwiseClone();

    public AssStyle Scale(double scale) {
        FontSize = (FontSize * scale).RoundUp(10);
        Outline = Math.Round(Outline * scale, 1);
        Shadow = Math.Min(4, Math.Round(Shadow * scale, 1));
        MarginL = (MarginL * scale).RoundUp(10);
        MarginR = (MarginR * scale).RoundUp(10);
        MarginV = (MarginV * scale).RoundUp(10);

        return this;
    }

    public static AssStyle Parse(IEnumerable<string> content, IEnumerable<string> headers) {
        var style = new AssStyle();
        foreach (var p in content.Zip(headers, Tuple.Create)) {
            switch (p.Item2) {
                case "Name":
                    style.Name = p.Item1;
                    break;
                case "Fontname":
                    style.FontName = p.Item1;
                    break;
                case "Fontsize":
                    style.FontSize = double.Parse(p.Item1, CultureInfo.InvariantCulture).RoundUp();
                    break;
                case "PrimaryColour":
                    style.PrimaryColour = AssFormatter.ParseColor(p.Item1);
                    break;
                case "SecondaryColour":
                    style.SecondaryColour = AssFormatter.ParseColor(p.Item1);
                    break;
                case "OutlineColour":
                    style.OutlineColour = AssFormatter.ParseColor(p.Item1);
                    break;
                case "BackColour":
                    style.BackColour = AssFormatter.ParseColor(p.Item1);
                    break;
                case "Bold":
                    style.Bold = AssFormatter.ParseBool(p.Item1);
                    break;
                case "Italic":
                    style.Italic = AssFormatter.ParseBool(p.Item1);
                    break;
                case "Underline":
                    style.Underline = AssFormatter.ParseBool(p.Item1);
                    break;
                case "Strikeout":
                case "StrikeOut":
                    style.StrikeOut = AssFormatter.ParseBool(p.Item1);
                    break;
                case "ScaleX":
                    style.ScaleX = double.Parse(p.Item1, CultureInfo.InvariantCulture).RoundUp();
                    break;
                case "ScaleY":
                    style.ScaleY = double.Parse(p.Item1, CultureInfo.InvariantCulture).RoundUp();
                    break;
                case "Spacing":
                    style.Spacing = double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "Angle":
                    style.Angle = double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "BorderStyle":
                    style.BorderStyle = (BorderStyleType) int.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "Outline":
                    style.Outline = double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "Shadow":
                    style.Shadow = double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "Alignment":
                    style.Alignment = (AssAlignment) int.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "MarginL":
                    style.MarginL = (int) double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "MarginR":
                    style.MarginR = (int) double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "MarginV":
                    style.MarginV = (int) double.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
                case "Encoding":
                    style.Encoding = int.Parse(p.Item1, CultureInfo.InvariantCulture);
                    break;
            }
        }

        return style;
    }
}
