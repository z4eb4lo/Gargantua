using System.Text.Json;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;

namespace Gargantua.Tests.Devour;

public class CleanupRequestTests : OnDisk
{
    static Finding Item(string name, Method method) => Of(method, new Target(name, false, 1, 1, 1, 0));
    readonly Finding _cache = Item("cache", Method.Delete);
    readonly Finding _setup = Item("setup", Method.Delete);
    readonly Finding _copy = Item("copy", Method.Quarantine);
    readonly Finding _advice = Item("advice", Method.Advice);
    readonly Finding _cold = Item("cold", Method.Squeeze);
    ScanResult Scan => new(Scanned, 1, 5, 0, [], [_cache, _setup, _copy, _advice, _cold]);

    [Fact]
    public void Mixed_request_round_trips_the_exact_UTC_instant_and_only_resolves_checked_items()
    {
        var wire = JsonSerializer.Serialize(new { scanAt = Scanned, ids = new[] { _copy.Id, _cache.Id }, deleteIds = new[] { _cache.Id } });
        var request = JsonSerializer.Deserialize<CleanupRequest>(wire, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        Assert.Equal([_cache, _copy], request.Resolve(Scan));
    }

    [Fact]
    public void Reversible_selection_needs_no_deletion()
    {
        var request = new CleanupRequest(Scanned, [_cold.Id, _copy.Id], []);
        Assert.Equal([_copy, _cold], request.Resolve(Scan));
    }

    [Fact]
    public void Another_scan_of_the_same_cache_has_the_same_id_but_no_consent()
    {
        var request = new CleanupRequest(Scanned.AddTicks(-1), [_cache.Id], [_cache.Id]);
        Assert.Throws<InvalidOperationException>(() => request.Resolve(Scan));
    }

    [Fact]
    public void Local_wall_time_is_not_the_UTC_scan_id()
    {
        var request = new CleanupRequest(DateTime.SpecifyKind(Scanned, DateTimeKind.Unspecified), [_cache.Id], [_cache.Id]);
        Assert.Throws<InvalidOperationException>(() => request.Resolve(Scan));
    }

    [Theory]
    [InlineData("old")]
    [InlineData("none")]
    [InlineData("partial")]
    [InlineData("extra")]
    [InlineData("wrong")]
    [InlineData("duplicate")]
    [InlineData("twice")]
    [InlineData("unknown")]
    [InlineData("advice")]
    [InlineData("empty")]
    [InlineData("missing")]
    public void A_bad_selection_blocks_the_whole_operation(string problem)
    {
        var request = new CleanupRequest(Scanned, [_cache.Id, _copy.Id], [_cache.Id]);
        request = problem switch
        {
            "old" => new(default, [_cache.Id], null),
            "none" => request with { DeleteIds = [] },
            "partial" => request with { Ids = [_cache.Id, _setup.Id] },
            "extra" => request with { DeleteIds = [_cache.Id, _setup.Id] },
            "wrong" => request with { DeleteIds = [_copy.Id] },
            "duplicate" => request with { Ids = [_cache.Id, _cache.Id] },
            "twice" => request with { DeleteIds = [_cache.Id, _cache.Id] },
            "unknown" => request with { Ids = [_cache.Id, "stale"] },
            "advice" => request with { Ids = [_cache.Id, _advice.Id] },
            "empty" => request with { Ids = [], DeleteIds = [] },
            "missing" => request with { DeleteIds = null },
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };
        Assert.Throws<InvalidOperationException>(() => request.Resolve(Scan));
    }

    [Fact]
    public void Two_findings_cannot_share_one_confirmation()
    {
        var request = new CleanupRequest(Scanned, [_cache.Id], [_cache.Id]);
        var duplicate = _setup with { Anchor = _cache.Anchor };
        Assert.Throws<InvalidOperationException>(() => request.Resolve(Scan with { Findings = [_cache, duplicate] }));
    }

    [Fact]
    public void Even_explicit_confirmation_cannot_delete_a_quarantine_candidate()
    {
        var request = new CleanupRequest(Scanned, [_copy.Id], [_copy.Id]);
        var mislabeled = _copy with { Tier = Tier.Orbit, Method = Method.Delete };
        Assert.Throws<InvalidOperationException>(() => request.Resolve(Scan with { Findings = [mislabeled] }));
    }
}
