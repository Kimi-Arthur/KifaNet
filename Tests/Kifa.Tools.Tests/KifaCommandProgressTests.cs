using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommandLine;
using Kifa.Jobs;
using Kifa.Service;
using Xunit;

namespace Kifa.Tools.Tests;

public class KifaCommandProgressTests {
    [Verb("upload")]
    class TestUploadCommand : KifaCommand {
        public List<string> ProgressUpdates { get; } = [];

        public override int Execute(KifaTask? task = null) => 0;

        public void BeginBatch(int total, string? label = null) => SetTotalItems(total, label);

        public void ResetProgress() => ClearProgress();

        public void RunItemAction(string item, Action action, bool silent = false)
            => ExecuteItem(item, action, silent: silent);

        public void RunItemFunc(string item, Func<KifaActionResult> action, bool silent = false)
            => ExecuteItem(item, action, silent: silent);

        protected override void UpdateProgress(int completed, int total, string? message = null,
            bool force = false) {
            var percent = total > 0 ? completed * 100 / total : 0;
            ProgressUpdates.Add(
                $"{completed}/{total} ({percent}%){string.FormatOrEmpty($" {message}")}");
        }

        protected override void UpdateProgress(string status, bool force = false)
            => ProgressUpdates.Add(status);
    }

    [Fact]
    public void SetTotalItems_ReportsProgressAcrossExecuteItemOverloads() {
        var cmd = new TestUploadCommand();
        cmd.BeginBatch(3);

        cmd.RunItemAction("item1", () => { });
        cmd.RunItemFunc("item2", () => KifaActionResult.Success());
        cmd.RunItemAction("item3", () => { });

        Assert.Equal([
            "0/3 (0%) upload item1",
            "1/3 (33%) upload item2",
            "2/3 (66%) upload item3",
            "3/3 (100%) upload"
        ], cmd.ProgressUpdates);
    }

    [Fact]
    public void ExecuteItem_WithoutSetTotalItems_DoesNotEmitProgress() {
        var cmd = new TestUploadCommand();

        cmd.RunItemAction("item1", () => { });
        cmd.RunItemFunc("item2", () => KifaActionResult.Success());

        Assert.Empty(cmd.ProgressUpdates);
    }

    [Fact]
    public void SetTotalItems_ResetsCountAndLabelForNextBatch() {
        var cmd = new TestUploadCommand();

        cmd.BeginBatch(1);
        cmd.RunItemAction("first", () => { });

        cmd.BeginBatch(2, "verify");
        cmd.RunItemAction("second", () => { });
        cmd.RunItemAction("third", () => { });

        Assert.Equal([
            "0/1 (0%) upload first",
            "1/1 (100%) upload",
            "0/2 (0%) verify second",
            "1/2 (50%) verify third",
            "2/2 (100%) verify"
        ], cmd.ProgressUpdates);
    }

    [Fact]
    public void ExecuteItem_WhenStopRequested_DoesNotIncrementCompleted() {
        var cmd = new TestUploadCommand();
        cmd.BeginBatch(2);

        cmd.RunItemAction("item1", () => { });
        cmd.StopRequested = true;
        cmd.RunItemAction("item2", () => { });

        Assert.Equal(["0/2 (0%) upload item1"], cmd.ProgressUpdates);
    }

    [Fact]
    public async Task WaitIfPaused_EmitsPausedAndResumesProgress() {
        var cmd = new TestUploadCommand();
        cmd.BeginBatch(2);
        cmd.RunItemAction("item1", () => { });

        cmd.PauseRequested = true;
        var runTask = Task.Run(() => cmd.RunItemAction("item2", () => { }));

        while (!cmd.IsPaused) {
            await Task.Delay(10);
        }

        cmd.PauseRequested = false;
        await runTask;

        Assert.Equal([
            "0/2 (0%) upload item1",
            "[PAUSED] 1/2 (50%) upload",
            "1/2 (50%) upload item2",
            "2/2 (100%) upload"
        ], cmd.ProgressUpdates);
    }
}
