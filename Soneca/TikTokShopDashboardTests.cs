namespace Soneca;

internal static class TikTokShopDashboardTests
{
    internal static int Run()
    {
        var count = 0;
        void Assert(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException("TikTok Shop: " + description);
            count++;
        }

        var start = new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero);
        var date = new DateOnly(2026, 12, 7);
        var week = TikTokSalesWeek.From(date.AddDays(6));
        Assert(week.Start == date && week.EndExclusive == date.AddDays(7), "a semana vai de segunda a domingo");
        Assert(TikTokShopDashboard.SalesDate(start.AddSeconds(-1)) == date.AddDays(-1), "usa o dia em São Paulo");

        var first = new TikTokAffiliateOrder("one", "Conta 1", "100", start, start,
            TikTokOrderStatus.PendingSettlement, 45.10m, 4.01m, null);
        var second = first with { AccountId = "two", AccountName = "Conta 2", Status = TikTokOrderStatus.Settled,
            SalesAmount = 90m, EstimatedCommission = 14m, SettledCommission = 12m };
        var old = first with { OrderId = "old", CreatedAt = start.AddSeconds(-1) };
        var next = first with { OrderId = "next", CreatedAt = start.AddDays(7) };
        var cancelled = first with { OrderId = "cancelled", Status = TikTokOrderStatus.Refunded };
        var frozen = first with { OrderId = "frozen", Status = TikTokOrderStatus.Frozen };
        var duplicate = first with { UpdatedAt = start.AddSeconds(-1), SalesAmount = 55m };
        var summary = TikTokShopDashboard.Summarize([first, second, old, next, cancelled, duplicate, frozen], week, null);
        Assert(summary.Orders.Count == 4, "mantém os estados visíveis e usa a revisão mais recente por conta e pedido");
        Assert(summary.Sales == 135.10m, "exclui reembolsos e pedidos bloqueados do total exibido");
        Assert(summary.EstimatedCommission == 4.01m && summary.SettledCommission == 12m,
            "comissão liquidada e estimativa pendente são independentes");

        var oneAccount = TikTokShopDashboard.Summarize([first, second], week, "one");
        Assert(oneAccount.Orders.Count == 1 && oneAccount.Sales == 45.10m, "filtra pela identidade da conta");
        var incomplete = TikTokShopDashboard.Summarize([first with { SalesAmount = null }, second], week, null);
        Assert(incomplete.Sales is null, "um total incompleto aparece indisponível");
        var empty = TikTokShopDashboard.Summarize([], week, null);
        Assert(empty.Orders.Count == 0 && empty.Sales == 0m, "uma consulta concluída e vazia tem total zero");
        return count;
    }
}
