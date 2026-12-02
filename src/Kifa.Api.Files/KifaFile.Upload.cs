using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Kifa.Cloud.Google;
using Kifa.Cloud.Swisscom;
using Kifa.Cloud.Telegram;
using Kifa.IO;
using Kifa.Service;

namespace Kifa.Api.Files;

public partial class KifaFile {
    public static string TelegramCell {
        get => Late.Get(field);
        set => Late.Set(ref field, value);
    }

    public KifaActionResult Upload(List<CloudTarget> targets, bool deleteSource = false,
        bool useCache = false, bool downloadLocal = false, bool skipVerify = false,
        bool skipRegistered = false, Func<string, bool, bool>? confirmPrompt = null,
        bool recordModifiedTime = false) {
        UseCache = useCache | downloadLocal;

        KifaActionResult addResult;
        try {
            // We don't really need to check source, but we need the sha256 and size to continue.
            addResult = Add(false, confirmPrompt: confirmPrompt);
            if (FileInfo?.Sha256 == null || FileInfo?.Size == null) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Error,
                    Message = $"Failed to check source {this}: Sha256 or Size is missing."
                };
            }

            Logger.Debug($"Checked source {this}: sha256={FileInfo.Sha256}, size={FileInfo.Size}");
        } catch (Exception ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to check source {this}: {ex}"
            };
        }

        var result = new KifaBatchActionResult();
        if (addResult.Status == KifaActionStatus.Warning) {
            result.Add("check", addResult);
        }

        if (recordModifiedTime) {
            var timeResult = RecordLastModified(confirmPrompt);
            if (!timeResult.IsAcceptable || timeResult.Status == KifaActionStatus.Warning) {
                result.Add("last_modified", timeResult);
            }
        }

        result.AddRange(targets.Select(target => (target.ToString(),
            UploadOneFile(target, deleteSource, skipVerify, skipRegistered, confirmPrompt))));

        if (result.IsAcceptable) {
            if (downloadLocal) {
                result.Add("local", LocalMirrorFile.GetFile());
            }

            if (CleanupFiles(deleteSource, downloadLocal)) {
                result.Add("source", new KifaActionResult {
                    Status = KifaActionStatus.OK,
                    Message = $"Source {this} is removed."
                });
            }
        }

        return result;
    }

    string CreateLocation(CloudTarget target) {
        if (FileInfo?.Sha256 == null || FileInfo?.Size == null) {
            throw new UnableToDetermineLocationException(
                $"Sha256 {FileInfo?.Sha256} or size {FileInfo?.Size} is missing.");
        }

        var encodedSize = Length + target.FormatType.HeaderSize;
        Logger.Debug($"Supposed upload size is {encodedSize}.");

        return FileInfo.Locations.Keys.FirstOrDefault(l
            => new Regex(
                    $@"^{target.ServiceType.ToString().ToLower()}:[^/]+/\$/{FileInfo.Sha256}\.{target.FormatType}$")
                .Match(l).Success) ?? target.ServiceType switch {
            CloudServiceType.Google => GoogleDriveStorageClient.CreateLocation(FileInfo,
                target.FormatType),
            CloudServiceType.Swiss =>
                $"swiss:{SwisscomStorageClient.FindAccounts(FileInfo.RealId, $"/$/{FileInfo.Sha256}.{target.FormatType}", encodedSize)}/$/{FileInfo.Sha256}.{target.FormatType}",
            CloudServiceType.Tele => $"{TelegramStorageClient.CreateLocation(FileInfo, TelegramCell,
                encodedSize)}.{target.FormatType}",
            _ => ""
        };
    }

    static readonly HashSet<(string Sha256, string Target)> CheckedTargets = new();

    KifaActionResult UploadOneFile(CloudTarget target, bool deleteSource, bool skipVerify,
        bool skipRegistered, Func<string, bool, bool>? confirmPrompt = null) {
        string destinationLocation;
        try {
            destinationLocation = CreateLocation(target);
        } catch (Exception ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to create location to upload {this} to {target}: {ex}"
            };
        }

        using var destination = new KifaFile(destinationLocation);

        var targetKey = (FileInfo.Checked().Sha256.Checked(), target.ToString());
        if (CheckedTargets.Contains(targetKey)) {
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message =
                    $"Destination {destination} is already uploaded (check skipped as target is already checked)."
            };
        }

        Logger.Debug($"Will upload {this} to {destinationLocation}.");

        var alreadyRegistered = destination.Registered;
        if (!deleteSource && skipRegistered) {
            if (alreadyRegistered) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Pending,
                    Message = $"Skipped uploading of {this} to {destinationLocation} for now " +
                              "as it's supposed to be already uploaded..."
                };
            }
        }

        try {
            CheckDestination(destination, skipVerify, confirmPrompt);
            CheckedTargets.Add(targetKey);
            return alreadyRegistered || skipVerify
                ? new KifaActionResult {
                    Status = KifaActionStatus.Skipped,
                    Message = $"Destination {destination} is already uploaded."
                }
                : new KifaActionResult {
                    Status = KifaActionStatus.OK,
                    Message = $"Destination {destination} is already uploaded, now verified."
                };
        } catch (FileNotFoundException ex) {
            Logger.Trace(ex, $"File {destination} is not found. This is expected if not uploaded.");
        } catch (FileCorruptedException ex) {
            var confirmed = confirmPrompt?.Invoke(
                $"Existing destination {destination} failed check ({ex.Message}). Confirm deleting it to re-upload?",
                true) ?? false;
            if (!confirmed) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Skipped,
                    Message = $"Destination {destination} check failed ({ex.Message}), skipped."
                };
            }

            Logger.Warn(ex,
                $"Existing destination {destination} failed check ({ex.Message}). Deleting and re-uploading as confirmed...");
            try {
                destination.Delete();
            } catch (Exception deleteEx) {
                Logger.Warn(deleteEx,
                    $"Failed to delete corrupted destination {destination}: {deleteEx.Message}.");
            }
        } catch (Exception ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to check destination {destination}: {ex}"
            };
        }

        // Register the destination location so that it will go to the same place if retried in
        // another invocation. Unregister first as the existing entry is probably phantom as the
        // last step isn't enough to convince otherwise.
        destination.Unregister();
        destination.Register();

        try {
            Copy(destination);
        } catch (Exception ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to copy to destination {destination}: {ex}"
            };
        }

        try {
            CheckDestination(destination, skipVerify, confirmPrompt);
            CheckedTargets.Add(targetKey);
            return new KifaActionResult {
                Status = KifaActionStatus.OK,
                Message =
                    $"Uploaded to destination {destination}{(skipVerify ? " without verification" : "")}."
            };
        } catch (Exception ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to check destination {destination} after uploading: {ex}"
            };
        }
    }

    static void CheckDestination(KifaFile destination, bool skipVerify,
        Func<string, bool, bool>? confirmPrompt = null) {
        // We still need to check whether file exists or not even if we skipVerify.
        if (!destination.Exists()) {
            throw new FileNotFoundException($"Unable to find destination {destination}.");
        }

        if (skipVerify) {
            return;
        }

        destination.Add(confirmPrompt: confirmPrompt);
    }

    bool CleanupFiles(bool deleteSource, bool downloadLocal) {
        if (!downloadLocal) {
            RemoveLocalMirrorFile();
        }

        if (deleteSource) {
            if (IsCloud) {
                Logger.Warn($"Source {this} is not removed as it's in cloud.");
            } else if (Exists()) {
                Delete();
                FileInformation.Client.RemoveLocation(Id, ToString());
                Logger.Debug($"Source {this} is removed since upload is successful.");
                return true;
            }
        }

        return false;
    }
}
