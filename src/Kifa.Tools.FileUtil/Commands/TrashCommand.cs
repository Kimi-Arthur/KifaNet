using System;
using System.Collections.Generic;
using System.Linq;
using CommandLine;
using Kifa.Api.Files;
using Kifa.IO;
using Kifa.Jobs;
using Kifa.Service;
using NLog;

namespace Kifa.Tools.FileUtil.Commands;

[Verb("trash", HelpText = "Move the file to trash.")]
public class TrashCommand : KifaCommand {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    [Value(0, Required = true, HelpText = "Target files to trash.")]
    public IEnumerable<string> FileNames { get; set; }

    [Option('c', "category", Required = true,
        HelpText = "Category of the files to trash. Suggested: Anime, Covers, etc.")]
    public string Category { get; set; }

    [Option('w', "reason", Required = true,
        HelpText =
            "Attach reason to the trashed files after the top datetime folder. No space should be here.")]
    public virtual string Reason { get; set; }

    [Option('r', "restore", HelpText = "Restore trashed files")]
    public bool Restore { get; set; } = false;

    [Option('a', "include-all", HelpText = "Include all files already registered or ignored.")]
    public bool IncludeAll { get; set; } = false;

    [Option('S', "show-size", HelpText = "Show size for each file and total size (can be slow).")]
    public bool ShowSize { get; set; } = false;

    public string DateString {
        get => Late.Get(field);
        set => Late.Set(ref field, value);
    }

    public static string GetMostCommonBasePath(List<KifaFile> files) {
        if (files.Count == 0) {
            return "";
        }

        var parentSegmentsList = files
            .Select(f => f.ParentPath.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToList();

        var commonSegments = new List<string>();
        var firstSegments = parentSegmentsList[0];

        for (var i = 0; i < firstSegments.Length; i++) {
            var segment = firstSegments[i];
            if (parentSegmentsList.All(segments => i < segments.Length && segments[i] == segment)) {
                commonSegments.Add(segment);
            } else {
                break;
            }
        }

        return commonSegments.Count > 0 ? commonSegments[^1] : files[0].Name;
    }

    public override int Execute(KifaTask? task = null) {
        var fileNames = FileNames.ToList();
        var foundFiles = KifaFile.FindAllFiles(fileNames, shouldIgnoreFiles: !IncludeAll);
        DateString = DateTime.UtcNow.ToString("yyyy-MM-dd_HH.mm.ss.ffffff");

        if (Restore) {
            var selectedFileIds = SelectMany(foundFiles,
                file => ShowSize ? $"{file} ({file.FileInfo?.Size.ToSizeString()})" : file.ToString(),
                new Func<List<KifaFile>, string>(choices
                    => $"files{(ShowSize ? $" ({choices.Sum(c => c.FileInfo?.Size ?? 0).ToSizeString()})" : "")} to restore"));
            if (selectedFileIds.Status != KifaActionStatus.OK) {
                ExecuteItem("files to restore", () => selectedFileIds);
                return LogSummary();
            }

            Logger.Info("Should restore the files above.");
            return 1;
        } else {
            if (foundFiles.Count == 0) {
                Logger.Error("No files found.");
                return 1;
            }

            var trashPath =
                $"/Trash/{Category.Trim('/')}/{DateString}_{GetMostCommonBasePath(foundFiles)}_{Reason}"
                    .NormalizeFilePath();

            var selectedFiles = SelectMany(foundFiles,
                file => ShowSize ? $"{file} ({file.FileInfo?.Size.ToSizeString()})" : file.ToString(),
                new Func<List<KifaFile>, string>(choices
                    => $"files{(ShowSize ? $" ({choices.Sum(c => c.FileInfo?.Size ?? 0).ToSizeString()})" : "")} to trash to {trashPath}"));
            if (selectedFiles.Status != KifaActionStatus.OK) {
                ExecuteItem("files to trash", () => selectedFiles);
                return LogSummary();
            }

            var selectedFileIds = selectedFiles.Value.Select(file => file.Id).ToHashSet();

            var extraFileIds = selectedFiles.Value.SelectMany(f => f.FileInfo.Checked().GetAllLinks())
                .ToList();
            var extraSelected = SelectMany(extraFileIds, file => file,
                "extra versions of trashed files to trash");
            if (extraSelected.Status == KifaActionStatus.OK) {
                selectedFileIds.UnionWith(extraSelected.Value);
            }

            var confirmedTrashPath = Confirm("Confirm target folder to trash:", trashPath);
            if (confirmedTrashPath == null) {
                Logger.Warn("Action cancelled.");
                return 2;
            }

            trashPath = confirmedTrashPath.TrimEnd('/');

            SetTotalItems(selectedFileIds.Count);
            selectedFileIds.ForEach(fileId => ExecuteItem(fileId, () => Trash(fileId, trashPath)));
            return LogSummary();
        }
    }

    KifaActionResult Trash(string file, string trashPath)
        => KifaActionResult.FromAction(() => {
            var client = FileInformation.Client;
            var target = $"{trashPath}{file}";
            client.Link(file, target);
            Logger.Info($"Linked original FileInfo {file} to new FileInfo {target}.");

            var targetInfo = client.Get(target).Checked();
            foreach (var location in targetInfo.Locations.Keys) {
                var instance = new KifaFile(location);
                if (instance.Id == file) {
                    if (instance.IsLocal && instance.Exists()) {
                        var targetInstance = new KifaFile(instance.Host + targetInfo.Id);
                        instance.Move(targetInstance);
                        Logger.Info($"File {instance} moved to {targetInstance}.");
                        targetInstance.Register(true);
                        targetInstance.Add();
                    } else {
                        Logger.Warn($"File {instance} not found.");
                    }

                    client.RemoveLocation(targetInfo.Id, location);
                    Logger.Info($"Entry {location} removed.");
                }
            }

            client.Delete(file);
            Logger.Info($"Original FileInfo {file} removed.");
        });
}
