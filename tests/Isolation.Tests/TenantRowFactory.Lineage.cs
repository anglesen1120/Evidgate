namespace Isolation.Tests;

internal sealed partial class TenantRowFactory
{
    /// <summary>
    /// <c>checklist_item_lineage</c> names two checklist items and its CHECK forbids naming the same one twice; both
    /// item keys resolve from the org's one cached item, so the second key takes a sibling item of the same org.
    /// </summary>
    private async Task DistinguishLineageItemsAsync(
        Guid org,
        Dictionary<string, object> values,
        CancellationToken cancellationToken)
    {
        if (!Equals(values.GetValueOrDefault("from_item_id"), values.GetValueOrDefault("to_item_id")))
        {
            return;
        }

        var sibling = await CreateBesideCacheAsync("public.checklist_item", org, cancellationToken);
        values["to_item_id"] = sibling.Values[TenantFkScan.TenantKeyColumn];
    }
}
