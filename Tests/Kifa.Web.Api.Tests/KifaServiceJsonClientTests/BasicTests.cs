using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Kifa.Service;
using Newtonsoft.Json;
using Xunit;

namespace Kifa.Web.Api.Tests;

public class TestDataModel : DataModel, WithModelId<TestDataModel> {
    public static string ModelId => "tests";

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public string? Data { get; set; }

    public List<string>? ListData { get; set; }

    public TestDataModel Self { get; set; }

    [ExternalProperty("txt")]
    public string? ExternalData { get; set; }
}

public class BasicTests : IDisposable {
    readonly string folder;
    readonly KifaServiceJsonClient<TestDataModel> client = new();

    public BasicTests() {
        folder = $"{Path.GetTempPath()}/{nameof(BasicTests)}_{DateTime.UtcNow:yyyyMMddHHmmss}";

        client.DataFolder = folder;
    }

    [Fact]
    public void GetTest() {
        Directory.CreateDirectory(folder + "/tests");
        var id = nameof(GetTest);
        File.WriteAllText(folder + $"/tests/{id}.json", JsonConvert.SerializeObject(
            new TestDataModel {
                Id = id,
                Data = "good data",
                Self = new TestDataModel {
                    Id = "what",
                    Data = "good what"
                }
            }, KifaJsonSerializerSettings.Pretty));

        var data = client.Get(id);

        Assert.Equal(id, data.Id);
        Assert.Equal("good data", data.Data);

        var nullData = client.Get("not found");
        Assert.Null(nullData);
    }

    [Fact]
    public void SetGetTest() {
        var id = nameof(SetGetTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data",
            Self = new TestDataModel {
                Id = "what",
                Data = "good what"
            }
        });

