using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Kifa.Service;
using Xunit;

namespace Kifa.Web.Api.Tests;

public class FlatIdTestModel : DataModel, WithModelId<FlatIdTestModel> {
    public static string ModelId => "flat_items";

    public static Language? DefaultLanguage => Language.English;

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public string? Note { get; set; }

    [ExternalProperty("html")]
    public string? Html { get; set; }

    public string? VirtualLinkId { get; set; }

    public override SortedSet<string> GetVirtualLinks()
        => VirtualLinkId != null ? [VirtualLinkId] : [];
}

public class HierarchicalIdTestModel : DataModel, WithModelId<HierarchicalIdTestModel> {
    public static string ModelId => "hierarchical_items";

    public static bool HasHierarchicalIds => true;

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public string? Note { get; set; }
}

public class HierarchicalIdsTests : IDisposable {
    readonly string folder;
    readonly KifaServiceJsonClient<FlatIdTestModel> flatClient = new();
    readonly KifaServiceJsonClient<HierarchicalIdTestModel> hierarchicalClient = new();

    public HierarchicalIdsTests() {
        folder = $"{Path.GetTempPath()}/{nameof(HierarchicalIdsTests)}_{Guid.NewGuid():N}";
        flatClient.DataFolder = folder;
        hierarchicalClient.DataFolder = folder;
    }

    [Fact]
    public void FlatModelNormalizesSlashInFilenameAndExternalProperty() {
        flatClient.Set(new FlatIdTestModel {
            Id = "08/15",
            Note = "standard",
            Html = "<main>08/15</main>"
        }).IsAcceptable.Should().BeTrue();

        flatClient.Set(new FlatIdTestModel {
            Id = "c/o",
            Note = "care of"
        }).IsAcceptable.Should().BeTrue();

        File.Exists($"{folder}/flat_items/08_15.json").Should().BeTrue();
        File.Exists($"{folder}/flat_items/08_15.html").Should().BeTrue();
        File.Exists($"{folder}/flat_items/c_o.json").Should().BeTrue();
        Directory.Exists($"{folder}/flat_items/08").Should().BeFalse();
        Directory.Exists($"{folder}/flat_items/c").Should().BeFalse();

        var fetched = flatClient.Get("08/15");
        fetched.Should().NotBeNull();
        fetched!.Id.Should().Be("08/15");
        fetched.Note.Should().Be("standard");
        fetched.Html.Should().Be("<main>08/15</main>");

        var listed = flatClient.List();
        listed.Keys.Should().Equal("08/15", "c/o");
        listed["08/15"].Note.Should().Be("standard");

        var singleListed = flatClient.List(folder: "08/15");
        singleListed.Keys.Should().Equal("08/15");

        flatClient.Update(new FlatIdTestModel {
            Id = "c/o",
            Note = "updated"
        }).IsAcceptable.Should().BeTrue();
        flatClient.Get("c/o")!.Note.Should().Be("updated");

        flatClient.Delete("08/15").IsAcceptable.Should().BeTrue();
        File.Exists($"{folder}/flat_items/08_15.json").Should().BeFalse();
        File.Exists($"{folder}/flat_items/08_15.html").Should().BeFalse();
    }

    [Fact]
    public void FlatModelPreservesVirtualLinksSubfolderAndTranslations() {
        flatClient.Set(new FlatIdTestModel {
            Id = "a/b",
            Note = "base",
            VirtualLinkId = "/$/foo/bar"
        }).IsAcceptable.Should().BeTrue();

        File.Exists($"{folder}/flat_items/$/foo_bar.json").Should().BeTrue();
        Directory.Exists($"{folder}/flat_items/$/foo").Should().BeFalse();

        flatClient.Set(new FlatIdTestModel {
            Id = "a/b.$zh",
            Note = "zh-note"
        }).IsAcceptable.Should().BeTrue();

        File.Exists($"{folder}/flat_items/a_b.$zh.json").Should().BeTrue();
        Directory.Exists($"{folder}/flat_items/a").Should().BeFalse();

        flatClient.List().Keys.Should().Equal("a/b");

        var viaVirtualLink = flatClient.Get("/$/foo/bar");
        viaVirtualLink.Should().NotBeNull();
        viaVirtualLink!.Id.Should().Be("/$/foo/bar");
        viaVirtualLink.Metadata!.Linking!.Target.Should().Be("a/b");

        var translated = flatClient.Get("a/b", new KifaDataOptions {
            Translated = Language.Chinese
        });
        translated.Should().NotBeNull();
        translated!.Note.Should().Be("zh-note");
    }

    [Fact]
    public void FlatModelFailsClosedOnCollisionAndMisplacedFile() {
        flatClient.Set(new FlatIdTestModel {
            Id = "a/b",
            Note = "original"
        }).IsAcceptable.Should().BeTrue();

        FluentActions.Invoking(() => flatClient.Get("a_b"))
            .Should().Throw<DataCorruptedException>();

        var setResult = flatClient.Set(new FlatIdTestModel {
            Id = "a_b",
            Note = "clobber"
        });
        setResult.Status.Should().Be(KifaActionStatus.Error);
        setResult.Message.Should().Contain(nameof(DataCorruptedException));

        var updateResult = flatClient.Update(new FlatIdTestModel {
            Id = "a_b",
            Note = "clobber"
        });
        updateResult.Status.Should().Be(KifaActionStatus.Error);
        updateResult.Message.Should().Contain(nameof(DataCorruptedException));

        FluentActions.Invoking(() => flatClient.Delete("a_b"))
            .Should().Throw<DataCorruptedException>();

        flatClient.Get("a/b")!.Note.Should().Be("original");

        // A file misplaced under nested a/b.json instead of flat a_b.json must fail List().
        var nestedDir = $"{folder}/flat_items/nested";
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText($"{nestedDir}/bad.json", "{\"id\":\"nested/bad\",\"note\":\"misplaced\"}\n");

        FluentActions.Invoking(() => flatClient.List())
            .Should().Throw<DataCorruptedException>();
    }

    [Fact]
    public void HierarchicalModelUsesNestedFoldersAndCoexistsWithUnderscoreId() {
        hierarchicalClient.Set(new HierarchicalIdTestModel {
            Id = "/sub/item",
            Note = "nested"
        }).IsAcceptable.Should().BeTrue();

        hierarchicalClient.Set(new HierarchicalIdTestModel {
            Id = "sub_item",
            Note = "flat"
        }).IsAcceptable.Should().BeTrue();

        File.Exists($"{folder}/hierarchical_items/sub/item.json").Should().BeTrue();
        File.Exists($"{folder}/hierarchical_items/sub_item.json").Should().BeTrue();

        var subListed = hierarchicalClient.List(folder: "sub");
        subListed.Keys.Should().Equal("/sub/item");
        subListed["/sub/item"].Note.Should().Be("nested");

        hierarchicalClient.Get("sub_item")!.Note.Should().Be("flat");

        hierarchicalClient.Delete("/sub/item").IsAcceptable.Should().BeTrue();
        File.Exists($"{folder}/hierarchical_items/sub/item.json").Should().BeFalse();
        hierarchicalClient.Get("sub_item")!.Note.Should().Be("flat");
    }

    public void Dispose() {
        if (Directory.Exists(folder)) {
            Directory.Delete(folder, recursive: true);
        }
    }
}
