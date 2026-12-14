using System;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;

namespace Kifa.Service;

public interface Linkable<TSelf> where TSelf : class, Linkable<TSelf> {
    string? Id { get; }

    // Resolves a Link<TSelf> target by ID (either a top-level DataModel via Client.Get or an
    // embedded sub-model inside a parent DataModel, e.g. "{parentId}#{subId}").
    // Usage scope: intended for generic resolution via Link<TSelf> (Data / Refresh / Expand);
    // WithModelId<T> implements this explicitly so direct callers on top-level DataModel types
    // continue calling T.Client.Get(...).
    static abstract TSelf? GetTarget(string id, KifaDataOptions? options = null);
}

public class Link<TTarget> : JsonSerializable<Link<TTarget>>, IEquatable<Link<TTarget>>
    where TTarget : class, Linkable<TTarget> {
    public required string Id { get; init; }

    TTarget? data;

    // Kept separate from `data != null` so reading/setting Data in C# caches the target
    // without causing it to serialize as an expanded object unless Expand() was explicitly called.
    bool shouldExpand;

    public TTarget? Data {
        get => data ??= TTarget.GetTarget(Id);
        set => data = value;
    }

    public TTarget? Refresh(bool force = false) {
        if (force || data == null || data is DataModel model && model.NeedRefresh()) {
            data = TTarget.GetTarget(Id, force
                ? new() {
                    Refresh = true
                }
                : null);
        }

        return data;
    }

    public TTarget? Expand() {
        shouldExpand = true;
        return Data;
    }

    [return: NotNullIfNotNull(nameof(id))]
    public static implicit operator Link<TTarget>?(string? id)
        => id == null
            ? null
            : new Link<TTarget> {
                Id = id
            };

    [return: NotNullIfNotNull(nameof(data))]
    public static implicit operator Link<TTarget>?(TTarget? data)
        => data == null
            ? null
            : new Link<TTarget> {
                Id = data.Id.Checked(),
                Data = data
            };

    [return: NotNullIfNotNull(nameof(link))]
    public static implicit operator string?(Link<TTarget>? link) => link?.Id;

    public static implicit operator TTarget?(Link<TTarget>? link) => link?.Data;

    public string ToJson() => Id;

    // Falls back to Id when Data is null (e.g. target not found or upstream temporarily unreachable)
    // so the known ID is preserved without failing the parent request or emitting null in collections.
    public object ToExpandedJson() => shouldExpand ? (object?) Data ?? Id : Id;

    public static Link<TTarget>? ReadJson(JsonReader reader, JsonSerializer serializer)
        => reader.TokenType switch {
            JsonToken.Null => null,
            JsonToken.StartObject => serializer.Deserialize<TTarget>(reader),
            _ => reader.Value?.ToString()
        };

    public bool Equals(Link<TTarget>? other) {
        if (ReferenceEquals(null, other)) {
            return false;
        }

        if (ReferenceEquals(this, other)) {
            return true;
        }

        return Id == other.Id;
    }

    public override bool Equals(object? obj) {
        if (ReferenceEquals(null, obj)) {
            return false;
        }

        if (ReferenceEquals(this, obj)) {
            return true;
        }

        return obj.GetType() == GetType() && Equals((Link<TTarget>) obj);
    }

    public override int GetHashCode() => Id.GetHashCode();
}
