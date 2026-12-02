using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using GlobExpressions;
using Kifa.Cloud.BaiduCloud;
using Kifa.Cloud.Google;
using Kifa.Cloud.MegaNz;
using Kifa.Cloud.Swisscom;
using Kifa.Cloud.Telegram;
using Kifa.IO;
using Kifa.IO.FileFormats;
using Kifa.IO.StorageClients;
using Kifa.Service;
using NLog;

namespace Kifa.Api.Files;

public partial class KifaFile : IComparable<KifaFile>, IEquatable<KifaFile>, IDisposable {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    static FileInformationServiceClient FileInfoClient => FileInformation.Client;

    #region Configs

    public static string DefaultMirrorHost {
        get => Late.Get(field);
        set => Late.Set(ref field, value);
    }

    public static string SubtitlesHost { get; set; }

    public static string NfosHost { get; set; }

    public static string DefaultIgnoredPrefix { get; set; } = "@";

    public static HashSet<string> IgnoredPrefixes { get; set; } = new() {
        DefaultIgnoredPrefix
    };

    public static HashSet<string> IgnoredExtensions { get; set; } = new();

    public static string IgnoredPattern {
        get;
        set {
            field = value;
            ignoredFiles = null;
        }
    } = "$^";

    static Regex? ignoredFiles;

    static Regex IgnoredFiles => ignoredFiles ??= new Regex(IgnoredPattern, RegexOptions.Compiled);

    #endregion

    // Canonical `Id` that corresponds to a `FileInformation` object, without format etc.
    public string Id { get; set; }

    public FileInformation? FileInfo { get; set; }

    public StorageClient Client { get; set; }

    public KifaFile Parent => new($"{Host}{ParentPath}");

    // Path = ParentPath/BaseName.Extension = ParentPath/Name = PathSegments separated by '/'

    public List<string> PathSegments { get; }

    // Ends with a slash.
    public string ParentPath { get; }
    public string BaseName { get; }
    public string? Extension { get; }

    public string Name => string.FormatOr($"{BaseName}.{Extension}", BaseName);

    public string Path => $"{SlashToEmpty(ParentPath)}/{Name}";
    public string PathWithoutSuffix => $"{SlashToEmpty(ParentPath)}/{BaseName}";

    public string Host => Client.ToString();

    KifaFileFormat FileFormat { get; }

    static readonly Regex Sha256Pattern = new("^[0-9a-fA-F]{64}$");

    public bool IsCloud
        => Client is GoogleDriveStorageClient or TelegramStorageClient &&
           FileFormat is KifaFileV1Format or KifaFileV2Format &&
           Sha256Pattern.IsMatch(BaseName);

    public bool IsLocal => Client is FileStorageClient;

    public long Length {
        get {
            using var s = OpenRead();
            return s.Length;
        }
    }

    public bool Registered => FileInfo?.Locations?.GetValueOrDefault(ToString(), null) != null;

    public bool Allocated => FileInfo?.Locations?.ContainsKey(ToString()) ?? false;

    public bool HasEntry => FileInfo?.Locations?.ContainsKey(ToString()) == true;

    bool UseCache { get; set; }

    string? mirrorHost;

    public string MirrorHost {
        get => (mirrorHost ??= DefaultMirrorHost).Checked();
        set => mirrorHost = value;
    }

    // Note that if it exists in this server, this may differ from itself as it's using `Id` not
    // its actual `Path`. But normally it's for remote files.
    public KifaFile LocalMirrorFile => new($"{MirrorHost}{Id}", fileInfo: FileInfo);

    FileIdInfo? idInfo;

    // File id info including inode, size, modification time, always extracted from file system.
    public FileIdInfo? IdInfo => idInfo ??= Client.GetFileIdInfo(Path)?.With(f => f.HostId = Host);

    public string? FileId => IdInfo?.Id;

    public KifaFile(string? uri = null, string? id = null, FileInformation? fileInfo = null,
        bool useCache = false, HashSet<string>? allowedClients = null) {
        if (uri == null) {
            if (id == null) {
                id = fileInfo?.Id ?? throw new FileNotFoundException(
                    $"At least one of uri, id, fileInfo.Id should be non-null.");
            }

            uri = GetUri(id, allowedClients, fileInfo) ??
                  throw new FileNotFoundException($"Unable to infer an available uri for {id}.");
        }

        uri = NormalizeUri(uri);
        if (uri.EndsWith('/') && !uri.EndsWith("://") && uri.Count(c => c == '/') > 1) {
            uri = uri.TrimEnd('/');
        }

        // segments[0] is the client spec.
        var segments = uri.Split('/');
        PathSegments = [.. segments[1..]];
        ParentPath = "/" + string.Join("/", segments[1..^1]);

        var name = segments.Last();
        var lastDot = name.LastIndexOf('.');
        if (lastDot < 0) {
            BaseName = name;
            Extension = null;
        } else {
            BaseName = name[..lastDot];
            Extension = name.Substring(lastDot + 1);
        }

        Id = id ?? fileInfo?.Id ?? FileInformation.GetId(uri)!;
        FileInfo = fileInfo ?? FileInfoClient.Get(Id) ?? new FileInformation {
            Id = Id
        };

        FileInfo.Id ??= Id;

        if (Id != FileInfo.Id) {
            throw new FileCorruptedException($"File's ID doesn't match: {Id} vs {FileInfo?.Id}");
        }

        Client = GetClient(segments[0]);

        FileFormat = KifaFileV2Format.Get(uri) ?? KifaFileV1Format.Get(uri) ??
            KifaFileV0Format.Get(uri) ?? RawFileFormat.Instance;
        UseCache = useCache;
    }

    static readonly Regex NormalizedFileUriPattern = new("[^:/]+:[^:/]+/.*");

    static readonly Regex NormalizedWebUriPattern = new("(http|https|ftp)://.*");

    static readonly Regex ConsecutiveSlashesPattern = new("/{2,}");

