using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Kifa.Subtitle.Ass;

namespace Kifa.Tools.SubUtil.Commands;

partial class ImportCommand {
    static string FixSubtitle(Stream stream, string title, string releaseId) {
        var sub = AssDocument.Parse(stream);
        sub = FixSubtitleResolution(sub);
        sub = RemoveFadElement(sub);
        sub = FixStyles(sub);
        sub = FixTitle(sub, title, releaseId);

        return sub.ToString();
    }

    static string CleanSubtitle(Stream stream) {
        var lines = new List<string>();
        using (var sr = new StreamReader(stream)) {
            string? line;
            while ((line = sr.ReadLine()) != null) {
                lines.Add(line);
            }
        }

        return string.Join("\n", lines) + "\n";
    }

    static AssDocument FixStyles(AssDocument sub) {
        var styleSection = sub.Sections.OfType<AssStylesSection>().FirstOrDefault();
        if (styleSection == null) {
            styleSection = new AssStylesSection {
                Styles = AssStyle.Styles
            };
            sub.Sections.Insert(1, styleSection);
        } else {
            var existingStyleNames = styleSection.Styles.Select(s => s.Name).ToHashSet();
            foreach (var standardStyle in AssStyle.Styles) {
                if (!existingStyleNames.Contains(standardStyle.Name)) {
                    styleSection.Styles.Add(standardStyle);
                }
            }
        }

        return sub;
    }

    static AssDocument FixTitle(AssDocument sub, string title, string releaseId) {
        if (sub.Sections.FirstOrDefault(s => s is AssScriptInfoSection) is AssScriptInfoSection header) {
            header.Title = title;
            header.OriginalScript = releaseId;
        }

        return sub;
    }

    internal static AssDocument FixSubtitleResolution(AssDocument sub) {
        if (!(sub.Sections.FirstOrDefault(s => s is AssScriptInfoSection) is AssScriptInfoSection
                header)) {
            return sub;
        }

        var scriptHeight =
            header.PlayResY > 0 ? header.PlayResY : AssScriptInfoSection.DefaultPlayResY;

        var scriptWidth =
            header.PlayResX > 0 ? header.PlayResX : AssScriptInfoSection.DefaultPlayResX;

        if (scriptWidth == AssScriptInfoSection.PreferredPlayResX &&
            scriptHeight == AssScriptInfoSection.PreferredPlayResY) {
            return sub;
        }

        header.PlayResX = AssScriptInfoSection.PreferredPlayResX;
        header.PlayResY = AssScriptInfoSection.PreferredPlayResY;

        // Pillarboxed 1080p (e.g. 1440x1080 4:3 -> 1920x1080 16:9): preserve 1080p font height & MarginV,
        // and shift horizontal MarginL/MarginR + explicit X positions into the centered 4:3 active frame.
        if (scriptHeight == AssScriptInfoSection.PreferredPlayResY &&
            scriptWidth > 0 && scriptWidth < AssScriptInfoSection.PreferredPlayResX) {
            var pillarPad = (AssScriptInfoSection.PreferredPlayResX - scriptWidth) / 2;
            foreach (var styleSection in sub.Sections.OfType<AssStylesSection>()) {
                foreach (var styleLine in styleSection.Styles) {
                    styleLine.MarginL += pillarPad;
                    styleLine.MarginR += pillarPad;
                }
            }

            foreach (var eventsSection in sub.Sections.OfType<AssEventsSection>()) {
                foreach (var dialogue in eventsSection.Events.OfType<AssDialogue>()) {
                    if (dialogue.MarginL > 0) {
                        dialogue.MarginL += pillarPad;
                    }

                    if (dialogue.MarginR > 0) {
                        dialogue.MarginR += pillarPad;
                    }

                    foreach (var controlTextElement in dialogue.Text.TextElements
                                 .OfType<AssDialogueControlTextElement>()) {
                        foreach (var e in controlTextElement.Elements) {
                            switch (e) {
                                case OnePointFunction op:
                                    op.Position = new PointF(op.Position.X + pillarPad,
                                        op.Position.Y);
                                    break;
                                case MoveFunction mv:
                                    mv.StartPosition = new PointF(mv.StartPosition.X + pillarPad,
                                        mv.StartPosition.Y);
                                    mv.EndPosition = new PointF(mv.EndPosition.X + pillarPad,
                                        mv.EndPosition.Y);
                                    break;
                            }
                        }
                    }
                }
            }

            return sub;
        }

        var scaleX = AssScriptInfoSection.PreferredPlayResX * 1.0 / scriptWidth;
        var scaleY = AssScriptInfoSection.PreferredPlayResY * 1.0 / scriptHeight;
        Logger.Debug(
            $"Scale by {scaleX} x {scaleY} ({scriptWidth} -> {AssScriptInfoSection.PreferredPlayResX}, {scriptHeight} -> {AssScriptInfoSection.PreferredPlayResY})");

        foreach (var styleSection in sub.Sections.Where(s => s is AssStylesSection)) {
            foreach (var line in styleSection.AssLines) {
                if (line is AssStyle styleLine) {
                    styleLine.Scale(scaleY);
                }
            }
        }

        foreach (var eventsSection in sub.Sections.Where(s => s is AssEventsSection)) {
            foreach (var line in eventsSection.AssLines) {
                if (line is AssDialogue dialogue) {
                    foreach (var element in dialogue.Text.TextElements) {
                        if (element is AssDialogueControlTextElement controlTextElement) {
                            foreach (var e in controlTextElement.Elements) {
                                e.Scale(scaleX, scaleY);
                            }
                        }
                    }
                }
            }
        }

        return sub;
    }

    static AssDocument RemoveFadElement(AssDocument sub) {
        foreach (var eventsSection in sub.Sections.Where(s => s is AssEventsSection)) {
            foreach (var line in eventsSection.AssLines) {
                if (line is AssDialogue dialogue) {
                    foreach (var element in dialogue.Text.TextElements) {
                        if (element is AssDialogueControlTextElement controlTextElement) {
                            controlTextElement.Elements = controlTextElement.Elements
                                .Where(e => e is not FadeTimeFunction).ToList();
                        }
                    }
                }
            }
        }

        Logger.Debug("Removed all fad elements if any.");

        return sub;
    }
}
