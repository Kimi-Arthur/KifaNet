using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Kifa.Service;

namespace Kifa.Web.Api;

public class FixOptions {
    // Fields to merge content. Currently only IDictionary is supported.
    public HashSet<string> FieldsToMerge { get; set; } = new();

    // Clear Metadata.Version and Metadata.LastRefreshed on non-fillable (RefreshIntervals.None) models.
    public bool ClearRefreshMetadata { get; set; }
}

public partial class KifaServiceJsonClient<TDataModel> {
    public KifaActionResult FixLinks(FixOptions? options) {
        var properties =
            typeof(TDataModel).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        options ??= new FixOptions();
        var overallResult = new KifaBatchActionResult();
        foreach (var item in List().Values) {
            if (item.Metadata?.Linking?.Target != null) {
                continue;
            }

            var changes = new List<string>();
            var itemResult = KifaActionResult.FromAction(() => {
                var clearedRefreshMetadata = false;
                if (options.ClearRefreshMetadata &&
                    item.RefreshInterval == RefreshIntervals.None &&
                    item.Metadata != null &&
                    (item.Metadata.Version != null || item.Metadata.LastRefreshed != null)) {
                    item.Metadata.Version = null;
                    item.Metadata.LastRefreshed = null;
                    clearedRefreshMetadata = true;
                }

                try {
                    var (targetRewritten, addedLinks, removedLinks) =
                        WriteTarget(item, checkAllLinks: true, onlyIfChanged: true);
                    if (clearedRefreshMetadata) {
                        changes.Add("Cleared refresh metadata");
                    }

                    if (addedLinks.Count > 0) {
                        changes.Add($"Created virtual link(s): {string.Join(", ", addedLinks)}");
                    }

                    if (removedLinks.Count > 0) {
                        changes.Add($"Removed virtual link(s): {string.Join(", ", removedLinks)}");
                    }

                    if (targetRewritten && changes.Count == 0) {
                        changes.Add("Rewrote JSON");
                    }
                } catch (VirtualLinkAlreadyExistsException ex) {
                    Logger.Debug(ex,
                        $"Item {item.Id} ({item.RealId})'s virtual link is already linked.");
                    var virtualLinks = item.GetVirtualLinks();
                    var targetItem = virtualLinks.Select(v => Get(v))
                        .FirstOrDefault(v => v != null).Checked();
                    foreach (var virtualLink in virtualLinks) {
                        var nextItem = Get(virtualLink);
                        if (nextItem != null && targetItem.RealId != nextItem.RealId) {
                            throw new DataCorruptedException(
                                $"Virtually linked items should point to the same item {targetItem.RealId} != {nextItem.RealId}.");
                        }
                    }

                    Logger.Debug(
                        $"Trying to merge {item.RealId} with {targetItem.RealId} due to {virtualLinks.First()}");

                    foreach (var property in properties.Where(p => p.CanWrite)) {
                        switch (property.Name) {
                            case "Id":
                                continue;
                            case "Metadata": {
                                    var newMetadata =
                                        (property.GetValue(item) as DataMetadata).Checked();
                                    var oldMetadata = (property.GetValue(targetItem) as DataMetadata)
                                        .Checked();
                                    oldMetadata.Linking.Checked().Links ??= new SortedSet<string>();
                                    oldMetadata.Linking.Checked().Links.Checked().Add(item.Id);
                                    if (newMetadata.Linking?.Links?.Count > 0) {
                                        foreach (var link in newMetadata.Linking.Checked().Links
                                                     .Checked()) {
                                            oldMetadata.Linking.Checked().Links.Checked().Add(link);
                                        }
                                    }

                                    continue;
                                }
                        }

                        var newValue = property.GetValue(item);
                        var oldValue = property.GetValue(targetItem);

                        if (newValue.ToJson() == oldValue.ToJson()) {
                            continue;
                        }

                        if (options.FieldsToMerge.Contains(property.Name) &&
                            property.PropertyType is {
                                IsGenericType: true
                            } && property.PropertyType.GetInterface(typeof(IDictionary<,>).Name) !=
                            null) {
                            var oldItems = oldValue as IDictionary;
                            var newItems = newValue as IDictionary;
                            if (oldItems == null || newItems == null) {
                                Logger.Trace(
                                    $"{oldItems} or {newItems} is null. Directly set the other one.");
                                property.SetValue(targetItem, oldItems ?? newItems);
                                continue;
                            }

                            Logger.Trace($"Merging {oldItems.ToJson()} with {newItems.ToJson()}");

                            foreach (DictionaryEntry newItem in newItems) {
                                if (newItem.Value != null || !oldItems.Contains(newItem.Key)) {
                                    oldItems[newItem.Key] = newItem.Value;
                                }
                            }

                            Logger.Trace($"Result is {oldItems.ToJson()}");

                            continue;
                        }

                        throw new VirtualLinkAlreadyExistsException(
                            $"{item.RealId} and {targetItem.RealId} have conflicting values for {property.Name}: {newValue} vs {oldValue}");
                    }

                    if (options.ClearRefreshMetadata &&
                        targetItem.RefreshInterval == RefreshIntervals.None &&
                        targetItem.Metadata != null) {
                        targetItem.Metadata.Version = null;
                        targetItem.Metadata.LastRefreshed = null;
                    }

                    WriteTarget(targetItem, checkAllLinks: true, onlyIfChanged: true);

                    Write(new TDataModel {
                        Id = item.Id,
                        Metadata = new DataMetadata {
                            Linking = new LinkingMetadata {
                                Target = targetItem.RealId
                            }
                        }
                    });
                    changes.Add($"Merged into {targetItem.RealId}");
                }
            });

            if (itemResult.Status != KifaActionStatus.OK) {
                overallResult.Add(item.Id, itemResult);
            } else if (changes.Count > 0) {
                itemResult.Message = string.Join("; ", changes);
                overallResult.Add(item.Id, itemResult);
            }
        }

        return overallResult;
    }
}