    // Supported uri examples:
    //   - Canonical paths (conversion goal):
    //     - baidu:Pimix_1/a/b/c/d.txt.v1
    //     - mega:0z/a/b/c/d.txt
    //     - local:cubie/a/b/c/d.txt
    //   local:/a/b/c/d.txt
    //   - Local absolute path
    //     - /a/b/c/d.txt => local:some_cell_a/b/c/d.txt
    //     - C:/files/a.txt => local:some_win_cell/a.txt
    //     - ~/a.txt => local:some_home/a.txt
    //     - ../a.txt => local:some_cell/path/to/parent/a.txt
    static string NormalizeUri(string uri) {
        if (NormalizedWebUriPattern.IsMatch(uri)) {
            return uri;
        }

        if (NormalizedFileUriPattern.IsMatch(uri)) {
            var firstSlash = uri.IndexOf('/');
            var host = uri[..firstSlash];
            var path = ConsecutiveSlashesPattern.Replace(uri[firstSlash..], "/");
            return $"{host}{path}";
        }

        // Local path, convert to canonical one.
        var fullPath = GetLocalFullPath(uri);
        foreach (var p in FileStorageClient.ServerConfigs) {
            if (fullPath.StartsWith(p.Value.Prefix)) {
                // Directly working on the root prefix is intentionally not normalized to avoid operating directly on the root.
                var canonicalPath = $"local:{p.Key}{fullPath[p.Value.Prefix.Length..]}";
                Logger.Trace($"Converted {fullPath} to {canonicalPath}");
                return canonicalPath;
            }
        }

        throw new FileNotFoundException(
            $"Path '{uri}' (resolved to '{fullPath}') is not under any configured storage server prefix in FileStorageClient.ServerConfigs. Configured prefixes: [{string.Join(", ", FileStorageClient.ServerConfigs.Select(c => $"{c.Key}: {c.Value.Prefix}"))}].");
    }

    static string GetLocalFullPath(string uri) {
        if (!System.IO.Path.IsPathRooted(uri)) {
            var pwd = Environment.GetEnvironmentVariable("PWD");
            if (pwd != null && System.IO.Path.IsPathRooted(pwd)) {
                return System.IO.Path.GetFullPath(System.IO.Path.Combine(pwd, uri)).Replace('\\', '/');
            }
        }

        return System.IO.Path.GetFullPath(uri).Replace('\\', '/');
    }

    static string? GetUri(string id, HashSet<string>? allowedClients,
        FileInformation? info = null) {
        string? candidate = null;
        var bestScore = int.MinValue;
        info ??= FileInfoClient.Get(id);
        if (info != null) {
            foreach (var (location, verifyTime) in info.Locations) {
                var file = new KifaFile(location, fileInfo: info);

                // Ignore clients not allowed.
                if (allowedClients != null && !allowedClients.Contains(file.Client.Type)) {
                    continue;
                }

                if (file.Client is FileStorageClient && file.Exists()) {
                    return location;
                }

                var score = file.Client switch {
                    GoogleDriveStorageClient => 32,
                    WebStorageClient => 24,
                    SwisscomStorageClient => 16,
                    BaiduCloudStorageClient => 8,
                    _ => 0
                } + file.FileFormat switch {
                    KifaFileV2Format => 8,
                    KifaFileV1Format => 4,
                    KifaFileV0Format => 2,
                    RawFileFormat => 1,
                    _ => 0
                } + (verifyTime != null ? 0 : int.MinValue);

                if (score > bestScore) {
                    bestScore = score;
                    candidate = location;
                }
            }
        }

        if (bestScore < 0) {
            Logger.Warn($"No verified candidate is found. Only {candidate} is.");
        }

        return bestScore > int.MinValue ? candidate : null;
    }

    public KifaFile GetFile(string name, FileInformation? fileInfo = null)
        => new($"{Host}{Path.TrimEnd('/')}/{name.TrimStart('/')}", fileInfo: fileInfo);

    public KifaFile GetFilePrefixed(string prefix)
        => new($"{Host}{prefix.TrimEnd('/')}/{Path.TrimStart('/')}");

    public KifaFile GetIgnoredFile(string? type = null)
        => type != null
            ? Parent.GetFile($"{DefaultIgnoredPrefix}{BaseName}.{type}")
            : Parent.GetFile($"{DefaultIgnoredPrefix}{Name}");

    public bool IsIgnoredFile
        => Name.StartsWith(DefaultIgnoredPrefix) && Name.Length > DefaultIgnoredPrefix.Length;

    public KifaFile GetPromotedFile()
        => IsIgnoredFile
            ? Parent.GetFile(Name[DefaultIgnoredPrefix.Length..])
            : throw new InvalidOperationException($"File {this} is not an ignored file and cannot be promoted.");

    public override string ToString() => $"{Host}{Path}";

    public bool Exists(long? expectedLength = null) {
        try {
            var expected = expectedLength ?? FileInfo?.Size;
            return expected != null && FileFormat is RawFileFormat
                ? Client.Exists(Path, expected.Value)
                : Client.Exists(Path);
        } catch (Exception) {
            return false;
        }
    }

    public bool ExistsSomewhere() => ExistsSomewhere(FileInfo ?? FileInfoClient.Get(Id));

    public static bool ExistsSomewhere(FileInformation? info) {
        if (info?.Locations == null || info.Locations.Count == 0) {
            return false;
        }

        foreach (var (location, registeredTime) in info.Locations) {
            if (registeredTime == null) {
                continue;
            }

            try {
                var candidateId = FileInformation.GetId(location);
                using var candidate = new KifaFile(location, id: candidateId,
                    fileInfo: candidateId == info.Id ? info : new FileInformation {
                        Id = candidateId,
                        Size = info.Size
                    });
                if ((candidate.IsCloud || candidate.Path == info.Id) && candidate.Exists()) {
                    return true;
                }
            } catch (Exception ex) {
                Logger.Trace(ex, $"Failed to check existence for location {location}.");
            }
        }

        return false;
    }

