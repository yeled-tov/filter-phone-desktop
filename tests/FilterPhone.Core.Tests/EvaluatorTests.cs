using FilterPhone.Core.Status;

namespace FilterPhone.Core.Tests;

public class EvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private static Dictionary<string, LayerCheck> AllOk(DateTimeOffset? at = null) =>
        Layers.All.ToDictionary(l => l, l => new LayerCheck(l, CheckState.Ok, "ok", at ?? Now));

    private static EvaluationContext Ctx(bool enrolled = true, string status = "active") => new(enrolled, status, Now);

    private static OverallState With(string layer, CheckState state, string code = "x")
    {
        var checks = AllOk();
        checks[layer] = new LayerCheck(layer, state, code, Now);
        return ProtectionEvaluator.Evaluate(checks, Ctx());
    }

    [Fact]
    public void Protected_only_when_every_layer_is_verified() =>
        Assert.Equal(OverallState.Protected, ProtectionEvaluator.Evaluate(AllOk(), Ctx()));

    [Fact]
    public void Not_enrolled_and_inactive_devices()
    {
        Assert.Equal(OverallState.NotEnrolled, ProtectionEvaluator.Evaluate(AllOk(), Ctx(enrolled: false)));
        Assert.Equal(OverallState.DeviceInactive, ProtectionEvaluator.Evaluate(AllOk(), Ctx(status: "disabled")));
    }

    [Fact]
    public void Nothing_verified_yet_is_not_protection() =>
        Assert.Equal(OverallState.Connecting, ProtectionEvaluator.Evaluate(Layers.All.ToDictionary(l => l, LayerCheck.Unknown), Ctx()));

    [Theory]
    [InlineData(Layers.SecureDns, CheckState.Failed, OverallState.FilteringTestFailed)]
    [InlineData(Layers.ChromeExtension, CheckState.Failed, OverallState.FilteringTestFailed)]
    [InlineData(Layers.ChromeOnly, CheckState.Failed, OverallState.AdminActionRequired)]
    [InlineData(Layers.ChromePolicy, CheckState.Failed, OverallState.AdminActionRequired)]
    [InlineData(Layers.SecureDns, CheckState.Pending, OverallState.Connecting)]
    [InlineData(Layers.ChromeExtension, CheckState.Pending, OverallState.Connecting)]
    [InlineData(Layers.ChromePolicy, CheckState.Pending, OverallState.Connecting)]
    [InlineData(Layers.ChromeOnly, CheckState.Pending, OverallState.Connecting)]
    public void One_layer_that_is_not_in_place_is_not_protection(string layer, CheckState state, OverallState expected) =>
        Assert.Equal(expected, With(layer, state));

    [Fact]
    public void An_unreachable_filtering_dns_means_server_unavailable() =>
        Assert.Equal(OverallState.ServerUnavailable, With(Layers.SecureDns, CheckState.Pending, "unreachable"));

    [Fact]
    public void Chrome_only_unsupported_is_shown_as_a_limitation()
    {
        Assert.Equal(OverallState.ProtectedWithLimitations, With(Layers.ChromeOnly, CheckState.Unsupported));
        Assert.Equal(OverallState.AdminActionRequired, With(Layers.ChromeOnly, CheckState.Failed));
    }

    [Fact]
    public void Store_block_is_verified_like_the_browser_restriction()
    {
        Assert.Equal(OverallState.ProtectedWithLimitations, With(Layers.StoreBlock, CheckState.Unsupported));
        Assert.Equal(OverallState.AdminActionRequired, With(Layers.StoreBlock, CheckState.Failed));
        Assert.Equal(OverallState.Connecting, With(Layers.StoreBlock, CheckState.Pending));
        var checks = AllOk();
        checks[Layers.StoreBlock] = new LayerCheck(Layers.StoreBlock, CheckState.Unknown, "not_checked", null);
        Assert.NotEqual(OverallState.Protected, ProtectionEvaluator.Evaluate(checks, Ctx()));
    }

    [Fact]
    public void Stale_verification_is_not_proof() =>
        Assert.Equal(OverallState.Connecting,
            ProtectionEvaluator.Evaluate(AllOk(Now - TimeSpan.FromHours(3)), Ctx()));
}
