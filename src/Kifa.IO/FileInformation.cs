using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HashLib;
using Kifa.Service;
using Newtonsoft.Json;
using NLog;

namespace Kifa.IO;

public class FileInformation : DataModel, WithModelId<FileInformation> {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static string ModelId => "files";
    public static bool HasHierarchicalIds => true;

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    const int SliceLength = 256 << 10;

    public const int BlockSize = 32 << 20;
    static readonly Regex linkIdPattern = new(@"^(http|https|ftp)://([^:#?]*)([#?].*)?$");
    static readonly Regex fileIdPattern = new(@"^[^/]*(/.*?)(\.v\d)?$");

    static readonly Dictionary<FileProperties, PropertyInfo> normalProperties = new();
    static readonly Dictionary<FileProperties, PropertyInfo> collectionProperties = new();

    static FileInformation() {
        foreach (var prop in typeof(FileInformation).GetProperties(BindingFlags.Instance |
                     BindingFlags.Public)) {
            if (Enum.TryParse(typeof(FileProperties), prop.Name, out var propKey)) {
                if (prop.PropertyType.IsAssignableFrom(typeof(List<string>)) ||
                    prop.PropertyType.IsAssignableFrom(typeof(Dictionary<string, DateTime?>))) {
                    collectionProperties[(FileProperties) propKey!] = prop;
                    continue;
                }

                normalProperties[(FileProperties) propKey!] = prop;
            }
        }
    }

    public static FileInformationServiceClient Client { get; set; } =
        new FileInformationRestServiceClient();

    public long? Size { get; set; }

    public string? Md5 { get; set; }

    public string? Sha1 { get; set; }

    public string? Sha256 { get; set; }

    public string? Crc32 { get; set; }

    public string? Adler32 { get; set; }

    public string? SliceMd5 { get; set; }

    public List<string> BlockMd5 { get; set; } = new();

    public List<string> BlockSha1 { get; set; } = new();

    public List<string> BlockSha256 { get; set; } = new();

    public string? EncryptionKey { get; set; }

    public DateTime? LastModified { get; set; }

    public SortedDictionary<string, DateTime?> Locations { get; set; } = new();

    public static string GetSha256VirtualId(string sha256)
        => $"{VirtualLinkPrefix}sha256/{sha256[..2]}/{sha256[2..4]}/{sha256}";

    public static string GetMd5VirtualId(string md5)
        => $"{VirtualLinkPrefix}md5/{md5[..2]}/{md5[2..4]}/{md5}";

    public override SortedSet<string> GetVirtualLinks() {
        var items = new SortedSet<string>();
        if (Sha256 != null) {
            items.Add(GetSha256VirtualId(Sha256));
        }

        if (Md5 != null) {
            items.Add(GetMd5VirtualId(Md5));
        }

        return items;
    }

    [JsonIgnore]
    public bool Exists => Size > 0;

    public static string? GetId(string location) {
        var linkMatch = linkIdPattern.Match(location);
        if (linkMatch.Success) {
            return $"/Web/{linkMatch.Groups[1].Value}.{linkMatch.Groups[2].Value}";
        }

        var fileMatch = fileIdPattern.Match(location);
        if (!fileMatch.Success) {
            Logger.Warn($"Could not find id of {location}");
            return null;
        }

        var rawId = fileMatch.Groups[1].Value;
        if (rawId.StartsWith(VirtualLinkPrefix)) {
            var subPath = rawId[VirtualLinkPrefix.Length..];
            if (subPath.Length == 64 && !subPath.Contains('/')) {
                return GetSha256VirtualId(subPath);
            }

            if (subPath.Length == 32 && !subPath.Contains('/')) {
                return GetMd5VirtualId(subPath);
            }
        }

        return rawId;
    }

    public void AddProperties(FileInformation other) {
        foreach (var property in other.ValidProperties) {
            property.Value.SetValue(this, property.Value.GetValue(other));
        }
    }