    public bool IsFolder() {
        if (IsLocal) {
            try {
                return Directory.Exists(GetLocalPath());
            } catch (Exception) {
                return false;
            }
        }

        return !Exists() && Client.List(Path).Any();
    }

    public Stream OpenRead() {
        var stream = Client.OpenRead(Path);
        try {
            return new VerifiableStream(
                FileFormat.GetDecodeStream(stream, FileInfo?.EncryptionKey), FileInfo);
        } catch {
            stream.Dispose();
            throw;
        }
    }

    public void Write(Stream stream) {
        using var encodeStream = FileFormat.GetEncodeStream(stream, FileInfo);
        Client.Write(Path, encodeStream);
    }

    public void Write(Func<Stream> getStream) {
        if (Exists()) {
            Logger.Debug($"Target file {this} already exists. Skipped.");
            return;
        }

        using var stream = getStream();
        Write(stream);
    }

    public void Write(byte[] data) => Write(new MemoryStream(data));

    public void Write(string text) => Write(new UTF8Encoding(false).GetBytes(text));

    public void Delete() => Client.Delete(Path);

    public void Touch() => Client.Touch(Path);

    public IEnumerable<KifaFile> List(bool recursive = false, bool shouldIgnoreFiles = true,
        string pattern = "*") {
        Logger.Trace($"Listing files from {this}...");
        if (Exists()) {
            Logger.Trace($"{this} is a file itself.");
            return IsMatch(Id, pattern) && (!shouldIgnoreFiles || !IsIgnored(Id))
                ? Enumerable.Repeat(this, 1)
                : [];
        }

        var files = Client.List(Path, recursive).Where(f => IsMatch(f.Id, pattern)).ToList();
        Logger.Trace($"Found {files.Count} files.");
        foreach (var file in files) {
            Logger.Trace($"\t{file}");
        }

        var fileInfos = FileInfoClient.Get(files.Select(f => f.Id).ToList());
        return files.Zip(fileInfos).Select(item => {
            var fileInfo = item.Second ?? item.First;
            if (item.Second != null && item.First != null) {
                fileInfo.Size ??= item.First.Size;
                fileInfo.Md5 ??= item.First.Md5;
            }

            return new KifaFile(Host + item.First.Id, fileInfo: fileInfo);
        }).Where(f => !shouldIgnoreFiles || !f.IsIgnored(Id));
    }

    public bool IsIgnored(string pathPrefix = "") {
        if (Registered) {
            return false;
        }

        pathPrefix = pathPrefix.TrimEnd('/');
        if (Id == pathPrefix) {
            var lastSlash = pathPrefix.LastIndexOf('/');
            pathPrefix = lastSlash >= 0 ? pathPrefix[..lastSlash] : "";
        }

        return IgnoredExtensions.Any(ext => Id.EndsWith($".{ext}")) ||
               (Id.StartsWith(pathPrefix) && IgnoredPrefixes.Any(prefix
                   => Id[pathPrefix.Length..].Split("/")
                       .Any(segment => segment.StartsWith(prefix)))) ||
               IgnoredFiles.IsMatch(Id);
    }

    // KifaFile.FileInfo is filled for items returned.
    public static List<KifaFile> FindExistingFiles(IEnumerable<string> sources,
        bool recursive = true, string pattern = "*", bool shouldIgnoreFiles = true) {
        var allFiles = new HashSet<KifaFile>();
        foreach (var source in GetKifaFiles(sources)) {
            var files = source.List(recursive, pattern: pattern, shouldIgnoreFiles: shouldIgnoreFiles).ToList();
            Logger.Trace($"Found {files.Count} existing files:");
            foreach (var f in files) {
                Logger.Trace($"\t{f}");
            }

            allFiles.UnionWith(files);
        }

        return allFiles.OrderBy(f => f.ToString().GetNaturalSortKey()).ToList();
    }

    // KifaFile.FileInfo is filled for items returned.
    public static List<KifaFile> FindPhantomFiles(IEnumerable<string> sources,
        bool recursive = true) {
        var files = FindPotentialFiles(sources, recursive: recursive);
        return files.Where(f => f.Registered && !f.Exists()).ToList();
    }

    // KifaFile.FileInfo is filled for items returned.
    public static List<KifaFile> FindPotentialFiles(IEnumerable<string> sources,
        bool recursive = true, string pattern = "*") {
        var allFiles = new HashSet<KifaFile>();
        foreach (var source in GetKifaFiles(sources)) {
            var file = source;

            var path = file.Path.TrimEnd('/');
            var host = file.Host;

            var thisFolder = FileInfoClient.ListFolder(path, recursive);
            var matched = new List<string>();
            if (thisFolder.Count == 1 && thisFolder[0] == path) {
                // This is a file.
                if (MatchPattern(file.Name, pattern)) {
                    matched.Add(host + path);
                }
            }

            matched.AddRange(thisFolder
                .Where(f => f.StartsWith($"{path}/") &&
                            MatchPattern(f[(path.Length + 1)..], pattern))
                .Select(f => host + f));

            allFiles.UnionWith(GetKifaFiles(matched));
        }

        return allFiles.OrderBy(f => f.ToString().GetNaturalSortKey()).ToList();
    }

    static bool MatchPattern(string filename, string pattern)
        => new Glob(pattern).IsMatch(filename);

    static IEnumerable<KifaFile> GetKifaFiles(IEnumerable<string> fileNames) {
        var files = fileNames.Select(NormalizeUri).ToList();
        var fileIds = files.Select(f => FileInformation.GetId(f).Checked()).ToList();
        var infos = FileInfoClient.Get(fileIds).Zip(fileIds).Select(item => item.First ??
            new FileInformation {
                Id = FileInformation.GetId(item.Second).Checked()
            }).ToList();
        return files.Zip(infos)
            .Select(source => new KifaFile(source.First, fileInfo: source.Second));
    }

