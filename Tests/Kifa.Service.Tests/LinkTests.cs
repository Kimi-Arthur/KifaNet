using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Kifa.Service.Tests;

public class LinkTests {
    string serializedExpanded =
        "{\"id\":\"id\",\"a_list\":[{\"id\":\"10\",\"my_value\":\"b\"},\"12\"],\"a_dict\":{\"very\":\"good\"},\"a_item\":\"15\"}";

    string serializedIdsOnly =
        "{\"id\":\"id\",\"a_list\":[\"10\",\"12\"],\"a_dict\":{\"very\":\"good\"},\"a_item\":\"15\"}";

    DataB data = new DataB {
        Id = "id",
        AList = new List<Link<DataA>> {
            new DataA {
                Id = "10",
                MyValue = "b"
            },
            "12"
        },
        AItem = "15",
        ADict = new Dictionary<string, Link<DataA>> {
            { "very", "good" }
        }
    };

    [Fact]
    public void LinkSerializationTest() {
        // Without Expand(), ToJson() serializes only IDs even when Data is populated in memory.
        Assert.Equal(serializedIdsOnly, data.ToJson());

        data.AList![0].Expand();
        Assert.Equal(serializedExpanded, data.ToJson());
        Assert.Equal(serializedIdsOnly, data.ToDataJson());
    }

    [Fact]
    public void LinkDeserializationTest() {
        var fromExpanded = serializedExpanded.FromJson<DataB>();
        Assert.Equal(data, fromExpanded);
        Assert.Equal("b", fromExpanded!.AList![0].Data?.MyValue);

        var fromIdsOnly = serializedIdsOnly.FromJson<DataB>();
        Assert.Equal(data, fromIdsOnly);
    }

    [Fact]
    public void LinkCloneTest() {
        data.AList![0].Expand();
        var cloned = data.Clone();
        Assert.Equal(data, cloned);
        Assert.Equal("b", cloned.AList![0].Data?.MyValue);
    }

    [Fact]
    public void LinkSharedReferenceSerializationTest() {
        var sharedA = new DataA {
            Id = "shared",
            MyValue = "val"
        };
        var dag = new DataB {
            Id = "dag",
            AList = [sharedA, sharedA]
        };
        dag.AList[0].Expand();
        dag.AList[1].Expand();
        Assert.Equal(
            "{\"id\":\"dag\",\"a_list\":[{\"id\":\"shared\",\"my_value\":\"val\"},{\"id\":\"shared\",\"my_value\":\"val\"}]}",
            dag.ToJson());
    }

    [Fact]
    public void SubModelLinkTest() {
        SubItem.Store["parent"] = [
            new SubItem {
                Id = "parent#1",
                Label = "first"
            }
        ];
        try {
            var holder = new Holder {
                Id = "holder",
                Sub = "parent#1"
            };
            Assert.Equal("first", holder.Sub!.Data?.Label);
            Assert.Equal("{\"id\":\"holder\",\"sub\":\"parent#1\"}", holder.ToJson());

            holder.Sub.Expand();
            Assert.Equal("{\"id\":\"holder\",\"sub\":{\"id\":\"parent#1\",\"label\":\"first\"}}",
                holder.ToJson());
            Assert.Equal("{\"id\":\"holder\",\"sub\":\"parent#1\"}", holder.ToDataJson());

            var roundTripped = holder.ToJson().FromJson<Holder>();
            Assert.NotNull(roundTripped?.Sub);
            Assert.Equal("parent#1", roundTripped!.Sub!.Id);
            Assert.Equal("first", roundTripped.Sub.Data?.Label);
        } finally {
            SubItem.Store.Clear();
        }
    }
}

class SubItem : Linkable<SubItem> {
    public static readonly Dictionary<string, List<SubItem>> Store = new();

    public string? Id { get; set; }
    public string? Label { get; set; }

    public static SubItem? GetTarget(string id, KifaDataOptions? options = null) {
        var parentId = id.Split('#', 2)[0];
        return Store.TryGetValue(parentId, out var items)
            ? items.FirstOrDefault(s => s.Id == id)
            : null;
    }
}

class Holder : DataModel, WithModelId<Holder> {
    public static string ModelId => "holders";

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public Link<SubItem>? Sub { get; set; }
}

class DataA : DataModel, WithModelId<DataA> {
    public static string ModelId => "as";

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public string? MyValue { get; set; }
}

class DataB : DataModel, WithModelId<DataB> {
    public static string ModelId => "bs";

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public List<Link<DataA>>? AList { get; set; }
    public Dictionary<string, Link<DataA>> ADict { get; set; }
    public Link<DataA>? AItem { get; set; }
    public Link<DataB>? BItem { get; set; }
}
