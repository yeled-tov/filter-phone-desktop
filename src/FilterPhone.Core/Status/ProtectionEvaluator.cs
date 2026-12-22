namespace FilterPhone.Core.Status;

/// <summary>Inputs that are not layer checks but influence the overall state.</summary>
public sealed record EvaluationContext(bool Enrolled, string? ServerStatus, DateTimeOffset Now)
{
    /// <summary>"pending" / "rejected" while a registration waits for the administrator; otherwise null.</summary>
    public string? Registration { get; init; }
}

/// <summary>
/// Turns independent layer checks into one honest overall state. "Protected" is returned only when sites (the
/// filtering DNS in Chrome) and pictures (the filter inside Chrome) are both proven, the proof is fresh, and Chrome
/// is the only browser — another browser would have neither.
/// </summary>
public static class ProtectionEvaluator
{
    /// <summary>Verification results older than this no longer count as proof.</summary>
    public static readonly TimeSpan MaxVerificationAge = TimeSpan.FromHours(2);

    /// <summary>Layers proven by periodic checks; their results expire.</summary>
    private static readonly HashSet<string> PeriodicLayers =
        [Layers.SecureDns, Layers.ChromeExtension, Layers.ChromeOnly, Layers.StoreBlock];

    public static OverallState Evaluate(IReadOnlyDictionary<string, LayerCheck> checks, EvaluationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(ctx);
        LayerCheck Get(string layer) => checks.TryGetValue(layer, out var c) ? c : LayerCheck.Unknown(layer);
        CheckState Fresh(string layer)
        {
            var c = Get(layer);
            return c.State == CheckState.Ok && PeriodicLayers.Contains(layer)
                && (c.CheckedAt is null || ctx.Now - c.CheckedAt > MaxVerificationAge) ? CheckState.Pending : c.State;
        }

        if (!ctx.Enrolled)
        {
            return ctx.Registration switch
            {
                "pending" => OverallState.AwaitingApproval,
                "rejected" => OverallState.RegistrationRejected,
                _ => OverallState.NotEnrolled,
            };
        }
        if (ctx.ServerStatus is { Length: > 0 } s && s != "active")
        {
            return OverallState.DeviceInactive;
        }

        var dns = Fresh(Layers.SecureDns);
        var extension = Fresh(Layers.ChromeExtension);
        if (dns == CheckState.Failed || extension == CheckState.Failed)
        {
            return OverallState.FilteringTestFailed;
        }
        if (Get(Layers.ChromeOnly).State == CheckState.Failed || Get(Layers.ChromePolicy).State == CheckState.Failed
            || Get(Layers.StoreBlock).State == CheckState.Failed)
        {
            return OverallState.AdminActionRequired;
        }
        if (Get(Layers.SecureDns) is { State: CheckState.Pending, Code: "unreachable" })
        {
            return OverallState.ServerUnavailable;      // Chrome opens no site without an answer from the filtering DNS
        }
        if (dns != CheckState.Ok || extension != CheckState.Ok || Fresh(Layers.ChromePolicy) != CheckState.Ok)
        {
            return OverallState.Connecting;
        }

        // Each must be proven, or be a known limitation of this Windows edition.
        var device = new[] { Fresh(Layers.ChromeOnly), Fresh(Layers.StoreBlock) };
        return device.All(d => d == CheckState.Ok) ? OverallState.Protected
            : device.All(d => d is CheckState.Ok or CheckState.Unsupported) ? OverallState.ProtectedWithLimitations
            : OverallState.Connecting;
    }
}
