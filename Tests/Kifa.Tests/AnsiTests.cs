using FluentAssertions;
using Xunit;

namespace Kifa.Tests;

public class AnsiTests {
    [Fact]
    public void Ansi_CsiAndOsc() {
        Ansi.Csi("22;2t").Should().Be("\u001b[22;2t");
        Ansi.Osc("0;hello").Should().Be("\u001b]0;hello\u0007");
        Ansi.Osc(1337, "File=;inline=1:abc").Should().Be("\u001b]1337;File=;inline=1:abc\u0007");
    }

    [Fact]
    public void Ansi_SgrAndReset() {
        Ansi.Sgr(32).Should().Be("\u001b[32m");
        Ansi.Foreground(AnsiColor.Green).Should().Be("\u001b[32m");
        Ansi.Background(AnsiColor.Green).Should().Be("\u001b[42m");
        Ansi.Background(AnsiColor.BrightWhite).Should().Be("\u001b[107m");
        Ansi.Reset.Should().Be("\u001b[0m");
    }

    [Fact]
    public void Ansi_TitleHelpers() {
        Ansi.PushTitle.Should().Be("\u001b[22;2t");
        Ansi.PopTitle.Should().Be("\u001b[23;2t");
        Ansi.SetTitle("progress\x1b[0m\x07\r\nnext").Should().Be("\u001b]2;progress[0m next\u0007");
    }

    [Fact]
    public void Ansi_SanitizeOscText() {
        Ansi.SanitizeOscText("a\u001bb\u0007c\rd\ne").Should().Be("abcd e");
    }

    [Fact]
    public void Ansi_Colored() {
        Ansi.Colored(null, AnsiColor.Red).Should().BeNull();
        Ansi.Colored("", AnsiColor.Red).Should().Be("");
        Ansi.Colored("msg", AnsiColor.Red).Should().Be("\u001b[31mmsg\u001b[0m");

        var inner = Ansi.Colored("warn", AnsiColor.Yellow);
        Ansi.Colored($"[{inner}]", AnsiColor.Green)
            .Should().Be("\u001b[32m[\u001b[33mwarn\u001b[0m\u001b[32m]\u001b[0m");
    }
}
