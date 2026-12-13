using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace Soneca;

public partial class TikTokShopView : UserControl
{
    private const string CallbackAddress = "https://artho-auth.printpb.com.br/tiktok/callback";
    private const string PartnerCenterAddress = "https://partner.tiktokshop.com/home";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private sealed record AccountOption(string? Id, string Label);
    private sealed record WeekOption(TikTokSalesWeek Week, string Label);
    private TikTokAffiliateOrder[] sampleOrders = [];

    public TikTokShopView() => InitializeComponent();

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (Preview.Visibility == Visibility.Visible)
        {
            Preview.Visibility = Visibility.Collapsed;
            PreviewButton.Content = "Ver demonstração";
            return;
        }

        var today = TikTokShopDashboard.SalesDate(DateTimeOffset.UtcNow);
        var current = TikTokSalesWeek.From(today);
        var previous = new TikTokSalesWeek(current.Start.AddDays(-7));
        sampleOrders = TikTokShopDashboard.SampleOrders(today);
        var accounts = sampleOrders.Select(order => new AccountOption(order.AccountId, order.AccountName)).Distinct();
        WeekFilter.ItemsSource = new[] { WeekLabel(current, "Esta semana"), WeekLabel(previous, "Semana passada") };
        AccountFilter.ItemsSource = accounts.Prepend(new AccountOption(null, "Todas as contas")).ToArray();
        WeekFilter.SelectedIndex = 0;
        AccountFilter.SelectedIndex = 0;
        Preview.Visibility = Visibility.Visible;
        PreviewButton.Content = "Ocultar demonstração";
    }

    private static WeekOption WeekLabel(TikTokSalesWeek week, string label) =>
        new(week, $"{label} · {week.Start:dd/MM} a {week.EndExclusive.AddDays(-1):dd/MM}");

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (WeekFilter?.SelectedItem is not WeekOption week || AccountFilter?.SelectedItem is not AccountOption account)
            return;

        var summary = TikTokShopDashboard.Summarize(sampleOrders, week.Week, account.Id);
        OrdersTotal.Text = summary.Orders.Count.ToString();
        SalesTotal.Text = TikTokShopDashboard.FormatAmount(summary.Sales);
        EstimatedTotal.Text = TikTokShopDashboard.FormatAmount(summary.EstimatedCommission);
        SettledTotal.Text = TikTokShopDashboard.FormatAmount(summary.SettledCommission);
        OrderList.ItemsSource = summary.Orders;
        EmptyOrders.Visibility = summary.Orders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Check_Click(object sender, RoutedEventArgs e) => await CheckAddressAsync();

    private async Task CheckAddressAsync()
    {
        CheckButton.IsEnabled = false;
        CallbackStatus.Text = "Consultando o endereço de autorização…";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, CallbackAddress);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            CallbackStatus.Text = response.IsSuccessStatusCode
                ? "Endereço de autorização disponível por HTTPS."
                : "O endereço de autorização está indisponível no momento.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            CallbackStatus.Text = "Não foi possível acessar o endereço de autorização.";
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private void PartnerCenter_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(PartnerCenterAddress) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            CallbackStatus.Text = "Não foi possível abrir o Partner Center no navegador.";
        }
    }
}
