using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Soneca;

public partial class MainWindow
{
    private readonly DispatcherTimer dashboardTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private bool dashboardActive;
    private bool samplingDashboard;

    private void ConfigureDashboard()
    {
        dashboardTimer.Tick += async (_, _) => await SampleDashboardAsync();
        Loaded += (_, _) => UpdateDashboardSampling();
        DiagnosticsPanel.IsVisibleChanged += (_, _) => UpdateDashboardSampling();
        IsVisibleChanged += (_, _) => UpdateDashboardSampling();
        HomePanel.IsVisibleChanged += (_, _) => UpdateDashboardSampling();
        DashboardContent.IsEnabledChanged += (_, _) => UpdateDashboardSampling();
        StateChanged += (_, _) => UpdateDashboardSampling();
        Closed += (_, _) =>
        {
            dashboardTimer.Stop();
            dashboardActive = false;
        };
    }

    private void UpdateDashboardSampling()
    {
        if (!IsLoaded || !IsVisible || (!HomePanel.IsVisible && !DiagnosticsPanel.IsVisible) || !DashboardContent.IsEnabled || WindowState == WindowState.Minimized)
        {
            dashboardTimer.Stop();
            dashboardActive = false;
            PerformanceStatus.Text = "Atualização pausada";
            return;
        }
        if (dashboardActive) return;
        dashboardActive = true;
        PerformanceStatus.Text = "Lendo o estado do PC…";
        dashboardTimer.Start();
        _ = SampleDashboardAsync();
    }

    private async Task SampleDashboardAsync()
    {
        if (samplingDashboard || !dashboardActive) return;
        samplingDashboard = true;
        try
        {
            var sample = await LiveDiagnostics.Shared.ReadAsync();
            if (!dashboardActive) return;
            RenderDashboard(sample.Pc);
            RenderDiagnostics(sample);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (dashboardActive) PerformanceStatus.Text = LiveTime.Text = "Aguardando nova leitura";
        }
        finally { samplingDashboard = false; }
    }

    private void RenderDashboard(PcPerformance reading)
    {
        var local = reading.Computer;
        ComputerNameLabel.Text = local.Name;
        ComputerDetailsLabel.Text = $"Windows · compilação {Environment.OSVersion.Version.Build}";
        UptimeValue.Text = local.Uptime.Days > 0
            ? $"Ligado há {local.Uptime.Days} d {local.Uptime.Hours} h"
            : $"Ligado há {local.Uptime.Hours} h {local.Uptime.Minutes} min";

        ProcessorDetails.Text = reading.ProcessorName ?? $"{local.ProcessorCount} processadores lógicos";
        ProcessorDetails.ToolTip = ProcessorDetails.Text;
        ProcessorScope.Text = reading.ProcessorGroups > 1 ? "Grupo de processadores atual" : $"{local.ProcessorCount} lógicos";
        SetGauge(ProcessorValue, ProcessorGauge, reading.ProcessorLoad);

        double? memoryLoad = local.TotalMemoryGb > 0 ? 100 * local.MemoryInUseGb / local.TotalMemoryGb : null;
        MemoryDetails.Text = memoryLoad.HasValue
            ? $"{Number(local.MemoryInUseGb)} de {Number(local.TotalMemoryGb)} GB em uso" : "Leitura indisponível";
        SetGauge(MemoryValue, MemoryGauge, memoryLoad);

        DiskLabel.Text = reading.Disk is { } volume ? $"Disco do Windows ({volume.Volume})" : "Disco do Windows";
        DiskDetails.Text = reading.Disk is { } disk
            ? $"{Number(disk.Free / 1073741824d)} GB livres de {Number(disk.Total / 1073741824d)} GB" : "Leitura indisponível";
        SetGauge(DiskValue, DiskGauge, reading.Disk is { } space ? 100d * space.Used / space.Total : null);

        NetworkDetails.Text = reading.Network;
        NetworkReceived.Text = reading.Traffic is { } traffic ? Rate(traffic.Received) : "—";
        NetworkSent.Text = reading.Traffic is { } outgoing ? Rate(outgoing.Sent) : "—";
        NetworkStatusLabel.Text = local.NetworkAvailable ? "Rede disponível" : "Rede indisponível";
        NetworkIndicator.Fill = (System.Windows.Media.Brush)FindResource(local.NetworkAvailable ? "Accent" : "Muted");
    }

    private static void SetGauge(TextBlock label, ProgressBar gauge, double? load)
    {
        label.Text = load is { } value ? value.ToString("0", BrazilianPortuguese) + "%" : "—";
        gauge.Opacity = load.HasValue ? 1 : .45;
        var next = Math.Clamp(load ?? 0, 0, gauge.Maximum);
        double previous = gauge.Value;
        gauge.Value = next;
        if (gauge.Template?.FindName("PART_Indicator", gauge) is not Border { RenderTransform: ScaleTransform scale } ||
            scale.IsFrozen) return;
        if (gauge.IsVisible && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast &&
            next > 0 && Math.Abs(previous - next) >= 1)
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, PageMotion(previous / next, 1));
        else
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
    }

    private static string Number(double value) => value.ToString("0.#", BrazilianPortuguese);
    private static string Rate(double bytes) => bytes >= 1_000_000
        ? $"{Number(bytes / 1_000_000)} MB/s"
        : $"{Number(bytes / 1000)} KB/s";
}
