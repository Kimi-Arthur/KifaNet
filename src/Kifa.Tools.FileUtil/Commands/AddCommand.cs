using System;
using System.Collections.Generic;
using System.Linq;
using CommandLine;
using Kifa.Api.Files;
using Kifa.Jobs;
using Kifa.Service;
using NLog;

namespace Kifa.Tools.FileUtil.Commands;

[Verb("add", HelpText = "Add file entry.")]
public class AddCommand : KifaCommand {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    [Value(0, Required = true, HelpText = "Target file(s) to upload.")]
    public IEnumerable<string> FileNames { get; set; }

    [Option('q', "quick", HelpText = "Check file in quick mode. Won't update registration.")]
    public bool QuickMode { get; set; } = false;

    [Option('f', "force", HelpText = "Check file integrity even if it is already registered.")]
    public bool ForceRecheck { get; set; } = false;

    [Option('m', "mirror-host",
        HelpText = "Mirror the file to the given host before checking if needed.")]
    public string? MirrorHost { get; set; }

    [Option('k', "keep-mirror", HelpText = "Keep the mirror version after checking.")]
    public bool KeepMirror { get; set; } = false;

    [Option('a', "include-all", HelpText = "Include all files already registered or ignored.")]
    public bool IncludeAll { get; set; } = false;

    [Option('S', "show-size", HelpText = "Show size for each file and total size (can be slow).")]
    public bool ShowSize { get; set; } = false;

    [Option('M', "save-time", HelpText = "Record file modification time in FileInformation.")]
    public bool SaveTime { get; set; } = false;

    public override int Execute(KifaTask? task = null) {
        var files = KifaFile.FindExistingFiles(FileNames, shouldIgnoreFiles: !IncludeAll);
        var selected = SelectMany(files,
            file => ShowSize ? $"{file} ({file.Length.ToSizeString()})" : file.ToString(),
            new Func<List<KifaFile>, string>(choices
                => $"files{(ShowSize ? $" ({choices.Sum(c => c.Length).ToSizeString()})" : "")} to add"));

        if (selected.Status != KifaActionStatus.OK) {
            ExecuteItem("files to add", () => selected);
            return LogSummary();
        }

        SetTotalItems(selected.Value.Count);
        foreach (var file in selected.Value) {
            file.MirrorHost = MirrorHost;
            ExecuteItem(file.ToString(), () => AddFile(file));
            file.Dispose();
        }

        // TODO: This should be moved to somewhere.
        // Logger.Info("Looking for potential non-existing files to remove.");
        //
        // try {
        //     files = KifaFile.FindPotentialFiles(FileNames);
        // } catch (Exception ex) {
        //     Logger.Error(ex, "Failed to find potential non-existing files to remove.");
        //     return LogSummary();
        // }
        //
        // var filesToRemove = files.Where(file => file.HasEntry && !file.Registered && !file.Exists())
        //     .ToList();
        //
        // if (filesToRemove.Count > 0) {
        //     Console.Write(
        //         $"The following {filesToRemove.Count} files do not actually exist. Confirm removing them from system?");
        //     Console.ReadLine();
        //
        //     foreach (var file in filesToRemove) {
        //         file.Unregister();
        //     }
        // }

        return LogSummary();
    }

    KifaActionResult AddFile(KifaFile file) {
        Logger.Info($"Add {file}");
        var result = file.Add(QuickMode ? null : ForceRecheck,
            confirmPrompt: (prompt, suggested) => Confirm(prompt, suggested));
        if (SaveTime && result.IsAcceptable) {
            var timeResult =
                file.RecordLastModified((prompt, suggested) => Confirm(prompt, suggested));
            if (!timeResult.IsAcceptable || timeResult.Status == KifaActionStatus.Warning) {
                result = result.Status == KifaActionStatus.Warning
                    ? KifaActionResult.Warning($"{result.Message} {timeResult.Message}")
                    : timeResult;
            }
        }

        if (MirrorHost != null && !KeepMirror) {
            file.RemoveLocalMirrorFile();
        }

        return result;
    }
}