    // KifaFile.FileInfo is filled for items returned.
    public static List<KifaFile> FindAllFiles(IEnumerable<string> sources, bool recursive = true,
        string pattern = "*", bool shouldIgnoreFiles = true) {
        var sourceFiles = sources.ToList();
        var existingFiles = FindExistingFiles(sourceFiles, recursive: recursive, pattern: pattern,
            shouldIgnoreFiles: shouldIgnoreFiles);
        var potentialFiles = FindPotentialFiles(sourceFiles, recursive: recursive, pattern: pattern);
        var allFiles = new HashSet<KifaFile>();
        allFiles.UnionWith(existingFiles);
        allFiles.UnionWith(potentialFiles);
        return allFiles.OrderBy(f => f.ToString().GetNaturalSortKey()).ToList();
    }

    public static KifaFile? FindOne(List<KifaFile> files)
        => files.Find(file => file.Exists() || file.ExistsSomewhere());

    public static KifaActionResult LinkAll(KifaFile source, List<KifaFile> links) {
        var results = new KifaBatchActionResult();
        if (source.ExistsSomewhere()) {
            Logger.Debug("Source is already in system. Link files virtually.");
            var targetLinks = links.Where(link => !link.Equals(source) && link.Id != source.Id)
                .DistinctBy(link => link.Id)
                .ToList();

            if (targetLinks.Count == 0) {
                return KifaActionResult.Skipped("No files to link virtually.");
            }

            foreach (var link in targetLinks) {
                var result = FileInfoClient.Link(source.Id, link.Id);
                results.Add(link.Id, result);
                if (!result.IsAcceptable) {
                    return results;
                }

                if (result.Status == KifaActionStatus.OK) {
                    Logger.Debug($"Linked virtually {link.Id} => {source.Id}.");
                }
            }

            return results;
        }

        Logger.Debug("Source is not in system. Link locally.");
        var localTargetLinks = links.Where(link => !link.Equals(source))
            .DistinctBy(link => link.ToString())
            .ToList();

        if (localTargetLinks.Count == 0) {
            return KifaActionResult.Skipped("No files to link locally.");
        }

        foreach (var link in localTargetLinks) {
            if (link.Exists()) {
                results.Add(link.ToString(),
                    KifaActionResult.Skipped("File already exists locally."));
                continue;
            }

            var result = KifaActionResult.FromAction(() => source.Copy(link), "Linked locally.");
            results.Add(link.ToString(), result);
            if (!result.IsAcceptable) {
                return results;
            }

            Logger.Debug($"Linked locally {link} => {source}.");
        }

        return results;
    }

    static bool IsMatch(string path, string pattern) {
        path = path.Substring(path.LastIndexOf("/", StringComparison.Ordinal) + 1);
        var segments = pattern.Split("*", StringSplitOptions.RemoveEmptyEntries);
        var lastIndex = 0;
        foreach (var segment in segments) {
            lastIndex = path.IndexOf(segment, lastIndex, StringComparison.Ordinal);
            if (lastIndex < 0) {
                return false;
            }

            lastIndex += segment.Length;
        }

        return true;
    }

    public void Copy(KifaFile destination, bool neverLink = false) {
        Logger.Trace($"Copy {this} to {destination}");
        if (!Exists()) {
            throw new ArgumentException($"Source {this} doesn't exist.");
        }

        if (destination.Exists()) {
            throw new ArgumentException($"Destination {destination} already exists.");
        }

        if (Equals(destination)) {
            Logger.Trace("Source is the same as the destination. Skipped copying.");
            return;
        }

        if (UseCache) {
            MirrorFileToLocal();
            LocalMirrorFile.Copy(destination, neverLink);
            return;
        }

        if (IsCompatible(destination)) {
            Client.Copy(Path, destination.Path, neverLink);
        } else {
            Logger.Trace("No way to link, will copy via read/write.");
            using var stream = OpenRead();
            destination.Write(stream);
        }
    }

