using System.Text.Json.Serialization;

namespace FilterPhone.Core.Store;

[JsonConverter(typeof(JsonStringEnumConverter<StoreState>))]
public enum StoreState
{
    Available,
    Waiting,
    Downloading,
    Installing,
    Installed,
    UpdateAvailable,
}

/// <summary>One entry as it is on this PC now. <paramref name="Problem"/>: why the last installation did not succeed.</summary>
public sealed record StoreItemStatus(string Id, StoreState State, double Progress = 0, string? Version = null, string? Problem = null);

/// <summary>Reasons an installation did not succeed (<see cref="StoreItemStatus.Problem"/>).</summary>
public static class StoreProblems
{
    public const string Download = "download";
    public const string NotTrusted = "not_trusted";
    public const string Failed = "failed";
    public const string InUse = "in_use";
}

/// <summary>What the store shows; <paramref name="On"/> is false when the administrator turned it off.</summary>
public sealed record StoreStatus(bool On, IReadOnlyList<StoreItemStatus> Items);
