using System.Globalization;

namespace Soneca;

internal enum TikTokOrderStatus { AwaitingPayment, PendingSettlement, Settled, Refunded, Frozen }

// The authenticated backend can provide these normalized amounts after approval.
// SalesAmount is a BRL sales figure, separate from the commission base.
internal sealed record TikTokAffiliateOrder(string AccountId, string AccountName, string OrderId,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, TikTokOrderStatus Status,
    decimal? SalesAmount, decimal? EstimatedCommission, decimal? SettledCommission);

internal sealed record TikTokSalesWeek(DateOnly Start)
{
    internal DateOnly EndExclusive => Start.AddDays(7);

    internal static TikTokSalesWeek From(DateOnly date) => new(date.AddDays(-((int)date.DayOfWeek + 6) % 7));
}

internal sealed record TikTokOrderRow(string Account, string OrderId, string Day, string Status, string Sales);

internal sealed record TikTokSalesSummary(IReadOnlyList<TikTokOrderRow> Orders,
    decimal? Sales, decimal? EstimatedCommission, decimal? SettledCommission);

internal static class TikTokShopDashboard
{
    private static readonly TimeZoneInfo SalesTimeZone = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
    private static readonly CultureInfo CurrencyCulture = CultureInfo.GetCultureInfo("pt-BR");

    internal static DateOnly SalesDate(DateTimeOffset timestamp) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, SalesTimeZone).DateTime);

    internal static string FormatAmount(decimal? amount) => amount?.ToString("C", CurrencyCulture) ?? "—";

    internal static TikTokSalesSummary Summarize(IEnumerable<TikTokAffiliateOrder> snapshot,
        TikTokSalesWeek week, string? accountId)
    {
        var orders = snapshot
            .Where(order => accountId is null || order.AccountId == accountId)
            .GroupBy(order => (order.AccountId, order.OrderId))
            .Select(group => group.MaxBy(order => order.UpdatedAt)!)
            .Where(order => SalesDate(order.CreatedAt) >= week.Start && SalesDate(order.CreatedAt) < week.EndExclusive)
            .OrderByDescending(order => order.CreatedAt)
            .ToArray();

        var paid = orders.Where(order => order.Status is TikTokOrderStatus.PendingSettlement or TikTokOrderStatus.Settled);
        var waiting = orders.Where(order => order.Status == TikTokOrderStatus.PendingSettlement);
        var settled = orders.Where(order => order.Status == TikTokOrderStatus.Settled);
        var rows = orders.Select(order => new TikTokOrderRow(order.AccountName, order.OrderId,
            SalesDate(order.CreatedAt).ToString("dd/MM"), StatusLabel(order.Status),
            FormatAmount(order.Status is TikTokOrderStatus.PendingSettlement or TikTokOrderStatus.Settled
                ? order.SalesAmount : null))).ToArray();

        return new(rows, SumKnown(paid.Select(order => order.SalesAmount)),
            SumKnown(waiting.Select(order => order.EstimatedCommission)),
            SumKnown(settled.Select(order => order.SettledCommission)));
    }

    private static decimal? SumKnown(IEnumerable<decimal?> amounts) =>
        amounts.Aggregate((decimal?)0, (sum, amount) => sum + amount);

    private static string StatusLabel(TikTokOrderStatus status) => status switch
    {
        TikTokOrderStatus.AwaitingPayment => "Aguardando pagamento",
        TikTokOrderStatus.PendingSettlement => "A liquidar",
        TikTokOrderStatus.Settled => "Liquidado",
        TikTokOrderStatus.Refunded => "Reembolsado",
        TikTokOrderStatus.Frozen => "Comissão bloqueada",
        _ => "Indefinido"
    };

    internal static TikTokAffiliateOrder[] SampleOrders(DateOnly today)
    {
        var current = TikTokSalesWeek.From(today).Start;
        var previous = current.AddDays(-7);

        static TikTokAffiliateOrder Sample(string account, string id, DateOnly day, TikTokOrderStatus status,
            decimal? sales, decimal? estimated, decimal? settled)
        {
            var timestamp = new DateTimeOffset(day.ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero);
            return new(account, "Conta exemplo " + account, "DEMO-" + id, timestamp, timestamp, status,
                sales, estimated, settled);
        }

        return
        [
            Sample("1", "104", today, TikTokOrderStatus.PendingSettlement, 149.90m, 17.99m, null),
            Sample("2", "103", current, TikTokOrderStatus.Settled, 89.90m, 10.79m, 9.80m),
            Sample("1", "102", current, TikTokOrderStatus.Refunded, 119.90m, 14.39m, 0m),
            Sample("2", "101", previous.AddDays(5), TikTokOrderStatus.Settled, 199.90m, 23.99m, 23.99m),
            Sample("1", "100", previous.AddDays(3), TikTokOrderStatus.Settled, 109.90m, 13.19m, 13.19m)
        ];
    }
}
