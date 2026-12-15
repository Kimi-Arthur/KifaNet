using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CommandLine;
using Kifa.Api.Files;
using Kifa.IO;
using Kifa.Jobs;
using Kifa.Service;
using NLog;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Kifa.Tools.FileUtil.Commands;

[Verb("extract", HelpText = "Extract files and add to system.")]
public class ExtractCommand : KifaCommand {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    [Value(0, Required = true, HelpText = "Target archive file(s) to extract.")]
    public IEnumerable<string> FileNames { get; set; }

    [Option('p', "password", HelpText = "Password for the archive.")]
    public string? Password { get; set; }

    [Option('e', "encoding",
        HelpText = "Encoding of the archive, typically for zip files with GB18030.")]
    public string? ArchiveEncoding { get; set; }

    [Option('d', "delete-source",
        HelpText = "Delete source archive files in case extraction is successful and verified.")]
    public bool DeleteSource { get; set; } = false;

    Encoding? encoding;
    Encoding Encoding => encoding ??= GetArchiveEncoding();

    [Option('s', "archive-separator",
        HelpText =
            "Separator between archive name and entry name. Default is not prepend archive name.")]
    public string? ArchiveNameSeparator { get; set; }

    [Option('a', "include-all", HelpText = "Include all files, including ignored ones.")]
    public bool IncludeAll { get; set; } = false;

    [Option('S', "show-size", HelpText = "Show size for each file and total size (can be slow).")]
    public bool ShowSize { get; set; } = false;

    public override int Execute(KifaTask? task = null) {
        var files = KifaFile.FindExistingFiles(FileNames, shouldIgnoreFiles: false);
        var selected = SelectMany(files,
            file => ShowSize ? $"{file} ({file.FileInfo?.Size.ToSizeString()})" : file.ToString(),
            new Func<List<KifaFile>, string>(choices
                => $"files{(ShowSize ? $" ({choices.Sum(c => c.FileInfo?.Size ?? 0).ToSizeString()})" : "")} to extract from"));

        if (selected.Status != KifaActionStatus.OK) {
            ExecuteItem("files to extract from", () => selected);
            return LogSummary();
        }

        SetTotalItems(selected.Value.Count);
        foreach (var file in selected.Value) {
            ExecuteItem(file.ToString(), () => ExtractFile(file));
            file.Dispose();
        }

        return LogSummary();
    }

