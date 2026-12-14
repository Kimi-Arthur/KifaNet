using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kifa.Service;
using Xunit;

namespace Kifa.Web.Api.Tests;

public class TestDataModelWithVirtualLinks : DataModel, WithModelId<TestDataModelWithVirtualLinks> {
    public static string ModelId => "link_tests";

    public static KifaServiceClient<TestDataModelWithVirtualLinks> Client { get; set; } =
        new KifaServiceRestClient<TestDataModelWithVirtualLinks>();

    public static Dictionary<string, string> Redirects { get; } = new();
    public static Dictionary<string, string> FillableData { get; } = new();

    public string? Data { get; set; }

    public Dictionary<string, string>? ExtraDict { get; set; }

    public string? OtherProp { get; set; }

    public List<string>? DirectVirtualLinks { get; set; }

    public List<Link<TestDataModelWithVirtualLinks>>? Peers { get; set; }

    public List<TestSubContainer>? SubItems { get; set; }

    public List<TestLinkableSubItem>? LinkableSubItems { get; set; }

    public Link<TestLinkableSubItem>? SubLink { get; set; }

    public class TestSubContainer {
        public Link<TestDataModelWithVirtualLinks>? Peer { get; set; }
    }

    public class TestLinkableSubItem : Linkable<TestLinkableSubItem> {
        public string? Id { get; set; }
        public string? Label { get; set; }
        public Link<TestDataModelWithVirtualLinks>? Peer { get; set; }

        public static TestLinkableSubItem? GetTarget(string id, KifaDataOptions? options = null) {
            var parentId = id.Split('#', 2)[0];
            return Client.Get(parentId, options)?.LinkableSubItems
                ?.FirstOrDefault(s => s.Id == id);
        }
    }

    public override TimeSpan? RefreshInterval => RefreshIntervals.Infinity;

    public override void Fill(FillContext context) {
        if (RealId != null && Redirects.TryGetValue(RealId, out var targetId)) {
            throw new DataIsLinkedException(targetId);
        }

        if (RealId != null && FillableData.TryGetValue(RealId, out var val)) {
            Data = val;
            return;
        }

        throw new NoNeedToFillException();
    }

    public override SortedSet<string> GetVirtualLinks() {
        var links = new SortedSet<string>();
        if (Data != null) {
            links.Add(VirtualLinkPrefix + Data);
        }

        if (DirectVirtualLinks != null) {
            links.UnionWith(DirectVirtualLinks);
        }

        return links;
    }
}

public class TestDataModelWithDirectVirtualLinks
    : DataModel, WithModelId<TestDataModelWithDirectVirtualLinks> {
    public static string ModelId => "direct_link_tests";

    public static bool HasFirstClassVirtualLinks => true;

    public static KifaServiceClient<TestDataModelWithDirectVirtualLinks> Client { get; set; } =
        new KifaServiceRestClient<TestDataModelWithDirectVirtualLinks>();

    public static Dictionary<string, (string TargetId, string? Input)> Redirects { get; } = new();
    public static int RemoteFetchCount { get; set; }

    public string? Data { get; set; }

    public List<string>? DirectVirtualLinks { get; set; }

    public override TimeSpan? RefreshInterval => RefreshIntervals.Infinity;

    public override void Fill(FillContext context) {
        if (!string.IsNullOrEmpty(context.Input)) {
            var parts = context.Input.Split('|');
            Data = parts[0];
            DirectVirtualLinks = parts.Length > 1 && parts[1].Length > 0
                ? parts[1].Split(',').ToList()
                : null;
            return;
        }

        if (RealId != null && Redirects.TryGetValue(RealId, out var redirect)) {
            RemoteFetchCount++;
            throw new DataIsLinkedException(redirect.TargetId, redirect.Input);
        }

        throw new NoNeedToFillException();
    }

    public override SortedSet<string> GetVirtualLinks() {
        var links = new SortedSet<string>();
        if (Data != null) {
            links.Add(VirtualLinkPrefix + Data);
        }

        if (DirectVirtualLinks != null) {
            links.UnionWith(DirectVirtualLinks);
        }

        return links;
    }
}

