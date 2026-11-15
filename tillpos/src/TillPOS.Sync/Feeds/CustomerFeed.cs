using System.Text.Json;
using TillPOS.Core.Customers;
using TillPOS.Data;
using TillPOS.Erp;
using TillPOS.Erp.Mapping;

namespace TillPOS.Sync.Feeds;

/// <summary>ERPNext's customers, downloaded incrementally (by modified) like items. A disabled customer is removed from the
/// till. The loyalty member number comes from the add-on's field <c>loyalty_member_no</c>; while ERPNext does not have it (the
/// add-on is not installed), the list is downloaded without it and the next try is an hour later.</summary>
public sealed class CustomerFeed(SyncContext ctx, CustomerStore customers, Func<DateTimeOffset> now) : ISyncFeed, INotingFeed
{
    public const string MemberField = "loyalty_member_no";
    private static readonly string[] Fields = ["customer_name", "mobile_no", "customer_group", "disabled"];
    private DateTimeOffset memberFieldRetryAt = DateTimeOffset.MinValue;

    public string Name => "Customer";

    public string? LastNote { get; private set; }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        LastNote = null;
        if (now() >= memberFieldRetryAt)
        {
            try
            {
                return await PullAsync([.. Fields, MemberField], ct);
            }
            catch (ErpException ex) when (ex.Message.Contains(MemberField, StringComparison.OrdinalIgnoreCase))
            {
                memberFieldRetryAt = now().AddHours(1);
            }
        }
        LastNote = "Loyalty member numbers are not in ERPNext yet";
        return await PullAsync(Fields, ct);
    }

    private async Task<int> PullAsync(IReadOnlyList<string> fields, CancellationToken ct)
    {
        var rows = 0;
        await ctx.Pager.PullAsync("Customer", "Customer", fields, [], page =>
        {
            // The last row of a customer on the page wins (rows come oldest change first).
            var latest = new Dictionary<string, TillCustomer?>();
            foreach (var row in page)
            {
                rows++;
                latest[row.Str("name")] = Map(row);
            }
            foreach (var (name, customer) in latest)
                if (customer is null) customers.Delete(name);
            customers.Upsert(latest.Values.OfType<TillCustomer>());
            return Task.CompletedTask;
        }, ct: ct);
        return rows;
    }

    /// <summary>The customer, or null for a disabled one.</summary>
    public static TillCustomer? Map(JsonElement row) => row.Bool("disabled")
        ? null
        : new TillCustomer(row.Str("name"), row.StrOrNull("customer_name") ?? row.Str("name"), row.StrOrNull("mobile_no"),
            row.StrOrNull(MemberField), row.StrOrNull("customer_group"));
}
