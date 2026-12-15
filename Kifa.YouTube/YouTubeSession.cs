using System;
using Kifa.Service;

namespace Kifa.YouTube;

public class YouTubeSession : DataModel, WithModelId<YouTubeSession> {
    public static string ModelId => "youtube/sessions";
    public static bool HasHierarchicalIds => true;

    public static KifaServiceClient<YouTubeSession> Client { get; set; } =
        new KifaServiceRestClient<YouTubeSession>();

    public override TimeSpan? RefreshInterval => RefreshIntervals.None;

    [ExternalProperty("cookies.txt")]
    public string? Cookies { get; set; }
}