    // Retrieves/materializes the file to this location using:
    // 1. Local hard linking (if an existing compatible instance is found on the same cell/storage).
    // 2. Local copying (if an instance is found on another local storage/cell).
    // 3. Remote downloading (from cloud storage providers).
    public KifaActionResult GetFile(HashSet<string>? allowedClients = null,
        IEnumerable<string>? ignoreLocations = null, FileInformation? info = null) {
        if (!IsLocal) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Cannot get non-local file {this} directly. Use Retrieve instead."
            };
        }

        try {
            Add();
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message = "Already got!"
            };
        } catch (FileNotFoundException) {
            if (Registered) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Error,
                    Message =
                        "File is unexpectedly missing. Check again or use `filex rm` to remove phantom files."
                };
            }
            // File expected to be not found.
        } catch (FileCorruptedException ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Target exists, but doesn't match: {ex}"
            };
        }

        Unregister();

        info ??= FileInfo ?? FileInfoClient.Get(Id);

        if (info == null || info.Locations.Count == 0) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = "No instance exists."
            };
        }

        // Method 1: Local hard linking.
        foreach (var (location, verifyTime) in info.Locations) {
            if (verifyTime != null) {
                var linkSource = new KifaFile(location, fileInfo: info);
                if (linkSource.IsLocal && linkSource.IsCompatible(this) && linkSource.Exists()) {
                    try {
                        linkSource.Add();
                    } catch (Exception ex) {
                        Logger.Warn(ex, $"Quick check failed for {linkSource}.");
                        continue;
                    }

                    linkSource.Copy(this);
                    var modifiedTimeApplied = ApplyLastModified(info);
                    Register(true);
                    if (modifiedTimeApplied) {
                        RegisterFileIdInfo();
                    }
                    return new KifaActionResult {
                        Status = KifaActionStatus.OK,
                        Message = $"Successfully got file through hard linking to {linkSource}."
                    };
                }
            }
        }

        if (allowedClients != null && allowedClients.Count == 0) {
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message = "Not getting file, which requires copying/downloading."
            };
        }

        if (ignoreLocations != null) {
            var foundInstanceInIgnoredLocations = info.Locations.FirstOrDefault(l
                => l.Value != null && ignoreLocations.Any(u => l.Key.StartsWith(u))).Key;

            if (foundInstanceInIgnoredLocations != null) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Skipped,
                    Message = $"File already exists in {foundInstanceInIgnoredLocations}."
                };
            }
        }

        // Method 2 & 3: Local copying or remote downloading.
        // GetUri preferentially selects local FileStorageClient instances before cloud storage.
        var sourceUri = GetUri(Id, allowedClients, info);
        if (sourceUri == null) {
            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message = "No matching allowed source found to get the file."
            };
        }

        using var source = new KifaFile(sourceUri, fileInfo: info);
        source.Add();

        source.Copy(this);
        ApplyLastModified(info);

        try {
            Logger.Debug($"Verify destination {this}...");
            Add();
            source.Register(true);
            return new KifaActionResult {
                Status = KifaActionStatus.OK,
                Message = $"Successfully got file from {source}!"
            };
        } catch (IOException ex) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to get destination: {ex}"
            };
        }
    }

    public KifaActionResult Retrieve(bool noRegister = false,
        Func<string, bool, bool>? confirmPrompt = null) {
        if (IsLocal) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Cannot retrieve local file {this}. Use GetFile instead."
            };
        }

        if (!noRegister) {
            if (Registered) {
                return LocalMirrorFile.GetFile(info: FileInfo);
            }

            if (CheckedByFileId() || CheckedByQuickInfo(confirmPrompt)) {
                Register(true);
                RegisterFileIdInfo();
                return LocalMirrorFile.GetFile(info: FileInfo);
            }
        } else {
            PopulateQuickInfo();
        }

        var localFile = LocalMirrorFile;
        if (localFile.Client.Exists(localFile.Path)) {
            FileInfo ??= new FileInformation {
                Id = Id
            };
            FileInfo.Size ??= FileFormat is RawFileFormat ? Client.Length(Path) : Length;
            if (!localFile.Exists(FileInfo.Size)) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Error,
                    Message = "Target exists, but doesn't match size."
                };
            }

            KifaActionResult? addResult = null;
            if (!noRegister) {
                try {
                    addResult = localFile.Add(confirmPrompt: confirmPrompt);
                    Register(true);
                } catch (FileCorruptedException ex) {
                    return new KifaActionResult {
                        Status = KifaActionStatus.Error,
                        Message = $"Target exists, but doesn't match: {ex}"
                    };
                }
            }

            if (addResult?.Status == KifaActionStatus.Warning) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Warning,
                    Message = $"Already got! ({addResult.Message})"
                };
            }

            return new KifaActionResult {
                Status = KifaActionStatus.Skipped,
                Message = "Already got!"
            };
        }

        Copy(localFile);
        localFile.ApplyLastModified(FileInfo);

        try {
            Logger.Debug($"Verify destination {localFile}...");
            KifaActionResult? addResult = null;
            if (noRegister) {
                if (!localFile.Exists()) {
                    return new KifaActionResult {
                        Status = KifaActionStatus.Error,
                        Message = $"Failed to verify downloaded file {localFile}."
                    };
                }
            } else {
                addResult = localFile.Add(confirmPrompt: confirmPrompt);
                Register(true);
            }

            if (addResult?.Status == KifaActionStatus.Warning) {
                return new KifaActionResult {
                    Status = KifaActionStatus.Warning,
                    Message = $"Successfully got file from {this}! ({addResult.Message})"
                };
            }

            return new KifaActionResult {
                Status = KifaActionStatus.OK,
                Message = $"Successfully got file from {this}!"
            };
        } catch (Exception ex) when (ex is IOException or FileCorruptedException) {
            return new KifaActionResult {
                Status = KifaActionStatus.Error,
                Message = $"Failed to get destination: {ex}"
            };
        }
    }

    public void Move(KifaFile destination) {
        Logger.Debug($"Move {this} to {destination}");

        if (!Exists()) {
            throw new ArgumentException($"Source {this} doesn't exist.");
        }

        if (destination.Exists()) {
            throw new ArgumentException($"Destination {destination} already exists.");
        }

        if (Equals(destination)) {
            Logger.Trace("Source is the same as the destination. Skipped moving.");
            return;
        }

        if (UseCache) {
            MirrorFileToLocal();
            LocalMirrorFile.Move(destination);
            return;
        }

        if (IsCompatible(destination)) {
            Client.Move(Path, destination.Path);
        } else {
            Copy(destination);
            Delete();
        }
    }

    KifaActionResult? MirrorFileToLocal(Func<string, bool, bool>? confirmPrompt = null) {
        if (!LocalMirrorFile.Registered || !LocalMirrorFile.Exists()) {
            Logger.Debug($"Mirror {this} to {LocalMirrorFile}...");
            using var stream = OpenRead();
            LocalMirrorFile.Write(stream);
            return LocalMirrorFile.Add(confirmPrompt: confirmPrompt);
        }

        return null;
    }

    public void RemoveLocalMirrorFile() {
        if (UseCache && LocalMirrorFile.Exists()) {
            LocalMirrorFile.Delete();
            LocalMirrorFile.Unregister();
            Logger.Debug($"Removed mirror file {LocalMirrorFile}...");
        }
    }

    public FileInformation CalculateInfo(FileProperties properties) {
        var info = FileInfo?.Clone() ?? new FileInformation {
            Id = Id
        };

        info.RemoveProperties(
            (FileProperties.AllVerifiable & properties) | FileProperties.Locations);

        if ((properties & ~FileProperties.Size) == FileProperties.None) {
            info.Size = Length;
            return info;
        }

        using var stream = OpenRead();
        info.AddProperties(stream, properties);

        return info;
    }

    // Register the file with optional check.
    // - shouldCheckKnown == true: full checkup.
    // - shouldCheckKnown == false: skip check for known file.
    // - shouldCheckKnown == null (default): quick check for known instance.
    public KifaActionResult Add(bool? shouldCheckKnown = null, long? expectedSize = null,
        Func<string, bool, bool>? confirmPrompt = null) {
        if (expectedSize != null) {
            FileInfo ??= new FileInformation {
                Id = Id,
                Size = expectedSize
            };
            FileInfo.Size ??= expectedSize;
        }

        if (shouldCheckKnown != false && !Exists(expectedSize)) {
            try {
                var length = Client.Length(Path);
                FileInfo ??= new FileInformation {
                    Id = Id
                };
                FileInfo.Size = length;
            } catch (FileNotFoundException) {
                throw new FileNotFoundException(ToString());
            }
        }

        var file = this;
        Logger.Debug($"Checking file {file}...");

        if ((FileInfo == null || FileInfo.Sha256 == null) &&
            (shouldCheckKnown != false || FileInfo?.Sha256 == null)) {
            PopulateQuickInfo();
        }

        var existingInfo = FileInfo ?? new FileInformation {
            Id = Id
        };

        Logger.Trace($"Original info:\n{existingInfo}");

        KifaActionResult? mirrorResult = null;
        if (UseCache) {
            try {
                mirrorResult = LocalMirrorFile.Add(confirmPrompt: confirmPrompt);
                file = LocalMirrorFile;
                Logger.Debug($"Local file {file} is found. Use local file instead of {this}.");
            } catch (FileNotFoundException ex) {
                Logger.Trace(ex,
                    $"File {LocalMirrorFile} is not found. This is expected if not mirrored to local.");
            }
        }

        if (shouldCheckKnown != true &&
            (existingInfo.GetProperties() & FileProperties.All) == FileProperties.All &&
            file.Registered) {
            if (shouldCheckKnown == false) {
                Logger.Debug($"Quick check skipped for {file}.");
                return KifaActionResult.Success();
            }

            Logger.Debug($"Quick check for {file}.");
            var quickInfo = file.CalculateInfo(FileProperties.Size);
            var compareResults =
                quickInfo.CompareProperties(existingInfo, FileProperties.AllVerifiable);
            if (compareResults != FileProperties.None) {
                throw new FileCorruptedException(
                    $"Quick result differs from old result: {compareResults}\n" + "Expected:\n" +
                    existingInfo.RemoveProperties(FileProperties.All ^ compareResults) +
                    "\nActual:\n" +
                    quickInfo.RemoveProperties(FileProperties.All ^ compareResults));
            }

            existingInfo.AddProperties(quickInfo);
            Logger.Debug($"Quick check passed for {file}.");
            Logger.Trace($"With quickInfo:\n{existingInfo}");
            return KifaActionResult.Success();
        }

        if (shouldCheckKnown != true && file.CheckedByFileId()) {
            Logger.Debug($"Skipping check for {file} as it's already checked by file_id.");
            Register(true);
            return KifaActionResult.Success();
        }

        if (shouldCheckKnown != true && file.CheckedByQuickInfo(confirmPrompt)) {
            Logger.Debug(
                $"Skipping check for {file} as it's confirmed and linked by quick info.");
            Register(true);
            RegisterFileIdInfo();
            return KifaActionResult.Success();
        }

        if (UseCache) {
            mirrorResult = MirrorFileToLocal(confirmPrompt) ?? mirrorResult;
            file = LocalMirrorFile;
            Logger.Debug($"Since file is mirrored to {file}, use that instead now.");
        }

        Logger.Debug($"Full check is requested for {file}.");

        // A new encryption key will be added if not already there.
        var info = file.CalculateInfo(FileProperties.AllVerifiable | FileProperties.EncryptionKey);

        var warningMessage = mirrorResult?.Status == KifaActionStatus.Warning
            ? mirrorResult.Message
            : null;
        var compareResultWithOld =
            info.CompareProperties(existingInfo, FileProperties.AllVerifiable);
        if (existingInfo.Sha256 == null && compareResultWithOld.HasFlag(FileProperties.Md5)) {
            var actualMd5Info = FileInfoClient.GetByMd5(info.Md5) ??
                                FileInfoClient.GetBySha256(info.Sha256);
            var systemMatchText = actualMd5Info != null
                ? $"Actual MD5 is found in system as {(actualMd5Info.RealId != null && actualMd5Info.RealId != actualMd5Info.Id ? $"{actualMd5Info.Id} ({actualMd5Info.RealId})" : actualMd5Info.Id)}"
                : "Actual MD5 is not found in system";

            var mismatchMessage =
                $"New result MD5 ({info.Md5}) differs from quick info MD5 ({existingInfo.Md5}) for {file}. {systemMatchText}.";
            Logger.Warn(mismatchMessage);

            if (confirmPrompt != null &&
                !confirmPrompt.Invoke($"{mismatchMessage} Continue registering with actual MD5?",
                    true)) {
                Logger.Debug(
                    $"User declined registering {file} after quick info MD5 mismatch ({existingInfo.Md5} vs {info.Md5}).");
                throw new FileCorruptedException(mismatchMessage);
            }

            warningMessage = mismatchMessage;
            existingInfo.Md5 = info.Md5;
            compareResultWithOld &= ~FileProperties.Md5;
        }

        if (compareResultWithOld != FileProperties.None) {
            throw new FileCorruptedException(
                $"New result differs from old result: {compareResultWithOld}\n" + "Expected:\n" +
                existingInfo.RemoveProperties(FileProperties.All ^ compareResultWithOld) +
                "\nActual:\n" + info.RemoveProperties(FileProperties.All ^ compareResultWithOld));
        }

        // info.Sha256 is for sure available now.
        var sha256Info = FileInfoClient.GetBySha256(info.Sha256);

        if (sha256Info != null) {
            if (sha256Info.Sha256 == info.Sha256) {
                if (sha256Info.RealId != info.RealId) {
                    Logger.LogResult(FileInfoClient.Link(sha256Info.Id, info.Id),
                        $"linking file from {sha256Info.Id} to {info.Id} due to common SHA256 value",
                        defaultLevel: LogLevel.Debug, throwIfError: true);
                } else {
                    Logger.Trace($"File {info.Id} already linked to {sha256Info.Id}");
                }
            } else {
                throw new FileCorruptedException(
                    $"UNEXPECTED: The file found by SHA256 doesn't match the file SHA256: {sha256Info.Sha256} vs {info.Sha256}");
            }
        } else {
            Logger.Trace($"No file with SHA256 {info.Sha256} is found.");
        }

        var compareResult = info.CompareProperties(sha256Info, FileProperties.AllVerifiable);
        if (compareResult != FileProperties.None) {
            throw new FileCorruptedException(
                $"New result differs from sha256 result: {compareResult}\n" + "Expected:\n" +
                sha256Info.RemoveProperties(FileProperties.All ^ compareResult) + "\nActual:\n" +
                info.RemoveProperties(FileProperties.All ^ compareResult));
        }

        // Respects the original encryption key.
        info.EncryptionKey = sha256Info?.EncryptionKey ?? info.EncryptionKey;

        // Even though `Locations` is removed, it's still OK as it's `Update()`.
        FileInfoClient.Update(info);
        Register(true);
        RegisterFileIdInfo();
        return warningMessage != null
            ? KifaActionResult.Warning(warningMessage)
            : KifaActionResult.Success();
    }

    public KifaActionResult RecordLastModified(Func<string, bool, bool>? confirmPrompt = null) {
        if (FileInfo?.Sha256 == null) {
            return KifaActionResult.Error(
                $"Cannot record LastModified for unregistered file {this}.");
        }

        var localLastModified = Client.GetLastModified(Path);
        if (localLastModified == null || FileInfo.LastModified == localLastModified) {
            return KifaActionResult.Success();
        }

        if (FileInfo.LastModified != null) {
            var message =
                $"LastModified ({localLastModified:O}) differs from existing LastModified ({FileInfo.LastModified:O}) for {this}.";
            Logger.Warn(message);
            if (confirmPrompt == null ||
                !confirmPrompt.Invoke($"{message} Overwrite existing LastModified?", false)) {
                return KifaActionResult.Warning(message);
            }
        }

        FileInfoClient.Update(new FileInformation {
            Id = Id,
            LastModified = localLastModified
        });
        FileInfo.LastModified = localLastModified;
        return KifaActionResult.Success();
    }

    bool ApplyLastModified(FileInformation? info) {
        if (info?.LastModified == null || !IsLocal) {
            return false;
        }

        var targetTime = info.LastModified.Value;
        if (Client.GetLastModified(Path) == targetTime) {
            return false;
        }

        Client.SetLastModified(Path, targetTime);
        // Invalidate cached FileIdInfo so subsequent registration captures the restored timestamp.
        idInfo = null;
        return true;
    }

    bool CheckedByFileId() {
        if (FileId == null || IdInfo == null) {
            return false;
        }

        var existingIdInfo = FileIdInfo.Client.Get(FileId);
        if (existingIdInfo?.Sha256 == null) {
            Logger.Trace($"File of file_id {FileId} is not found.");
            return false;
        }

        if (IdInfo.Size != existingIdInfo.Size ||
            IdInfo.LastModified != existingIdInfo.LastModified) {
            Logger.Warn($"File of file_id {FileId} is found, but some info differs: " +
                        $"{existingIdInfo.Size} vs {IdInfo.Size}; {existingIdInfo.LastModified.ToJson()} vs {IdInfo.LastModified.ToJson()}");
            return false;
        }

        if (FileInfo?.Sha256 == null) {
            var sha256Info = FileInfoClient.GetBySha256(existingIdInfo.Sha256);

            // FileInfo is unknown. Just link it.
            if (sha256Info != null) {
                Logger.LogResult(FileInfoClient.Link(sha256Info.Id, Id),
                    "linking file as checked by file_id", throwIfError: true,
                    defaultLevel: LogLevel.Debug);
                FileInfo = FileInfoClient.Get(Id);

                return true;
            }

            Logger.Warn($"File of SHA256 {existingIdInfo.Sha256} should exist.");
            return false;
        }

        // FileInfo.Sha256 should present as this should be a known file.
        if (existingIdInfo.Sha256 != FileInfo?.Sha256) {
            Logger.Warn(
                $"SHA256 found by file_id {FileId} differs: {existingIdInfo.Sha256} vs {FileInfo?.Sha256}");
            return false;
        }

        Logger.Debug(
            $"File of file_id {FileId} is already checked with SHA256 of {existingIdInfo.Sha256}.");
        return true;
    }

    FileInformation? PopulateQuickInfo() {
        if (FileFormat is not RawFileFormat) {
            return null;
        }

        if (FileInfo?.Sha256 != null) {
            return FileInfo;
        }

        var quickInfo = FileInfo?.Size != null &&
                        (FileInfo.GetProperties() & FileProperties.AllHashes) != FileProperties.None
            ? FileInfo
            : Client.GetQuickInfo(Path);
        if (quickInfo != null && !ReferenceEquals(quickInfo, FileInfo)) {
            FileInfo ??= new FileInformation {
                Id = Id
            };
            if (FileInfo.CompareProperties(quickInfo, FileProperties.AllVerifiable) ==
                FileProperties.None) {
                FileInfo.AddProperties(quickInfo);
            }
        }

        return quickInfo ?? FileInfo;
    }

    bool CheckedByQuickInfo(Func<string, bool, bool>? confirmPrompt = null) {
        if (FileFormat is not RawFileFormat) {
            return false;
        }

        if (FileInfo?.Sha256 != null) {
            return false;
        }

        var quickInfo = PopulateQuickInfo();
        if (quickInfo?.Md5 == null || quickInfo.Size == null) {
            return false;
        }

        var md5Info = FileInfoClient.GetByMd5(quickInfo.Md5);
        if (md5Info == null) {
            Logger.Trace($"No file with MD5 {quickInfo.Md5} is found.");
            return false;
        }

        if (md5Info.Size == null) {
            Logger.Warn($"File found by MD5 {quickInfo.Md5} has no size information.");
            return false;
        }

        if (quickInfo.CompareProperties(md5Info, FileProperties.AllVerifiable) !=
            FileProperties.None) {
            Logger.Warn(
                $"File found by MD5 {quickInfo.Md5} differs in quick info properties: expected {md5Info}, got {quickInfo}.");
            return false;
        }

        if (FileInfo != null &&
            FileInfo.CompareProperties(md5Info, FileProperties.AllVerifiable) != FileProperties.None) {
            Logger.Warn(
                $"Existing file info differs from file found by MD5 {quickInfo.Md5}: expected {md5Info}, got {FileInfo}.");
            return false;
        }

        if (confirmPrompt == null) {
            Logger.Debug($"Confirm prompt is not available to confirm linking {this} by MD5 and size.");
            return false;
        }

        var targetDisplay = md5Info.RealId != null && md5Info.RealId != md5Info.Id
            ? $"{md5Info.Id} ({md5Info.RealId})"
            : md5Info.Id;

        if (!confirmPrompt.Invoke(
                $"Confirm linking {this} to {targetDisplay} based on MD5 {quickInfo.Md5} and size {quickInfo.Size}?",
                true)) {
            Logger.Debug(
                $"User declined linking {this} to {targetDisplay} based on MD5 {quickInfo.Md5} and size {quickInfo.Size}.");
            return false;
        }

        if (md5Info.RealId != (FileInfo?.RealId ?? Id)) {
            Logger.LogResult(FileInfoClient.Link(md5Info.Id, Id),
                $"linking file from {targetDisplay} to {Id} due to common MD5 value and size",
                defaultLevel: LogLevel.Debug, throwIfError: true);
        } else {
            Logger.Trace($"File {Id} already linked to {targetDisplay}");
        }

        FileInfo = FileInfoClient.Get(Id);
        return true;
    }

    void RegisterFileIdInfo() {
        if (IdInfo != null) {
            IdInfo.Sha256 = FileInfo.Checked().Sha256;
            if (IdInfo.Sha256 == null) {
                throw new FileCorruptedException(
                    "UNEXPECTED: SHA256 field was not found when registering file_id.");
            }

            Logger.LogResult(FileIdInfo.Client.Set(IdInfo),
                $"registering {IdInfo.Id} to {IdInfo.Sha256}", defaultLevel: LogLevel.Debug,
                throwIfError: true);
        }
    }

    public void Register(bool verified = false) {
        FileInfoClient.AddLocation(Id, ToString(), verified);
        FileInfo = FileInfoClient.Get(Id);
    }

    public void Unregister() {
        FileInfoClient.RemoveLocation(Id, ToString());
        FileInfo = FileInfoClient.Get(Id);
    }

    public bool IsCompatible(KifaFile other)
        => Host == other.Host && FileFormat == other.FileFormat;

    public bool IsLinked(KifaFile other)
        => Exists() && other.Exists() && IsCompatible(other) &&
           (Equals(other) || (IdInfo?.Id != null && IdInfo.Id == other.IdInfo?.Id));

    public override int GetHashCode() => ToString()?.GetHashCode() ?? 0;

    public bool Equals(KifaFile? other) {
        if (ReferenceEquals(null, other)) {
            return false;
        }

        if (ReferenceEquals(this, other)) {
            return true;
        }

        return string.Equals(ToString(), other.ToString());
    }

    public int CompareTo(KifaFile other) {
        if (ReferenceEquals(this, other)) {
            return 0;
        }

        if (ReferenceEquals(null, other)) {
            return 1;
        }

        return string.Compare(ToString(), other.ToString(), StringComparison.Ordinal);
    }

    public override bool Equals(object obj) {
        if (ReferenceEquals(null, obj)) {
            return false;
        }

        if (ReferenceEquals(this, obj)) {
            return true;
        }

        return obj.GetType() == GetType() && Equals((KifaFile) obj);
    }

    public ulong? GetRefCount() => Client.GetFileRefCount(Path);

    public string ReadAsString() {
        using var streamReader = new StreamReader(OpenRead());
        return streamReader.ReadToEnd();
    }

    public byte[] ReadAsBytes() {
        using var stream = OpenRead();
        return stream.ToByteArray();
    }

    static StorageClient GetClient(string spec) {
        var specs = spec.Split(':');

        switch (specs[0]) {
            case "baidu":
                return BaiduCloudStorageClient.Create(specs[1]);
            case "google":
                return GoogleDriveStorageClient.Create(specs[1]);
            case "mega":
                return new MegaNzStorageClient {
                    AccountId = specs[1]
                };
            case "swiss":
                return SwisscomStorageClient.Create(specs[1]);
            case "tele":
                return TelegramStorageClient.Create(specs[1]);
            case "http":
            case "https":
                return new WebStorageClient {
                    Protocol = specs[0]
                };
            case "local":
                return new FileStorageClient(specs[1]);
        }

        throw new Exception($"Failed to create client for {spec}");
    }

    public string GetLocalPath()
        => Client is FileStorageClient fileClient
            ? fileClient.GetLocalPath(Path)
            : throw new FileNotFoundException(
                "Should not try to get a local path with a non FileStorageClient.");

    public KifaFile GetTruncatedFile() => new($"{Host}{PathWithoutSuffix}.truncated.{Extension}");

    public KifaFile GetSubtitleFile(string? suffix = null)
        => new($"{SubtitlesHost}{PathWithoutSuffix}.{suffix ?? "*"}");

    public IEnumerable<KifaFile> GetSubtitleFiles(string pattern = "*")
        => GetSubtitleFile().Parent.List(shouldIgnoreFiles: false, pattern: $"{BaseName}.{pattern}");

    public KifaFile GetNfoFile() => new($"{NfosHost}{PathWithoutSuffix}.nfo");

    public void EnsureLocalParent() => FileStorageClient.EnsureParent(GetLocalPath());

    public void Dispose() {
        Client.Dispose();
    }

    public bool IsSameLocalFile(KifaFile source) {
        return FileId != null && FileId == source.FileId;
    }

    static string SlashToEmpty(string path) => path == "/" ? "" : path;
}

public static class FileInformationExtensions {
    public static bool ExistsSomewhere(this FileInformation? info) => KifaFile.ExistsSomewhere(info);
}