    public FileInformation AddProperties(Stream? stream, FileProperties requiredProperties) {
        // Only calculate and populate nonexistent fields.
        requiredProperties -= requiredProperties & GetProperties();

        if (requiredProperties == FileProperties.None) {
            return this;
        }

        var checkedStream = stream.Checked();
        if (Size == null &&
            (requiredProperties & (FileProperties.Size | FileProperties.AllBlockHashes |
                                   FileProperties.AllHashes)) != FileProperties.None) {
            Size = checkedStream.Length;
        }

        var readLength = 0;
        var buffer = new byte[BlockSize];

        if (checkedStream.CanSeek) {
            checkedStream.Seek(0, SeekOrigin.Begin);
        }

        if ((requiredProperties & FileProperties.AllHashes) != FileProperties.None) {
            var transformers = new List<Action<byte[], int>>();
            using var md5Hasher =
                requiredProperties.HasFlag(FileProperties.Md5) ? MD5.Create() : null;
            // Use null for outputBuffer to avoid mutating the shared buffer during concurrent hashing in Parallel.ForEach.
            if (md5Hasher != null) {
                transformers.Add((buffer, readLength)
                    => md5Hasher.TransformBlock(buffer, 0, readLength, null, 0));
            }

            using var sha1Hasher =
                requiredProperties.HasFlag(FileProperties.Sha1) ? SHA1.Create() : null;
            if (sha1Hasher != null) {
                transformers.Add((buffer, readLength)
                    => sha1Hasher.TransformBlock(buffer, 0, readLength, null, 0));
            }

            using var sha256Hasher =
                requiredProperties.HasFlag(FileProperties.Sha256) ? SHA256.Create() : null;
            if (sha256Hasher != null) {
                transformers.Add((buffer, readLength)
                    => sha256Hasher.TransformBlock(buffer, 0, readLength, null, 0));
            }

            using var blockMd5Hasher =
                requiredProperties.HasFlag(FileProperties.BlockMd5) ? MD5.Create() : null;
            if (blockMd5Hasher != null) {
                transformers.Add((buffer, readLength)
                    => BlockMd5.Add(blockMd5Hasher.ComputeHash(buffer, 0, readLength)
                        .ToHexString()));
            }

            using var blockSha1Hasher =
                requiredProperties.HasFlag(FileProperties.BlockSha1) ? SHA1.Create() : null;
            if (blockSha1Hasher != null) {
                transformers.Add((buffer, readLength)
                    => BlockSha1.Add(blockSha1Hasher.ComputeHash(buffer, 0, readLength)
                        .ToHexString()));
            }

            using var blockSha256Hasher =
                requiredProperties.HasFlag(FileProperties.BlockSha256) ? SHA256.Create() : null;
            if (blockSha256Hasher != null) {
                transformers.Add((buffer, readLength)
                    => BlockSha256.Add(blockSha256Hasher.ComputeHash(buffer, 0, readLength)
                        .ToHexString()));
            }

            IHash? crc32Hasher = null;
            if (requiredProperties.HasFlag(FileProperties.Crc32)) {
                crc32Hasher = HashFactory.Checksum.CreateCRC32_IEEE();
                crc32Hasher.Initialize();
                transformers.Add((buffer, readLength)
                    => crc32Hasher.TransformBytes(buffer, 0, readLength));
            }

            IHash? adler32Hasher = null;
            if (requiredProperties.HasFlag(FileProperties.Adler32)) {
                adler32Hasher = HashFactory.Checksum.CreateAdler32();
                adler32Hasher.Initialize();
                transformers.Add((buffer, readLength)
                    => adler32Hasher.TransformBytes(buffer, 0, readLength));
            }

            var isFirstBlock = true;
            if (requiredProperties.HasFlag(FileProperties.SliceMd5)) {
                transformers.Add((buf, len) => {
                    if (isFirstBlock) {
                        using var sliceMd5 = MD5.Create();
                        SliceMd5 = sliceMd5.ComputeHash(buf, 0, Math.Min(len, SliceLength))
                            .ToHexString();
                    }
                });
            }

            var threadCount = transformers.Count;
            int read;
            while ((read = checkedStream.Read(buffer, readLength, BlockSize - readLength)) > 0) {
                readLength += read;
                if (readLength == BlockSize) {
                    Parallel.ForEach(transformers, new ParallelOptions {
                        MaxDegreeOfParallelism = threadCount
                    }, transformer => transformer(buffer, readLength));
                    isFirstBlock = false;
                    readLength = 0;
                }
            }

            if (readLength > 0) {
                Parallel.ForEach(transformers, new ParallelOptions {
                    MaxDegreeOfParallelism = threadCount
                }, transformer => transformer(buffer, readLength));
            }

            if (md5Hasher != null) {
                md5Hasher.TransformFinalBlock(buffer, 0, 0);
                Md5 ??= md5Hasher.Hash?.ToHexString();
            }

            if (sha1Hasher != null) {
                sha1Hasher.TransformFinalBlock(buffer, 0, 0);
                Sha1 ??= sha1Hasher.Hash?.ToHexString();
            }

            if (sha256Hasher != null) {
                sha256Hasher.TransformFinalBlock(buffer, 0, 0);
                Sha256 ??= sha256Hasher.Hash?.ToHexString();
            }

            Crc32 ??= crc32Hasher?.TransformFinal().GetBytes().Reverse().ToArray().ToHexString();
            Adler32 ??= adler32Hasher?.TransformFinal().GetBytes().Reverse().ToArray()
                .ToHexString();
        } else if (requiredProperties.HasFlag(FileProperties.SliceMd5)) {
            readLength = 0;
            while (readLength < SliceLength) {
                var read = checkedStream.Read(buffer, readLength, SliceLength - readLength);
                if (read == 0) {
                    break;
                }

                readLength += read;
            }

            using var sliceMd5 = MD5.Create();
            SliceMd5 = sliceMd5.ComputeHash(buffer, 0, readLength).ToHexString();
        }

        if (requiredProperties.HasFlag(FileProperties.EncryptionKey)) {
            EncryptionKey = GenerateEncryptionKey();
        }

        return this;
    }