        var data = client.Get(id);
        Assert.Equal(id, data.Id);
        Assert.Equal("very good data", data.Data);
    }

    [Fact]
    public void LinkTest() {
        var id = nameof(LinkTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var newId = $"{id}_new";
        client.Link(id, newId);

        var data = client.Get(newId);

        data.Id.Should().Be(newId);
        data.Data.Should().Be("very good data");

        data.Metadata.Linking.Links.Should().HaveCount(1).And.Contain(newId);
    }

    [Fact]
    public void LinkToNonExistTest() {
        var id = nameof(LinkToNonExistTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var id1 = $"{id}_1";
        var id2 = $"{id}_2";
        var result = client.Link(id2, id1);

        result.Status.Should().Be(KifaActionStatus.BadRequest);

        client.Get(id1).Should().BeNull();
        client.Get(id2).Should().BeNull();
        client.Get(id).Metadata?.Linking.Should().BeNull();
    }

    [Fact]
    public void LinkFromExistTest() {
        var id = nameof(LinkFromExistTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var newId = $"{id}_new";
        client.Set(new TestDataModel {
            Id = newId,
            Data = "ok data"
        });

        var result = client.Link(newId, id);

        result.Status.Should().Be(KifaActionStatus.BadRequest);

        client.Get(newId).Metadata?.Linking.Should().BeNull();
        client.Get(id).Metadata?.Linking.Should().BeNull();
    }

    [Fact]
    public void LinkToLinkTest() {
        var id = nameof(LinkToLinkTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var id1 = $"{id}_1";
        client.Link(id, id1);
        var id2 = $"{id}_2";
        client.Link(id1, id2);

        client.Get(id).Metadata.Linking.Links.Should().HaveCount(2).And.Contain(id1).And
            .Contain(id2);
        client.Get(id1).Metadata.Linking.Links.Should().HaveCount(2).And.Contain(id1).And
            .Contain(id2);

        var data = client.Get(id2);
        data.Id.Should().Be(id2);
        data.Data.Should().Be("very good data");
        data.Metadata.Linking.Target.Should().Be(id);
    }

    [Fact]
    public void LinkToSameLinkTest() {
        var id = nameof(LinkToSameLinkTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var newId1 = $"{id}_1";
        client.Link(id, newId1);
        var newId2 = $"{id}_2";
        client.Link(newId1, newId2);
        var result = client.Link(id, newId2);

        result.Status.Should().Be(KifaActionStatus.Skipped);

        client.Get(id).Metadata.Linking.Links.Should().HaveCount(2).And.Contain(newId1).And
            .Contain(newId2);
        client.Get(newId1).Metadata.Linking.Links.Should().HaveCount(2).And.Contain(newId1).And
            .Contain(newId2);

        var data = client.Get(newId2);
        data.Id.Should().Be(newId2);
        data.Data.Should().Be("very good data");
        data.Metadata.Linking.Target.Should().Be(id);
    }

    [Fact]
    public void DeleteTest() {
        var id = nameof(DeleteTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        client.Delete(id);

        var data = client.Get(id);
        data.Should().BeNull();
    }

    [Fact]
    public void DeleteNonExistTest() {
        var id = nameof(DeleteNonExistTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var newId = $"{id}_new";
        var result = client.Delete(newId);

        result.Status.Should().Be(KifaActionStatus.BadRequest);

        var data = client.Get(id);
        Assert.Equal(id, data.Id);
        Assert.Equal("very good data", data.Data);
    }

    [Fact]
    public void DeleteTargetTest() {
        var id = nameof(DeleteTargetTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var newId = $"{id}_new";
        client.Link(id, newId);
        client.Delete(id);

        client.Get(id).Should().BeNull();

        var data = client.Get(newId);

        data.Id.Should().Be(newId);
        data.Data.Should().Be("very good data");

        data.Metadata?.Linking.Should().BeNull();
    }

    [Fact]
    public void DeleteLinkTest() {
        const string id = nameof(DeleteLinkTest);
        const string newId = $"{id}_new";
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        client.Link(id, newId);
        client.Delete(newId);

        client.Get(newId).Should().BeNull();

        var data = client.Get(id);

        data.Id.Should().Be(id);
        data.Data.Should().Be("very good data");

        data.Metadata?.Linking.Should().BeNull();
    }

    [Fact]
    public void UpdateTest() {
        const string id = nameof(UpdateTest);

        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data",
            ListData = new List<string> {
                "abc",
                "bcd"
            }
        });

        client.Update(new TestDataModel {
            Id = id,
            Data = "ok data",
            ListData = new List<string> {
                "bcd",
                "efg"
            }
        });

        var data = client.Get(id);
        data.Id.Should().Be(id);
        data.Data.Should().Be("ok data");
        data.ListData.Should().HaveCount(2).And.ContainInOrder(new[] { "bcd", "efg" });
    }

    [Fact]
    public void UpdateViaTargetTest() {
        var id = nameof(UpdateViaTargetTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data",
            ListData = new List<string> {
                "abc",
                "bcd"
            }
        });

        var newId = $"{id}_new";
        client.Link(id, newId);

        var oldData = client.Get(id);
        oldData.Id.Should().Be(id);
        oldData.Data.Should().Be("very good data");
        oldData.Metadata.Linking.Should().NotBeNull();

        client.Update(new TestDataModel {
            Id = id,
            Data = "ok data"
        });

        oldData = client.Get(id);
        oldData.Id.Should().Be(id);
        oldData.Data.Should().Be("ok data");
        oldData.Metadata.Linking.Should().NotBeNull();

        var newData = client.Get(newId);
        newData.Id.Should().Be(newId);
        newData.Data.Should().Be("ok data");
    }

    [Fact]
    public void UpdateViaLinkTest() {
        const string id = nameof(UpdateViaLinkTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        const string newId = $"{id}_new";
        client.Link(id, newId);

        client.Update(new TestDataModel {
            Id = newId,
            Data = "ok data"
        });

        var data = client.Get(id);
        data.Id.Should().Be(id);
        data.Data.Should().Be("ok data");

        var linkedData = client.Get(newId);
        linkedData.Id.Should().Be(newId);
        linkedData.Data.Should().Be("ok data");
    }

    [Fact]
    public void ListTest() {
        const string id = nameof(ListTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "very good data"
        });

        var id1 = $"{id}_1";
        client.Set(new TestDataModel {
            Id = id1,
            Data = "ok data"
        });

        var id2 = $"{id}_2";
        client.Link(id, id2);

        var items = client.List().Values.Where(x => x.Id.StartsWith(id));
        items.Should().HaveCount(3).And.Contain(new[] {
            new TestDataModel {
                Id = id,
                Data = "very good data",
                Metadata = new DataMetadata {
                    Linking = new LinkingMetadata {
                        Links = new SortedSet<string> {
                            id2
                        }
                    }
                }
            },
            new TestDataModel {
                Id = id2,
                Data = "very good data",
                Metadata = new DataMetadata {
                    Linking = new LinkingMetadata {
                        Target = id,
                        Links = new SortedSet<string> {
                            id2
                        }
                    }
                }
            },
            new TestDataModel {
                Id = id1,
                Data = "ok data"
            }
        });
    }

    [Fact]
    public void ListEmptyTest() {
        client.List().Values.Where(x => x.Id.StartsWith(nameof(ListEmptyTest))).Should().BeEmpty();
    }

    [Fact]
    public void GetExpectedRewriteTest() {
        Directory.CreateDirectory(folder + "/tests");
        var id = nameof(GetExpectedRewriteTest);

        var rawJson =
            $"{{\n  \"data\": \"some data\",\n  \"external_data\": \"this should be in an external file!\",\n  \"id\": \"{id}\"\n}}\n";
        File.WriteAllText(folder + $"/tests/{id}.json", rawJson);

        var txtFilePath = folder + $"/tests/{id}.txt";
        File.Exists(txtFilePath).Should().BeFalse();

        var data = client.Get(id);
        data.Should().NotBeNull();
        File.Exists(txtFilePath).Should().BeFalse();

        data = client.Get(id, new() {
            Rewrite = true
        });

        data.Should().NotBeNull();
        data.Id.Should().Be(id);
        data.Data.Should().Be("some data");
        data.ExternalData.Should().Be("this should be in an external file!");

        File.Exists(txtFilePath).Should().BeTrue();
        File.ReadAllText(txtFilePath).Should().Be("this should be in an external file!");

        var updatedJson = File.ReadAllText(folder + $"/tests/{id}.json");
        updatedJson.Should().NotContain("this should be in an external file!");

        var deserializedJsonModel = JsonConvert.DeserializeObject<TestDataModel>(updatedJson);
        deserializedJsonModel.ExternalData.Should().BeNullOrEmpty();
    }

    [Fact]
    public void SetGetWithMaxAllowedSegmentLengthTest() {
        // 250 ASCII chars + ".json" (5 chars) = 255 bytes, which is allowed.
        var validSegment = new string('a', 250);
        var result = client.Set(new TestDataModel {
            Id = validSegment,
            Data = "valid length"
        });

        result.Status.Should().Be(KifaActionStatus.OK);
        var data = client.Get(validSegment);
        data.Should().NotBeNull();
        data!.Data.Should().Be("valid length");
    }

    [Fact]
    public void SetWithOverlongSegmentFailsTest() {
        // 251 ASCII chars + ".json" (5 chars) = 256 bytes, which exceeds 255 bytes limit.
        var overlongSegment = new string('a', 251);
        var result = client.Set(new TestDataModel {
            Id = overlongSegment,
            Data = "overlong"
        });

        result.Status.Should().Be(KifaActionStatus.Error);
        result.Message.Should().Contain("exceeds the maximum allowed length of 255 UTF-8 bytes");
    }

    [Fact]
    public void SetWithOverlongDirectorySegmentFailsTest() {
        // Directory segment of 256 bytes
        var overlongDir = new string('d', 256);
        var result = client.Set(new TestDataModel {
            Id = $"{overlongDir}/valid_file",
            Data = "overlong directory"
        });

        result.Status.Should().Be(KifaActionStatus.Error);
        result.Message.Should().Contain("exceeds the maximum allowed length of 255 UTF-8 bytes");
    }

    [Fact]
    public void SetWithOverlongUtf8MultiByteSegmentFailsTest() {
        // 85 Chinese characters = 255 bytes + ".json" (5 bytes) = 260 bytes > 255 bytes
        var overlongChineseSegment = new string('中', 85);
        var result = client.Set(new TestDataModel {
            Id = overlongChineseSegment,
            Data = "overlong utf8"
        });

        result.Status.Should().Be(KifaActionStatus.Error);
        result.Message.Should().Contain("exceeds the maximum allowed length of 255 UTF-8 bytes");
    }

    [Fact]
    public void GetMismatchedIdThrowsDataCorruptedExceptionTest() {
        Directory.CreateDirectory($"{folder}/tests");
        var id = nameof(GetMismatchedIdThrowsDataCorruptedExceptionTest);
        File.WriteAllText($"{folder}/tests/{id}.json", JsonConvert.SerializeObject(
            new TestDataModel {
                Id = "wrong_id",
                Data = "good data"
            }, KifaJsonSerializerSettings.Pretty));

        var act = () => client.Get(id);
        act.Should().Throw<DataCorruptedException>()
            .WithMessage($"*Data ID wrong_id does not match requested ID {id}*");
    }

    [Fact]
    public void BatchGetParallelWithDataFoldersPropagationTest() {
        KifaServiceJsonClient.DefaultDataFolder = folder;
        KifaServiceJsonClient.DataFolders = new Dictionary<string, string?> {
            ["Kifa.Web.Api.Tests"] = null
        };

        var ids = Enumerable.Range(0, 32).Select(i => $"batch_item_{i:D2}").ToList();
        foreach (var id in ids) {
            client.Set(new TestDataModel {
                Id = id,
                Data = $"value_{id}"
            });
        }

        // Fresh client without explicit DataFolder set (relies on KifaServiceJsonClient.DataFolders)
        var freshClient = new KifaServiceJsonClient<TestDataModel>();
        var results = freshClient.Get(ids);

        results.Should().HaveCount(ids.Count);
        for (var i = 0; i < ids.Count; i++) {
            results[i].Should().NotBeNull();
            results[i]!.Id.Should().Be(ids[i]);
            results[i]!.Data.Should().Be($"value_{ids[i]}");
        }
    }

    [Fact]
    public void ExternalPropertyWithLinkGetAndListTest() {
        const string id = nameof(ExternalPropertyWithLinkGetAndListTest);
        const string linkId = $"{id}_link";

        client.Set(new TestDataModel {
            Id = id,
            Data = "main data",
            ExternalData = "external text content"
        });
        client.Link(id, linkId);

        File.Exists($"{folder}/tests/{id}.txt").Should().BeTrue();
        File.Exists($"{folder}/tests/{linkId}.txt").Should().BeFalse();

        var linked = client.Get(linkId);
        linked.Should().NotBeNull();
        linked!.Id.Should().Be(linkId);
        linked.Data.Should().Be("main data");
        linked.ExternalData.Should().Be("external text content");

        var list = client.List();
        list[id].ExternalData.Should().Be("external text content");
        list[linkId].ExternalData.Should().Be("external text content");
    }

    [Fact]
    public void DeleteRemovesExternalPropertySidecarTest() {
        const string id = nameof(DeleteRemovesExternalPropertySidecarTest);
        client.Set(new TestDataModel {
            Id = id,
            Data = "main data",
            ExternalData = "external text content"
        });
        File.Exists($"{folder}/tests/{id}.json").Should().BeTrue();
        File.Exists($"{folder}/tests/{id}.txt").Should().BeTrue();

        client.Delete(id).Status.Should().Be(KifaActionStatus.OK);
        File.Exists($"{folder}/tests/{id}.json").Should().BeFalse();
        File.Exists($"{folder}/tests/{id}.txt").Should().BeFalse();

        const string id2 = $"{id}_2";
        const string linkId = $"{id}_link";
        client.Set(new TestDataModel {
            Id = id2,
            Data = "target data",
            ExternalData = "target external content"
        });
        client.Link(id2, linkId);

        client.Delete(id2).Status.Should().Be(KifaActionStatus.OK);
        File.Exists($"{folder}/tests/{id2}.json").Should().BeFalse();
        File.Exists($"{folder}/tests/{id2}.txt").Should().BeFalse();
        File.Exists($"{folder}/tests/{linkId}.json").Should().BeTrue();
        File.Exists($"{folder}/tests/{linkId}.txt").Should().BeTrue();
        File.ReadAllText($"{folder}/tests/{linkId}.txt").Should().Be("target external content");
    }

    [Fact]
    public void SkipExternalPropertiesWhenNotInFieldsTest() {
        const string id = nameof(SkipExternalPropertiesWhenNotInFieldsTest);
        const string linkId = $"{id}_link";

        client.Set(new TestDataModel {
            Id = id,
            Data = "main data",
            ExternalData = "external text content"
        });
        client.Link(id, linkId);

        var txtPath = $"{folder}/tests/{id}.txt";
        var originalMode = OperatingSystem.IsWindows()
            ? UnixFileMode.None
            : File.GetUnixFileMode(txtPath);
        try {
            if (!OperatingSystem.IsWindows()) {
                // Make sidecar unreadable so any accidental ReadRaw would throw UnauthorizedAccessException.
                File.SetUnixFileMode(txtPath, UnixFileMode.None);
            }

            var fields = new KifaDataOptions { Fields = ["Id", "Data"] };
            var list = client.List(options: fields);
            list[id].Data.Should().Be("main data");
            list[id].ExternalData.Should().BeNull();
            list[linkId].Data.Should().Be("main data");
            list[linkId].ExternalData.Should().BeNull();

            var single = client.Get(id, fields);
            single!.Data.Should().Be("main data");
            single.ExternalData.Should().BeNull();

            var linked = client.Get(linkId, fields);
            linked!.Data.Should().Be("main data");
            linked.ExternalData.Should().BeNull();
        } finally {
            if (!OperatingSystem.IsWindows()) {
                File.SetUnixFileMode(txtPath, originalMode);
            }
        }

        var withExternal = new KifaDataOptions { Fields = ["Id", "ExternalData"] };
        var listWithExt = client.List(options: withExternal);
        listWithExt[id].ExternalData.Should().Be("external text content");
        var singleWithExt = client.Get(id, withExternal);
        singleWithExt!.ExternalData.Should().Be("external text content");
    }

    [Fact]
    public void ListFieldFilterSkipsUnrequestedBodyPropertiesTest() {
        const string id = nameof(ListFieldFilterSkipsUnrequestedBodyPropertiesTest);
        const string linkId = $"{id}_link";

        Directory.CreateDirectory($"{folder}/tests");
        File.WriteAllText($"{folder}/tests/{id}.json", $$"""
            {
              "$metadata": {
                "linking": {
                  "links": ["{{linkId}}"]
                }
              },
              "id": "{{id}}",
              "data": "good data",
              "list_data": "legacy_string_not_list"
            }
            """);
        File.WriteAllText($"{folder}/tests/{linkId}.json", $$"""
            {
              "$metadata": {
                "linking": {
                  "target": "{{id}}"
                }
              },
              "id": "{{linkId}}"
            }
            """);

        var idOnly = client.List(options: new KifaDataOptions { Fields = ["Id"] });
        idOnly.Keys.Should().BeEquivalentTo(id, linkId);
        idOnly[id].Data.Should().BeNull();
        idOnly[linkId].Data.Should().BeNull();

        var withData = client.List(options: new KifaDataOptions { Fields = ["Id", "Data"] });
        withData.Keys.Should().BeEquivalentTo(id, linkId);
        withData[id].Data.Should().Be("good data");
        withData[linkId].Data.Should().Be("good data");
    }

    public void Dispose() {
        if (Directory.Exists(folder)) {
            Directory.Delete(folder, true);
        }
    }
}
