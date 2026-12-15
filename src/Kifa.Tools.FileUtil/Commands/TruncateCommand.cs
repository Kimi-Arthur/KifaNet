using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommandLine;
using Kifa.Api.Files;
using Kifa.Jobs;
using Kifa.Service;

namespace Kifa.Tools.FileUtil.Commands;

[Verb("truncate",
    HelpText = "Special command to truncate the last byte of the files in case it ends with \\0.")]
class TruncateCommand : KifaCommand {
    [Value(0, Required = true, HelpText = "Target file(s) to upload.")]
    public IEnumerable<string> FileNames { get; set; } = [];

    [Option('S', "show-size", HelpText = "Show size for each file and total size (can be slow).")]
    public bool ShowSize { get; set; } = false;

    public override int Execute(KifaTask? task = null) {
        var files = KifaFile.FindExistingFiles(FileNames);
        var selected = SelectMany(files,
            file => ShowSize ? $"{file} ({file.Length.ToSizeString()})" : file.ToString(),
            new Func<List<KifaFile>, string>(choices
                => $"files{(ShowSize ? $" ({choices.Sum(c => c.Length).ToSizeString()})" : "")} to truncate"));
        if (selected.Status != KifaActionStatus.OK) {
            ExecuteItem("files to truncate", () => selected);
            return LogSummary();
        }

        SetTotalItems(selected.Value.Count);
        foreach (var file in selected.Value) {
            ExecuteItem(file.ToString(), () => TruncateFile(file));
        }

        return LogSummary();
    }

    static KifaActionResult TruncateFile(KifaFile file) {
        var truncatedFile = file.GetTruncatedFile();
        if (truncatedFile.Exists()) {
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message = $"Target truncate file {truncatedFile} already exists."
            };
        }

        file.Copy(truncatedFile, neverLink: true);
        using (var s = File.Open(truncatedFile.GetLocalPath(), FileMode.Open)) {
            s.Seek(-1, SeekOrigin.End);
            if (s.ReadByte() != 0) {
                return new KifaActionResult {
                    Status = KifaActionStatus.BadRequest,
                    Message = $"Last byte of {file} is not \\0"
                };
            }

            s.SetLength(s.Length - 1);
        }

        truncatedFile.Add();
        return new KifaActionResult {
            Status = KifaActionStatus.OK,
            Message = $"Truncated the last byte of {file} as a new file in {truncatedFile}"
        };
    }
}