public class LinkTests : IDisposable {
    readonly string folder;
    readonly KifaServiceJsonClient<TestDataModelWithVirtualLinks> client = new();
    readonly KifaServiceJsonClient<TestDataModelWithDirectVirtualLinks> directClient = new();

    public LinkTests() {
        folder =
            $"{Path.GetTempPath()}/{nameof(LinkTest)}_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}";

        client.DataFolder = folder;
        directClient.DataFolder = folder;
        TestDataModelWithVirtualLinks.Client = client;
        TestDataModelWithDirectVirtualLinks.Client = directClient;
    }

    [Fact]
    public void GetTest() {
        var id = nameof(GetTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        var data = client.Get(id);
        data.Metadata.Linking.Target.Should().BeNull();
        data.Metadata.Linking.VirtualLinks.Should().HaveCount(1).And.Contain("/$/very good data");
        data.Id.Should().Be(id);
        data.Data.Should().Be("very good data");

        var linkedData = client.Get("/$/very good data");
        linkedData.Metadata.Linking.Target.Should().Be(id);
        linkedData.Id.Should().Be("/$/very good data");
        linkedData.Data.Should().Be("very good data");
    }

    [Fact]
    public void LinkTest() {
        var id = nameof(LinkTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Link(id, "new_test");

        var data = client.Get("new_test");

        data.Id.Should().Be("new_test");
        data.Data.Should().Be("very good data");

        data.Metadata.Linking.Links.Should().HaveCount(1).And.Contain("new_test");
        data.Metadata.Linking.VirtualLinks.Should().HaveCount(1).And.Contain("/$/very good data");

        var linkedData = client.Get("/$/very good data");
        linkedData.Metadata.Linking.Target.Should().Be(id);
    }

    [Fact]
    public void DeleteTest() {
        var id = nameof(DeleteTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Delete(id);

        var data = client.Get(id);
        data.Should().BeNull();

        var linkedData = client.Get("/$/very good data");
        linkedData.Should().BeNull();
    }

    [Fact]
    public void DeleteVirtualTest() {
        var id = nameof(DeleteVirtualTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        var actionResult = client.Delete("/$/very good data");
        actionResult.Status.Should().Be(KifaActionStatus.BadRequest);
        actionResult.Message.Should().Contain(id);

        var data = client.Get(id);
        data.Id.Should().NotBeNull();

        var linkedData = client.Get("/$/very good data");
        linkedData.Id.Should().NotBeNull();
    }

    [Fact]
    public void DeleteTargetTest() {
        var id = nameof(DeleteTargetTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Link(id, "new_test");
        client.Delete(id);

        client.Get(id).Should().BeNull();

        var data = client.Get("new_test");

        data.Id.Should().Be("new_test");
        data.Data.Should().Be("very good data");

        data.Metadata.Linking.Target.Should().BeNull();
        data.Metadata.Linking.Links.Should().BeNull();
        data.Metadata.Linking.VirtualLinks.Should().HaveCount(1).And.Contain("/$/very good data");

        var linkedData = client.Get("/$/very good data");
        linkedData.Metadata.Linking.Target.Should().Be("new_test");
    }

    [Fact]
    public void DeleteLinkTest() {
        var id = nameof(DeleteLinkTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Link(id, "new_test");
        client.Delete("new_test");

        client.Get("new_test").Should().BeNull();

        var data = client.Get(id);

        data.Id.Should().Be(id);
        data.Data.Should().Be("very good data");

        data.Metadata.Linking.Target.Should().BeNull();
        data.Metadata.Linking.Links.Should().BeNull();
        data.Metadata.Linking.VirtualLinks.Should().HaveCount(1).And.Contain("/$/very good data");

        var linkedData = client.Get("/$/very good data");
        linkedData.Metadata.Linking.Target.Should().Be(id);
    }

    [Fact]
    public void VirtualItemDisappearTest() {
        var id = nameof(VirtualItemDisappearTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Set(new TestDataModelWithVirtualLinks {
            Id = id
        });

        var data = client.Get(id);
        data.Metadata?.Linking.Should().BeNull();

        var linkedData = client.Get("/$/very good data");
        linkedData.Should().BeNull();
    }

    [Fact]
    public void VirtualItemUpdateTest() {
        var id = nameof(VirtualItemUpdateTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Update(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "ok data"
        });

        var data = client.Get(id);
        data.Metadata.Linking.Target.Should().BeNull();
        data.Metadata.Linking.Links.Should().BeNull();
        data.Metadata.Linking.VirtualLinks.Should().HaveCount(1).And.Contain("/$/ok data");

        var linkedData = client.Get("/$/very good data");
        linkedData.Should().BeNull();

        linkedData = client.Get("/$/ok data");
        linkedData.Metadata.Linking.Target.Should().Be(id);
        linkedData.Id.Should().Be("/$/ok data");
        linkedData.Data.Should().Be("ok data");
    }

    [Fact]
    public void ListTest() {
        var id = nameof(ListTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        client.Set(new TestDataModelWithVirtualLinks {
            Id = "test1",
            Data = "ok data"
        });

        client.Link(id, "new_test");

        var items = client.List();
        items.Should().HaveCount(3).And.Contain(
            new KeyValuePair<string, TestDataModelWithVirtualLinks>[] {
                new(id, new TestDataModelWithVirtualLinks {
                    Id = id,
                    Data = "very good data",
                    Metadata = new DataMetadata {
                        Linking = new LinkingMetadata {
                            Links = new SortedSet<string> {
                                "new_test"
                            },
                            VirtualLinks = new SortedSet<string> {
                                "/$/very good data"
                            }
                        }
                    }
                }),
                new("new_test", new TestDataModelWithVirtualLinks {
                    Id = "new_test",
                    Data = "very good data",
                    Metadata = new DataMetadata {
                        Linking = new LinkingMetadata {
                            Target = id,
                            Links = new SortedSet<string> {
                                "new_test"
                            },
                            VirtualLinks = new SortedSet<string> {
                                "/$/very good data"
                            }
                        }
                    }
                }),
                new("test1", new TestDataModelWithVirtualLinks {
                    Id = "test1",
                    Data = "ok data",
                    Metadata = new DataMetadata {
                        Linking = new LinkingMetadata {
                            VirtualLinks = new SortedSet<string> {
                                "/$/ok data"
                            }
                        }
                    }
                })
            });
    }

    [Fact]
    public void FixLinksTest() {
        var id = nameof(FixLinksTest);
        var rawPath = $"{folder}/link_tests/{id}.json";
        Directory.CreateDirectory(Path.GetDirectoryName(rawPath)!);
        File.WriteAllText(rawPath, new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "raw data"
        }.ToJson());

        client.Get("/$/raw data").Should().BeNull();
        var rawInitial = client.Get(id);
        rawInitial.Metadata?.Linking?.VirtualLinks.Should().BeNull();

        var result = client.FixLinks(new FixOptions());
        result.Status.Should().Be(KifaActionStatus.OK);
        ((KifaBatchActionResult) result).Results.Should().ContainSingle(r
            => r.Item == id && r.Result.Message == "Created virtual link(s): /$/raw data");

        var virtualItem = client.Get("/$/raw data");
        virtualItem.Should().NotBeNull();
        virtualItem!.Metadata.Linking.Target.Should().Be(id);

        var updatedItem = client.Get(id);
        updatedItem!.Metadata.Linking.VirtualLinks.Should().HaveCount(1).And.Contain("/$/raw data");
    }

    [Fact]
    public void FixLinksRecreatesMissingVirtualLinkTest() {
        var id = nameof(FixLinksRecreatesMissingVirtualLinkTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "raw data"
        });

        var virtualPath = $"{folder}/link_tests/$/raw data.json";
        File.Exists(virtualPath).Should().BeTrue();
        File.Delete(virtualPath);
        File.Exists(virtualPath).Should().BeFalse();

        var result = client.FixLinks(new FixOptions());
        result.Status.Should().Be(KifaActionStatus.OK);
        ((KifaBatchActionResult) result).Results.Should().ContainSingle(r
            => r.Item == id && r.Result.Message == "Created virtual link(s): /$/raw data");

        File.Exists(virtualPath).Should().BeTrue();
        var virtualItem = client.Get("/$/raw data");
        virtualItem.Should().NotBeNull();
        virtualItem!.Metadata.Linking.Target.Should().Be(id);
    }

    [Fact]
    public void FixLinksDetectsCollisionAndFailsOnConflictingPropertiesTest() {
        var id1 = $"{nameof(FixLinksDetectsCollisionAndFailsOnConflictingPropertiesTest)}_1";
        var id2 = $"{nameof(FixLinksDetectsCollisionAndFailsOnConflictingPropertiesTest)}_2";

        // Item 1 set first, creates virtual link
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id1,
            Data = "shared data",
            OtherProp = "val1"
        });

        // Item 2 written directly with virtual link metadata to simulate out-of-band / existing data
        var rawPath = $"{folder}/link_tests/{id2}.json";
        File.WriteAllText(rawPath, new TestDataModelWithVirtualLinks {
            Id = id2,
            Data = "shared data",
            OtherProp = "val2",
            Metadata = new DataMetadata {
                Linking = new LinkingMetadata {
                    VirtualLinks = ["/$/shared data"]
                }
            }
        }.ToJson());

        var result = client.FixLinks(new FixOptions());
        result.Status.Should().Be(KifaActionStatus.Error);

        var batchResult = result as KifaBatchActionResult;
        batchResult.Should().NotBeNull();
        batchResult!.Results.Should().NotContain(r => r.Item == id1);
        var item2Result = batchResult.Results.First(r => r.Item == id2).Result;
        item2Result.Status.Should().Be(KifaActionStatus.Error);
        item2Result.Message.Should().Contain("conflicting values for OtherProp");
    }

    [Fact]
    public void FixLinksMergesItemsSuccessfullyWhenFieldsToMergeMatchesTest() {
        var id1 = $"{nameof(FixLinksMergesItemsSuccessfullyWhenFieldsToMergeMatchesTest)}_1";
        var id2 = $"{nameof(FixLinksMergesItemsSuccessfullyWhenFieldsToMergeMatchesTest)}_2";

        client.Set(new TestDataModelWithVirtualLinks {
            Id = id1,
            Data = "shared data",
            ExtraDict = new Dictionary<string, string> {
                { "key1", "val1" }
            }
        });

        var rawPath = $"{folder}/link_tests/{id2}.json";
        File.WriteAllText(rawPath, new TestDataModelWithVirtualLinks {
            Id = id2,
            Data = "shared data",
            ExtraDict = new Dictionary<string, string> {
                { "key2", "val2" }
            },
            Metadata = new DataMetadata {
                Linking = new LinkingMetadata {
                    VirtualLinks = ["/$/shared data"]
                }
            }
        }.ToJson());

        var result = client.FixLinks(new FixOptions {
            FieldsToMerge = ["ExtraDict"]
        });
        result.Status.Should().Be(KifaActionStatus.OK);
        ((KifaBatchActionResult) result).Results.Should().ContainSingle(r
            => r.Item == id2 && r.Result.Message == $"Merged into {id1}");

        var item1 = client.Get(id1);
        item1.Should().NotBeNull();
        item1!.ExtraDict.Should().ContainKey("key1").WhoseValue.Should().Be("val1");
        item1.ExtraDict.Should().ContainKey("key2").WhoseValue.Should().Be("val2");
        item1.Metadata.Linking.Links.Should().Contain(id2);

        var item2 = client.Get(id2);
        item2.Should().NotBeNull();
        item2!.Metadata.Linking.Target.Should().Be(id1);
    }

    [Fact]
    public void ConcurrentVirtualLinkWriteTest() {
        var items = Enumerable.Range(0, 10).Select(i => new TestDataModelWithVirtualLinks {
            Id = $"item_{i}",
            Data = $"shared_virtual_item_{i % 2}"
        }).ToList();

        var successCount = 0;
        var conflictCount = 0;

        Parallel.ForEach(items, item => {
            var res = client.Set(item);
            if (res.Status == KifaActionStatus.OK) {
                Interlocked.Increment(ref successCount);
            } else if (res.Message?.Contains(nameof(VirtualLinkAlreadyExistsException)) == true) {
                Interlocked.Increment(ref conflictCount);
            }
        });

        // Exactly 2 items (one for shared_virtual_item_0, one for shared_virtual_item_1) should succeed
        // and 8 items should fail cleanly with VirtualLinkAlreadyExistsException due to locking.
        successCount.Should().Be(2);
        conflictCount.Should().Be(8);
    }

    [Fact]
    public void GetUnlistedLinkThrowsDataCorruptedExceptionTest() {
        var id = nameof(GetUnlistedLinkThrowsDataCorruptedExceptionTest);
        client.Set(new TestDataModelWithVirtualLinks {
            Id = id,
            Data = "very good data"
        });

        var rogueLinkId = "rogue_link";
        var roguePath = $"{folder}/link_tests/{rogueLinkId}.json";
        File.WriteAllText(roguePath, new TestDataModelWithVirtualLinks {
            Id = rogueLinkId,
            Metadata = new DataMetadata {
                Linking = new LinkingMetadata {
                    Target = id
                }
            }
        }.ToJson());

        var act = () => client.Get(rogueLinkId);
        act.Should().Throw<DataCorruptedException>()
            .WithMessage($"*Target {id} does not contain link {rogueLinkId}*");
    }

    [Fact]
    public void DataIsLinkedExceptionAutoFetchesTargetAndRejectsExistingInstanceTest() {
        TestDataModelWithVirtualLinks.Redirects.Clear();
        TestDataModelWithVirtualLinks.FillableData.Clear();
        try {
            TestDataModelWithVirtualLinks.Redirects["alias_id"] = "canonical_id";
            TestDataModelWithVirtualLinks.FillableData["canonical_id"] = "filled:canonical_id";

            var linked = client.Get("alias_id");
            linked.Should().NotBeNull();
            linked!.Id.Should().Be("alias_id");
            linked.RealId.Should().Be("canonical_id");
            linked.Data.Should().Be("filled:canonical_id");
            linked.Metadata!.Linking!.Links.Should().Contain("alias_id");

            // Existing standalone instance must not be overwritten if it later throws DataIsLinkedException
            client.Set(new TestDataModelWithVirtualLinks {
                Id = "existing_id",
                Data = "original_data"
            });
            TestDataModelWithVirtualLinks.Redirects["existing_id"] = "canonical_id";

            var refreshed = client.Get("existing_id", new KifaDataOptions {
                Refresh = true
            });
            refreshed.Should().NotBeNull();
            refreshed!.Id.Should().Be("existing_id");
            refreshed.RealId.Should().Be("existing_id");
            refreshed.Data.Should().Be("original_data");
        } finally {
            TestDataModelWithVirtualLinks.Redirects.Clear();
            TestDataModelWithVirtualLinks.FillableData.Clear();
        }
    }

    [Fact]
    public void CyclicLinkedFieldsTest() {
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "movie1",
            Data = "Movie 1",
            Peers = ["actor1"]
        });
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "actor1",
            Data = "Actor 1",
            Peers = ["movie1"]
        });

        // 0 hops: Peers serialized as string IDs
        var zeroHops = client.Get("movie1")!;
        zeroHops.ToJson().Should().Contain("\"peers\":[\"actor1\"]");

        // 1 hop ("Peers"): movie1 -> actor1 expanded, actor1.Peers remains string ID "movie1"
        var oneHop = client.Get("movie1", new KifaDataOptions {
            LinkedFields = ["Peers"]
        })!;
        oneHop.ToJson().Should().Contain("\"id\":\"actor1\"").And.Contain("\"peers\":[\"movie1\"]");

        // 2 hops ("Peers.Peers"): movie1 -> actor1 expanded -> movie1 expanded, inner movie1.Peers remains string ID "actor1"
        var twoHops = client.Get("movie1", new KifaDataOptions {
            LinkedFields = ["Peers.Peers"]
        })!;
        var json = twoHops.ToJson();
        json.Should().Contain("\"id\":\"actor1\"");
        json.Should().Contain("\"peers\":[\"actor1\"]");

        // Multi-dot path through embedded sub-object list ("sub_items.peer.peers")
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "container1",
            SubItems = [
                new TestDataModelWithVirtualLinks.TestSubContainer {
                    Peer = "movie1"
                }
            ]
        });
        var nestedResult = client.Get("container1", new KifaDataOptions {
            LinkedFields = ["sub_items.peer.peers"]
        })!;
        var nestedJson = nestedResult.ToJson();
        nestedJson.Should().Contain("\"id\":\"movie1\"");
        nestedJson.Should().Contain("\"id\":\"actor1\"");
        nestedJson.Should().Contain("\"peers\":[\"movie1\"]");

        // Mixed resolved + missing linked targets serialize as [{ ... }, "nonexistent_actor"]
        // and deserialize cleanly on the client as a dual-typed Link<T> list.
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "mixed_movie",
            Peers = ["actor1", "nonexistent_actor"]
        });
        var mixedJson = client.Get("mixed_movie", new KifaDataOptions {
            LinkedFields = ["Peers"]
        })!.ToJson();
        mixedJson.Should().Contain("\"id\":\"actor1\"")
            .And.Contain(",\"nonexistent_actor\"]");

        var deserializedMixed = mixedJson.FromJson<TestDataModelWithVirtualLinks>()!;
        deserializedMixed.Peers.Should().HaveCount(2);
        deserializedMixed.Peers![0].Id.Should().Be("actor1");
        deserializedMixed.Peers[0].Data!.Data.Should().Be("Actor 1");
        deserializedMixed.Peers[1].Id.Should().Be("nonexistent_actor");
        deserializedMixed.Peers[1].Data.Should().BeNull();
    }

    [Fact]
    public void SubModelLinkedFieldsTest() {
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "sub_peer",
            Data = "Sub Peer Data"
        });
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "sub_parent",
            LinkableSubItems = [
                new TestDataModelWithVirtualLinks.TestLinkableSubItem {
                    Id = "sub_parent#1",
                    Label = "Sub Item 1",
                    Peer = "sub_peer"
                }
            ]
        });
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "sub_holder",
            SubLink = "sub_parent#1"
        });

        // Expanding sub_link resolves the embedded sub-item via Linkable<T>.GetTarget.
        var oneHop = client.Get("sub_holder", new KifaDataOptions {
            LinkedFields = ["sub_link"]
        })!;
        var oneHopJson = oneHop.ToJson();
        oneHopJson.Should().Contain("\"id\":\"sub_parent#1\"")
            .And.Contain("\"label\":\"Sub Item 1\"")
            .And.Contain("\"peer\":\"sub_peer\"");

        var roundTripped = oneHopJson.FromJson<TestDataModelWithVirtualLinks>()!;
        roundTripped.SubLink.Should().NotBeNull();
        roundTripped.SubLink!.Id.Should().Be("sub_parent#1");
        roundTripped.SubLink.Data!.Label.Should().Be("Sub Item 1");

        // Chained linked_fields traverses into the expanded Linkable<T> sub-item.
        var twoHops = client.Get("sub_holder", new KifaDataOptions {
            LinkedFields = ["sub_link.peer"]
        })!;
        var twoHopsJson = twoHops.ToJson();
        twoHopsJson.Should().Contain("\"id\":\"sub_peer\"")
            .And.Contain("\"data\":\"Sub Peer Data\"");
    }

    [Fact]
    public void InvalidLinkedFieldsThrowsArgumentExceptionTest() {
        client.Set(new TestDataModelWithVirtualLinks {
            Id = "sparse_item",
            Data = "plain"
        });

        // Valid Link<T> leaf path succeeds even when intermediate SubItems / Peers are null on this item.
        var sparseResult = client.Get("sparse_item", new KifaDataOptions {
            LinkedFields = ["sub_items.peer.peers"]
        });
        sparseResult.Should().NotBeNull();

        // Non-Link subpart end node fails even when SubItems is null.
        Action subpartEndNode = () => client.Get("sparse_item", new KifaDataOptions {
            LinkedFields = ["sub_items"]
        });
        subpartEndNode.Should().Throw<ArgumentException>()
            .WithMessage("*ends on non-Link type 'TestSubContainer'*");

        // Scalar end node fails.
        Action scalarEndNode = () => client.Get("sparse_item", new KifaDataOptions {
            LinkedFields = ["data"]
        });
        scalarEndNode.Should().Throw<ArgumentException>()
            .WithMessage("*ends on non-Link type 'String'*");

        // Unknown property after a Link<T> fails even when Peers is null.
        Action unknownProperty = () => client.Get("sparse_item", new KifaDataOptions {
            LinkedFields = ["peers.nonexistent"]
        });
        unknownProperty.Should().Throw<ArgumentException>()
            .WithMessage("*property 'nonexistent' was not found*");

        // Empty linked field fails.
        Action emptyField = () => client.Get("sparse_item", new KifaDataOptions {
            LinkedFields = [""]
        });
        emptyField.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void DirectVirtualLinksAreFirstClassSkipExistingRemoveStaleAndRepairOnFixLinks() {
        const string rootId = "direct_root";
        directClient.Set(new TestDataModelWithDirectVirtualLinks {
            Id = rootId,
            Data = "root data",
            DirectVirtualLinks = ["alias_a", "alias_b"]
        }).Status.Should().Be(KifaActionStatus.OK);

        var root = directClient.Get(rootId)!;
        root.IsVirtualLink().Should().BeFalse();
        root.Metadata!.Linking!.VirtualLinks.Should()
            .BeEquivalentTo(["/$/root data", "alias_a", "alias_b"]);
        root.Metadata.Linking.Links.Should().BeNull();

        // Manual Link() is always rejected for types with HasFirstClassVirtualLinks => true.
        var manualLinkResult = directClient.Link(rootId, "manual_alias");
        manualLinkResult.Status.Should().Be(KifaActionStatus.BadRequest);
        manualLinkResult.Message.Should().Contain("Manual links are not allowed");

        // Non-/$/ virtual links resolve as first-class items and appear in List(), while /$/ stays hidden.
        var aliasA = directClient.Get("alias_a")!;
        aliasA.IsVirtualLink().Should().BeTrue();
        aliasA.Id.Should().Be("alias_a");
        aliasA.RealId.Should().Be(rootId);
        aliasA.Data.Should().Be("root data");

        var list = directClient.List();
        list.Keys.Should().BeEquivalentTo([rootId, "alias_a", "alias_b"]);

        // Remove alias_a file directly on disk; normal Update skips rewriting alias_a
        // because it is already listed in Metadata.Linking.VirtualLinks, removes stale alias_b,
        // and writes new alias_c.
        var aliasAPath = $"{folder}/direct_link_tests/alias_a.json";
        File.Delete(aliasAPath);
        directClient.Update(new TestDataModelWithDirectVirtualLinks {
            Id = rootId,
            Data = "root data",
            DirectVirtualLinks = ["alias_a", "alias_c"]
        }).Status.Should().Be(KifaActionStatus.OK);

        File.Exists(aliasAPath).Should().BeFalse();
        directClient.Get("alias_b").Should().BeNull();
        directClient.Get("alias_c")!.RealId.Should().Be(rootId);
        directClient.Get(rootId)!.Metadata!.Linking!.VirtualLinks.Should()
            .BeEquivalentTo(["/$/root data", "alias_a", "alias_c"]);

        // Explicit repair via FixLinks recreates the missing file.
        directClient.FixLinks(new FixOptions()).Status.Should().Be(KifaActionStatus.OK);
        File.Exists(aliasAPath).Should().BeTrue();
        directClient.Get("alias_a")!.RealId.Should().Be(rootId);

        // Clearing DirectVirtualLinks removes all stale direct virtual links.
        directClient.Set(new TestDataModelWithDirectVirtualLinks {
            Id = rootId,
            Data = "root data"
        }).Status.Should().Be(KifaActionStatus.OK);
        directClient.Get("alias_a").Should().BeNull();
        directClient.Get("alias_c").Should().BeNull();
        directClient.Get(rootId)!.Metadata!.Linking!.VirtualLinks.Should()
            .BeEquivalentTo(["/$/root data"]);
    }

    [Fact]
    public void DirectVirtualLinksThrowOnStandaloneConflictOrSelfCanonicalIdWithoutPartialWrites() {
        // Types with HasFirstClassVirtualLinks => false reject non-/$/ virtual links.
        var disallowedResult = client.Set(new TestDataModelWithVirtualLinks {
            Id = "disallowed_root",
            DirectVirtualLinks = ["not_prefixed"]
        });
        disallowedResult.Status.Should().Be(KifaActionStatus.Error);
        disallowedResult.Message.Should().Contain("HasFirstClassVirtualLinks");

        directClient.Set(new TestDataModelWithDirectVirtualLinks {
            Id = "existing_item",
            Data = "keep me"
        }).Status.Should().Be(KifaActionStatus.OK);

        var result = directClient.Set(new TestDataModelWithDirectVirtualLinks {
            Id = "root_conflict",
            Data = "new root",
            DirectVirtualLinks = ["free_alias", "existing_item"]
        });
        result.Status.Should().Be(KifaActionStatus.Error);
        result.Message.Should().Contain(nameof(VirtualLinkAlreadyExistsException))
            .And.Contain("existing_item => existing_item");

        // Atomic: neither existing_item, free_alias, nor root_conflict should be modified/written.
        var existing = directClient.Get("existing_item")!;
        existing.RealId.Should().Be("existing_item");
        existing.Data.Should().Be("keep me");
        directClient.Get("free_alias").Should().BeNull();
        directClient.Get("root_conflict").Should().BeNull();

        // Virtual links must not include the canonical item's own ID.
        var selfResult = directClient.Set(new TestDataModelWithDirectVirtualLinks {
            Id = "self_root",
            Data = "self data",
            DirectVirtualLinks = ["self_root", "other_alias"]
        });
        selfResult.Status.Should().Be(KifaActionStatus.Error);
        selfResult.Message.Should().Contain(nameof(VirtualLinkAlreadyExistsException))
            .And.Contain("self_root")
            .And.Contain("canonical ID");
        directClient.Get("self_root").Should().BeNull();
        directClient.Get("other_alias").Should().BeNull();
    }

    [Fact]
    public void DeleteDirectVirtualLinkRejectedAndDeletingTargetRemovesIt() {
        directClient.Set(new TestDataModelWithDirectVirtualLinks {
            Id = "root_del",
            Data = "del data",
            DirectVirtualLinks = ["del_alias"]
        }).Status.Should().Be(KifaActionStatus.OK);

        var deleteLinkResult = directClient.Delete("del_alias");
        deleteLinkResult.Status.Should().Be(KifaActionStatus.BadRequest);
        deleteLinkResult.Message.Should().Contain("root_del");
        directClient.Get("del_alias")!.RealId.Should().Be("root_del");

        directClient.Delete("root_del").Status.Should().Be(KifaActionStatus.OK);
        directClient.Get("root_del").Should().BeNull();
        directClient.Get("del_alias").Should().BeNull();
        directClient.Get("/$/del data").Should().BeNull();
    }

    [Fact]
    public void DataIsLinkedExceptionPipesInputAndResolvesFirstClassVirtualLinkOnFirstGet() {
        TestDataModelWithDirectVirtualLinks.Redirects.Clear();
        TestDataModelWithDirectVirtualLinks.RemoteFetchCount = 0;
        try {
            TestDataModelWithDirectVirtualLinks.Redirects["alias_2"] =
                ("canonical_root", "piped_data|alias_1,alias_2");

            // First Get("alias_2") before canonical_root exists pipes Input to canonical_root
            // (no second remote fetch), writes virtual links, and returns alias_2 immediately.
            var alias2 = directClient.Get("alias_2");
            alias2.Should().NotBeNull();
            alias2!.Id.Should().Be("alias_2");
            alias2.RealId.Should().Be("canonical_root");
            alias2.Data.Should().Be("piped_data");
            alias2.IsVirtualLink().Should().BeTrue();
            TestDataModelWithDirectVirtualLinks.RemoteFetchCount.Should().Be(1);

            var alias1 = directClient.Get("alias_1");
            alias1.Should().NotBeNull();
            alias1!.RealId.Should().Be("canonical_root");
            alias1.IsVirtualLink().Should().BeTrue();

            // Redirect for an ID not present in canonical_root's VirtualLinks must not create a manual link.
            TestDataModelWithDirectVirtualLinks.Redirects["stray_alias"] = ("canonical_root", null);
            directClient.Get("stray_alias").Should().BeNull();
            directClient.Get("canonical_root")!.Metadata!.Linking!.Links.Should().BeNull();
        } finally {
            TestDataModelWithDirectVirtualLinks.Redirects.Clear();
            TestDataModelWithDirectVirtualLinks.RemoteFetchCount = 0;
        }
    }

    public void Dispose() {
        if (Directory.Exists(folder)) {
            Directory.Delete(folder, true);
        }
    }
}
