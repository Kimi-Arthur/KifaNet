using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Kifa.Service;
using Xunit;

namespace Kifa.Web.Api.Tests;

public class RecoveryItem {
    public string? Text { get; set; }
    public string? Note { get; set; }
}

public class RecoveryFillDataModel : DataModel, WithModelId<RecoveryFillDataModel> {
    public static string ModelId => "recovery_fills";

    public static KifaServiceClient<RecoveryFillDataModel> Client { get; set; } =
        new KifaServiceRestClient<RecoveryFillDataModel>();

    public string? RequiredKey { get; set; }
    public List<RecoveryItem> Items { get; set; } = [];

    public override TimeSpan? RefreshInterval => RefreshIntervals.Year;

    public override void Fill(FillContext context) {
        if (string.IsNullOrEmpty(RequiredKey)) {
            throw new FailedToFillException($"RequiredKey is missing for {Id}.");
        }

        Items = [
            new RecoveryItem {
                Text = RequiredKey,
                Note = "refreshed"
            }
        ];
    }
}

public class NonFillableRecoveryModel : DataModel, WithModelId<NonFillableRecoveryModel> {
    public static string ModelId => "non_fillable_recovery";

    public static KifaServiceClient<NonFillableRecoveryModel> Client { get; set; } =
        new KifaServiceRestClient<NonFillableRecoveryModel>();

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    public List<RecoveryItem> Items { get; set; } = [];
}

public class DeserializeRecoveryTests : IDisposable {
    readonly string folder;
    readonly KifaServiceJsonClient<RecoveryFillDataModel> client = new();
    readonly KifaServiceJsonClient<NonFillableRecoveryModel> nonFillableClient = new();

    public DeserializeRecoveryTests() {
        folder =
            $"{Path.GetTempPath()}/{nameof(DeserializeRecoveryTests)}_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}";
        client.DataFolder = folder;
        nonFillableClient.DataFolder = folder;
        RecoveryFillDataModel.Client = client;
        NonFillableRecoveryModel.Client = nonFillableClient;
    }

    public void Dispose() {
        if (Directory.Exists(folder)) {
            Directory.Delete(folder, recursive: true);
        }
    }

    string WriteRawJson(string modelId, string id, string json) {
        var path = Path.Combine(folder, modelId, $"{id}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void IncompatibleDerivedFieldTriggersSelfHealingRefreshPreservingInputsAndMetadata() {
        var id = "item1";
        var recentVersion = new DataVersion(DateTimeOffset.UtcNow).ToString();
        var path = WriteRawJson(RecoveryFillDataModel.ModelId, id, $$"""
            {
              "$metadata": {
                "version": "{{recentVersion}}",
                "decisions": {
                  "SomeDecision": {
                    "inputs": { "a": "1" },
                    "value": "picked"
                  }
                }
              },
              "id": "{{id}}",
              "required_key": "Pb",
              "items": ["Pb"]
            }
            """);

        var result = client.Get(id);

        result.Should().NotBeNull();
        result!.RequiredKey.Should().Be("Pb");
        result.Items.Should().ContainSingle();
        result.Items[0].Text.Should().Be("Pb");
        result.Items[0].Note.Should().Be("refreshed");
        result.Metadata?.Decisions.Should().ContainKey("SomeDecision");

        var rewritten = File.ReadAllText(path);
        rewritten.Should().Contain("\"note\": \"refreshed\"");
        rewritten.Should().NotContain("\"Pb\"]");
    }

    [Fact]
    public void IncompatibleRequiredInputFieldFailsFillAndLeavesDiskUntouched() {
        var id = "item_bad_input";
        var recentVersion = new DataVersion(DateTimeOffset.UtcNow).ToString();
        var originalJson = $$"""
            {
              "$metadata": {
                "version": "{{recentVersion}}"
              },
              "id": "{{id}}",
              "required_key": { "nested": "object" },
              "items": []
            }
            """;
        var path = WriteRawJson(RecoveryFillDataModel.ModelId, id, originalJson);

        var result = client.Get(id);

        result.Should().BeNull();
        File.ReadAllText(path).Should().Be(originalJson);
    }

    [Fact]
    public void CorruptedMetadataIsNotSkippedAndLeavesDiskUntouched() {
        var id = "item_bad_meta";
        var originalJson = $$"""
            {
              "$metadata": {
                "linking": "not-an-object"
              },
              "id": "{{id}}",
              "required_key": "Pb",
              "items": ["Pb"]
            }
            """;
        var path = WriteRawJson(RecoveryFillDataModel.ModelId, id, originalJson);

        var result = client.Get(id);

        result.Should().BeNull();
        File.ReadAllText(path).Should().Be(originalJson);
    }

    [Fact]
    public void IncompatibleDerivedMetadataFieldTriggersSelfHealingRefresh() {
        var id = "item_bad_fill_errors";
        var recentVersion = new DataVersion(DateTimeOffset.UtcNow).ToString();
        var path = WriteRawJson(RecoveryFillDataModel.ModelId, id, $$"""
            {
              "$metadata": {
                "version": "{{recentVersion}}",
                "fill_errors": ["legacy string error"],
                "decisions": {
                  "KeptDecision": {
                    "inputs": { "k": "v" },
                    "value": "ok"
                  }
                }
              },
              "id": "{{id}}",
              "required_key": "Au",
              "items": []
            }
            """);

        var result = client.Get(id);

        result.Should().NotBeNull();
        result!.Items.Should().ContainSingle();
        result.Items[0].Text.Should().Be("Au");
        result.Metadata?.Decisions.Should().ContainKey("KeptDecision");
        result.Metadata?.FillErrors.Should().BeNullOrEmpty();
        File.ReadAllText(path).Should().NotContain("legacy string error");
    }

    [Fact]
    public void NonFillableModelDoesNotRecoverAndLeavesDiskUntouched() {
        var id = "non_fillable";
        var originalJson = $$"""
            {
              "id": "{{id}}",
              "items": ["Pb"]
            }
            """;
        var path = WriteRawJson(NonFillableRecoveryModel.ModelId, id, originalJson);

        var result = nonFillableClient.Get(id);

        result.Should().BeNull();
        File.ReadAllText(path).Should().Be(originalJson);
    }

    [Fact]
    public void IncompatibleFieldOnLinkTargetRecoversTargetAndPreservesLinks() {
        var targetId = "target1";
        var aliasId = "alias1";
        var recentVersion = new DataVersion(DateTimeOffset.UtcNow).ToString();
        WriteRawJson(RecoveryFillDataModel.ModelId, targetId, $$"""
            {
              "$metadata": {
                "version": "{{recentVersion}}",
                "linking": {
                  "links": ["{{aliasId}}"]
                }
              },
              "id": "{{targetId}}",
              "required_key": "M",
              "items": ["M"]
            }
            """);
        WriteRawJson(RecoveryFillDataModel.ModelId, aliasId, $$"""
            {
              "$metadata": {
                "linking": {
                  "target": "{{targetId}}"
                }
              },
              "id": "{{aliasId}}"
            }
            """);

        var result = client.Get(aliasId);

        result.Should().NotBeNull();
        result!.Id.Should().Be(aliasId);
        result.Metadata?.Linking?.Target.Should().Be(targetId);
        result.Metadata?.Linking?.Links.Should().Contain(aliasId);
        result.Items.Should().ContainSingle();
        result.Items[0].Text.Should().Be("M");
        result.Items[0].Note.Should().Be("refreshed");
    }
}