    public FileInformation RemoveProperties(FileProperties removedProperties) {
        foreach (var p in normalProperties) {
            if (removedProperties.HasFlag(p.Key)) {
                p.Value.SetValue(this, null);
            }
        }

        foreach (var p in collectionProperties) {
            if (removedProperties.HasFlag(p.Key)) {
                p.Value.SetValue(this, Activator.CreateInstance(p.Value.PropertyType));
            }
        }

        return this;
    }

    IEnumerable<KeyValuePair<FileProperties, PropertyInfo>> ValidProperties
        => normalProperties.Where(x => {
            try {
                return x.Value.GetValue(this) != null;
            } catch (TargetInvocationException ex) {
                if (ex.InnerException is NullReferenceException) {
                    return false;
                }

                throw;
            }
        }).Concat(collectionProperties.Where(x => {
            try {
                return (x.Value.GetValue(this) as ICollection) is {
                    Count: > 0
                };
            } catch (TargetInvocationException ex) {
                if (ex.InnerException is NullReferenceException) {
                    return false;
                }

                throw;
            }
        }));

    public FileProperties GetProperties()
        => ValidProperties.Select(x => x.Key)
            .Aggregate(FileProperties.None, (result, x) => result | x);

    // Compares this object's properties with the other object.
    // Returns a combined flag representing differing fields. If a property does not exist in other, it is not considered a difference.
    public FileProperties CompareProperties(FileInformation? other,
        FileProperties propertiesToCompare) {
        var result = FileProperties.None;
        if (other == null) {
            return result;
        }

        foreach (var p in ValidProperties) {
            if (propertiesToCompare.HasFlag(p.Key)) {
                if (p.Value.GetValue(other) != null) {
                    if (p.Value.PropertyType.IsAssignableFrom(typeof(List<string>))) {
                        var olist = p.Value.GetValue(other) as List<string>;
                        if (olist.Count > 0) {
                            var tlist = p.Value.GetValue(this) as List<string>;
                            if (!tlist.SequenceEqual(olist)) {
                                result |= p.Key;
                            }
                        }
                    } else if (!Equals(p.Value.GetValue(other), p.Value.GetValue(this))) {
                        result |= p.Key;
                    }
                }
            }
        }

        return result;
    }

    public static FileInformation GetInformation(Stream stream, FileProperties requiredProperties)
        => new FileInformation {
            Id = ""
        }.AddProperties(stream, requiredProperties);

    public static FileInformation GetInformation(string path, FileProperties requiredProperties)
        => GetInformation(File.OpenRead(path), requiredProperties);

    public static FileInformation GetInformation(string basePath, string path,
        FileProperties requiredProperties)
        => GetInformation(File.OpenRead($"{basePath}/{path}"), requiredProperties);

    static string GenerateEncryptionKey() {
        using var aes = Aes.Create();
        aes.KeySize = 256;
        return aes.Key.ToHexString();
    }
}

public interface FileInformationServiceClient : KifaServiceClient<FileInformation> {
    List<FolderInfo> GetFolder(string folder, List<string> targets);

    // Returns the files in the folder or the folder if it's actually a file or empty if it doesn't
    // exist.
    List<string> ListFolder(string folder, bool recursive = false);
    KifaActionResult AddLocation(string id, string location, bool verified = false);
    KifaActionResult RemoveLocation(string id, string location);

    public FileInformation? GetBySha256(string? sha256)
        => sha256 == null ? null : Get(FileInformation.GetSha256VirtualId(sha256));

    public FileInformation? GetByMd5(string? md5)
        => md5 == null ? null : Get(FileInformation.GetMd5VirtualId(md5));
}

public class FileInformationRestServiceClient : KifaServiceRestClient<FileInformation>,
    FileInformationServiceClient {
    public List<FolderInfo> GetFolder(string folder, List<string> targets)
        => Call<List<FolderInfo>>("get_folder", new Dictionary<string, object> {
            ["folder"] = folder,
            ["targets"] = targets
        }).Checked();

    public List<string> ListFolder(string folder, bool recursive = false)
        => Call<List<string>>("list_folder", new Dictionary<string, object> {
            ["folder"] = folder,
            ["recursive"] = recursive
        }).Checked();

    public KifaActionResult AddLocation(string id, string location, bool verified = false)
        => Call("add_location", new Dictionary<string, object> {
            ["id"] = id,
            ["location"] = location,
            ["verified"] = verified
        });

    public KifaActionResult RemoveLocation(string id, string location)
        => Call("remove_location", new Dictionary<string, object> {
            ["id"] = id,
            ["location"] = location
        });
}