    Encoding GetArchiveEncoding() {
        if (ArchiveEncoding == null) {
            return Encoding.UTF8;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(ArchiveEncoding);
    }

    KifaActionResult ExtractFile(KifaFile archiveFile) {
        var folder = archiveFile.Parent;
        var archive = ArchiveFactory.OpenArchive(archiveFile.GetLocalPath(), new ReaderOptions {
            Password = Password,
            ArchiveEncoding = new ArchiveEncoding {
                Default = Encoding
            }
        });

        var entries = archive.Entries.Where(entry => !entry.IsDirectory).Select(entry => (
            Entry: entry,
            File: folder.GetFile(ArchiveNameSeparator != null
                ? $"{archiveFile.BaseName}{ArchiveNameSeparator}{entry.Key.Checked()}"
                : entry.Key.Checked()))).Where(entry => {
                    Logger.Notice(()
                        => $"File:\t{entry.File} {entry.File.ExistsSomewhere()}, {entry.File.Exists(entry.Entry.Size)}");
                    Logger.Notice(()
                        => $"Expected:\tsize={entry.Entry.Size}, crc32={entry.Entry.GetCrc32InHex()}");
                    Logger.Notice(()
                        => $"Found:\tsize={entry.File.FileInfo?.Size}, crc32={entry.File.FileInfo?.Crc32}");

                    if (entry.File.ExistsSomewhere() && entry.File.FileInfo?.Size == entry.Entry.Size &&
                        (entry.Entry.GetCrc32InHex() == null ||
                         entry.File.FileInfo?.Crc32 == entry.Entry.GetCrc32InHex())) {
                        Logger.Debug(
                            $"Target file {entry.File} for {entry.Entry.Key} already exists and has the same size ({entry.Entry.Size}) and crc32 ({entry.Entry.GetCrc32InHex()}). Skipped.");
                        return false;
                    }

                    if (entry.File.Exists(entry.Entry.Size)) {
                        Logger.Debug(
                            $"Target file {entry.File} for {entry.Entry.Key} already exists locally. Skipped.");
                        return false;
                    }

                    return true;
                }).ToList();

        var selected = SelectMany(entries,
            entry
                => $"{entry.Entry.Key}: {entry.Entry.Size} ({entry.Entry.GetCrc32InHex()}) => {entry.File}",
            new Func<List<(IArchiveEntry Entry, KifaFile File)>, string>(choices
                => $"entries ({choices.Sum(c => c.Entry.Size).ToSizeString()}) to extract"),
            defaultReply: GetDefaultExtractReply(entries, folder.Id));

        if (selected.Status != KifaActionStatus.OK) {
            var results = new KifaBatchActionResult();
            results.Add("extract", selected);
            results.AddRange(RemoveArchiveFilesIfRequested(archive, archiveFile.ToString()));
            return results;
        }

        try {
            return ExtractSolidArchive(archive, selected.Value, archiveFile.ToString());
        } catch (Exception ex) {
            Logger.Trace(ex,
                $"Failed to extract as solid archive: {ex.Message}. Falling back to normal archive extraction.");
            return ExtractNormalArchive(archive, selected.Value, archiveFile.ToString());
        }
    }

    string GetDefaultExtractReply(List<(IArchiveEntry Entry, KifaFile File)> entries, string folderId) {
        if (IncludeAll) {
            return AllChoices;
        }

        var matchingIndexes = new List<int>();
        for (var i = 0; i < entries.Count; i++) {
            if (!entries[i].File.IsIgnored(folderId)) {
                matchingIndexes.Add(i + 1);
            }
        }

        return matchingIndexes.Count == entries.Count ? AllChoices
            : matchingIndexes.Count > 0 ? string.Join(",", matchingIndexes)
            : EmptyChoice;
    }

    KifaBatchActionResult ExtractSolidArchive(IArchive archive,
        List<(IArchiveEntry Entry, KifaFile File)> selected, string archiveFile) {
        var results = new KifaBatchActionResult();

        // The enumerator way is adopted due to the issue mentioned in
        // https://stackoverflow.com/a/44379540.
        using var reader = archive.ExtractAllEntries();
        var enumerator = selected.GetEnumerator();
        var valid = enumerator.MoveNext();

        var extractedCount = 0;
        while (reader.MoveToNextEntry()) {
            if (valid && reader.Entry.Key == enumerator.Current.Entry.Key) {
                var current = enumerator.Current;
                results.Add(reader.Entry.Key.Checked(), KifaActionResult.FromAction(() => {
                    Logger.Info($"Extracting {reader.Entry.Key} to {current.File}...");
                    ExtractOneEntry(current.Entry, current.File,
                        targetPath => reader.WriteEntryTo(targetPath));
                    extractedCount++;
                    Logger.Info($"Extracted {reader.Entry.Key} to {current.File}.");
                }));

                valid = enumerator.MoveNext();
            } else {
                Logger.Trace($"Ignored {reader.Entry.Key}");
            }
        }

        if (extractedCount < selected.Count || !results.IsAcceptable) {
            throw new Exception(
                $"Only extracted {extractedCount} files out of {selected.Count} requested, or encountered extraction errors.");
        }

        results.AddRange(RemoveArchiveFilesIfRequested(archive, archiveFile));
        return results;
    }

    KifaBatchActionResult ExtractNormalArchive(IArchive archive,
        List<(IArchiveEntry Entry, KifaFile File)> selected, string archiveFile) {
        var results = new KifaBatchActionResult();
        foreach (var (entry, file) in selected) {
            results.Add(entry.Key.Checked(),
                KifaActionResult.FromAction(() => {
                    Logger.Info($"Extracting {entry.Key} to {file}...");
                    ExtractOneEntry(entry, file, targetPath => entry.WriteToFile(targetPath));
                    Logger.Info($"Extracted {entry.Key} to {file}.");
                }));
        }

        if (results.IsAcceptable) {
            results.AddRange(RemoveArchiveFilesIfRequested(archive, archiveFile));
        }

        return results;
    }

    public void ExtractOneEntry(IArchiveEntry entry, KifaFile file, Action<string> extractAction) {
        file.EnsureLocalParent();
        var tempFile = file.GetIgnoredFile();

        Logger.Debug($"Write {entry.Key} to {file}");
        var tempLocalPath = tempFile.GetLocalPath();
        Logger.Debug($"Extract {entry.Key} to temp location {tempLocalPath}");
        extractAction(tempLocalPath);

        // Workaround for SharpCompress RAR5 stored+encrypted entry bug where UnstoreFile()
        // fails to stop at DestUnpSize == 0 and reads up to CompressedSize (appending 1-15 bytes
        // of AES-256-CBC block padding).
        // Introduced in https://github.com/adamhathcock/sharpcompress/commit/b6340f14584b5f6fdaf6547c4e1d3a7bf0da9b47
        // Current code: https://github.com/adamhathcock/sharpcompress/blob/67ceab7443524daa494c4e16257e4c8ae7f79d1b/src/SharpCompress/Compressors/Rar/UnpackV2017/Unpack.cs#L125-L138
        if (entry is { CompressionType: CompressionType.Rar, IsEncrypted: true } &&
            entry.CompressedSize > entry.Size && entry.CompressedSize - entry.Size < 16) {
            using var fs = File.OpenWrite(tempLocalPath);
            if (fs.Length > entry.Size && fs.Length <= entry.CompressedSize) {
                Logger.Warn(
                    $"Truncating extracted encrypted RAR entry {entry.Key} from {fs.Length} to expected Size={entry.Size} (removing {fs.Length - entry.Size} AES padding bytes).");
                fs.SetLength(entry.Size);
            }
        }

        tempFile.Add(expectedSize: entry.Size);

        var expectedCrc = entry.GetCrc32InHex();
        if (tempFile.FileInfo?.Size != entry.Size ||
            (expectedCrc != null && tempFile.FileInfo?.Crc32 != expectedCrc)) {
            throw new FileCorruptedException(
                $"File {tempFile} should have size={entry.Size}, crc32={expectedCrc}, but has size={tempFile.FileInfo?.Size}, crc32={tempFile.FileInfo?.Crc32}.");
        }

        Logger.Debug(
            $"File {tempFile} has the expected size={entry.Size} and crc32={expectedCrc}. Fast copy to {file}");
        tempFile.Copy(file);

        file.Add(expectedSize: entry.Size);
        tempFile.Delete();
        FileInformation.Client.RemoveLocation(tempFile.Id, tempFile.ToString());
        Logger.LogResult(FileInformation.Client.Delete(tempFile.Id),
            $"Removal of file info {tempFile.Id}");
    }

    public IEnumerable<(string item, KifaActionResult result)> RemoveArchiveFilesIfRequested(
        IArchive archive, string archiveFile) {
        if (!DeleteSource) {
            return [];
        }

        var volumeFiles = archive.Volumes.Select(v => v.FileName).ToList();

        // The check is needed due to https://github.com/adamhathcock/sharpcompress/issues/1331.
        if (volumeFiles.Any(f => f == null)) {
            Logger.Warn(
                $"Unexpected null volume files [{volumeFiles.JoinBy(", ")}]. Replaced with the original filename: {archiveFile}");
            volumeFiles = [archiveFile];
        }

        var items = new List<(string Display, string? LogicalId, KifaFile? LocalFile)>();
        var seenLogicalIds = new HashSet<string>();
        var seenLocalFiles = new HashSet<string>();

        foreach (var v in volumeFiles) {
            var file = new KifaFile(v);
            if (file.Registered) {
                if (seenLogicalIds.Add(file.Id)) {
                    var otherLinks = file.FileInfo.Checked().GetAllLinks();
                    otherLinks.Remove(file.Id);
                    if (otherLinks.Count > 0) {
                        Logger.Info(
                            $"Source archive {file.Id} has other linked FileInfo entries that will be kept: [{otherLinks.JoinBy(", ")}].");
                    }

                    items.Add((file.Id, file.Id, null));
                }
            } else {
                if (seenLocalFiles.Add(file.ToString())) {
                    items.Add((file.ToString(), null, file));
                }
            }
        }

        var defaultReply = items.Any(item => item.LogicalId != null) ? EmptyChoice : AllChoices;

        var toBeRemoved = SelectMany(items,
            item => item.Display,
            choiceSummaryString: "source archive files to remove",
            defaultReply: defaultReply,
            rememberSelection: false);

        if (toBeRemoved.Status != KifaActionStatus.OK) {
            return [("source archive files to remove", toBeRemoved)];
        }

        var selectedItems = toBeRemoved.Value.Checked();
        Logger.Info(
            $"Confirmed removing {selectedItems.Count} source archive items for {archiveFile}: [{selectedItems.Select(i => i.Display).JoinBy(", ")}]");

        return selectedItems.Select(item => {
            Logger.Info($"Removing source archive item {item.Display}...");
            var result = RemoveOneArchiveItem(item);
            Logger.LogResult(result, $"removal of source archive item {item.Display}");
            return ($"Remove {item.Display}", result);
        }).ToList();
    }

    public KifaActionResult RemoveOneArchiveItem(
        (string Display, string? LogicalId, KifaFile? LocalFile) item) {
        if (item.LogicalId != null) {
            return KifaFile.RemoveLogical(item.LogicalId, removeLinkOnly: false, force: false,
                confirmPrompt: (prompt, suggested) => Confirm(prompt, suggested));
        }

        if (item.LocalFile != null) {
            return RemoveOneArchiveFile(item.LocalFile);
        }

        return KifaActionResult.Skipped("No archive file to remove.");
    }

    public KifaActionResult RemoveOneArchiveFile(KifaFile file) {
        if (file.Registered) {
            return KifaFile.RemoveLogical(file.Id, removeLinkOnly: false, force: false,
                confirmPrompt: (prompt, suggested) => Confirm(prompt, suggested));
        }

        return file.RemoveInstance(removeLinkOnly: false, force: true);
    }
}

public static class IEntryExtension {
    public static string? GetCrc32InHex(this IEntry entry)
        => (int) entry.Crc == 0 || entry.Size == 0 ? null : ((int) entry.Crc).ToHexString();
}
