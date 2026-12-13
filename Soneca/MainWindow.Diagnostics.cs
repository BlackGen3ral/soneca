using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Soneca;

public partial class MainWindow
{
    private void RenderDiagnostics(Diagnostics data)
    {
        var pc = data.Pc;
        string Percent(double? n) => n.HasValue ? n.Value.ToString("0", BrazilianPortuguese) + "%" : "—";
        string Stream(double? n) => n.HasValue ? Rate(n.Value) : "—";
        PerformanceStatus.Text = $"Atualizado às {data.Captured:HH:mm:ss}";
        LiveTime.Text = data.Captured.ToString("HH:mm:ss");
        LiveMachine.Text = $"{pc.Computer.Name}  ·  {ComputerDetailsLabel.Text}  ·  {UptimeValue.Text}";
        LiveCpu.Text = Percent(pc.ProcessorLoad);
        LiveRam.Text = Percent(data.Ram);
        LiveGpu.Text = Percent(data.Gpu?.Load);
        LiveTemp.Text = data.Gpu?.Temperature is uint c ? $"{c} °C" : "—";
        CpuGraph.Add(data.Stamp, pc.ProcessorLoad);
        RamGraph.Add(data.Stamp, data.Ram);
        GpuGraph.Add(data.Stamp, data.Gpu?.Load);
        HomeGraph.Add(data.Stamp, pc.ProcessorLoad);
        HomeHealth.Text = data.Alerts.Length > 0 ? data.Alerts[0] : $"CPU   {LiveCpu.Text}      RAM   {LiveRam.Text}      GPU   {LiveGpu.Text}";
        HomeHealth.Foreground = (Brush)FindResource(data.Alerts.Length > 0 ? "Warning" : "Accent");
        if (!DiagnosticsPanel.IsVisible) return;
        CpuInfo.Text = $"{ProcessorDetails.Text}  ·  {ProcessorScope.Text}";
        RamInfo.Text = MemoryDetails.Text;
        GpuInfo.Text = data.Gpu?.Name ?? "GPU indisponível";
        VramInfo.Text = data.Gpu is { UsedGb: double used, TotalGb: double total }
            ? $"VRAM   {Number(used)} de {Number(total)} GB" : "Sensores indisponíveis neste driver";
        NetTitle.Text = pc.Network;
        InRate.Text = Stream(pc.Traffic?.Received);
        OutRate.Text = Stream(pc.Traffic?.Sent);
        DiskIn.Text = Stream(data.Read);
        DiskOut.Text = Stream(data.Write);
        Drives.ItemsSource = data.Drives.Select(d => new {
            d.Volume, Space = $"{Number(d.Free / 1073741824d)} GB livres de {Number(d.Total / 1073741824d)} GB",
            Load = 100d * d.Used / d.Total
        });
        DiskFallback.Visibility = data.Drives.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProcessCount.Text = data.Processes > 0 ? $"{data.Processes} processos" : "Indisponível";
        CpuLeaders.ItemsSource = data.TopCpu.Select(a => new { a.Name, Value = Percent(a.Cpu) });
        RamLeaders.ItemsSource = data.TopMemory.Select(a => new { a.Name, Value = Cleaner.Size(a.Memory) });
        ProcessNote.Visibility = data.TopCpu.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool warning = data.Alerts.Length > 0;
        HealthTitle.Text = warning ? "Pontos de atenção" : pc.ProcessorLoad is null ? "Coletando amostras" : "Sem alertas de uso";
        HealthTitle.Foreground = (Brush)FindResource(warning ? "Warning" : "Accent");
        HealthDetail.Text = warning ? string.Join("\n", data.Alerts) : "CPU, memória e espaço livre nas unidades disponíveis.";
    }
}

// Time-based scale keeps gaps honest across minimize, sleep and navigation.
public sealed class UsageGraph : FrameworkElement
{
    private readonly Queue<(long When, double? Load)> history = new();
    private long last;
    public Brush Stroke { get; set; } = Brushes.Aquamarine;

    internal void Add(long stamp, double? value)
    {
        if (last == stamp) return;
        if (last > 0 && Stopwatch.GetElapsedTime(last, stamp).TotalSeconds > 6) history.Clear();
        history.Enqueue((stamp, value));
        last = stamp;
        while (Stopwatch.GetElapsedTime(history.Peek().When, last).TotalSeconds > 60) history.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double w = ActualWidth, h = ActualHeight - 6;
        if (w < 4 || h < 2) return;
        var rule = new Pen(new SolidColorBrush(Color.FromArgb(28, 175, 208, 235)), 1);
        for (int i = 0; i <= 2; ++i)
        {
            double y = 3 + h * i / 2;
            drawing.DrawLine(rule, new(0, y), new(w, y));
        }
        var pen = new Pen(Stroke, 1.8);
        var shade = new LinearGradientBrush(((SolidColorBrush)Stroke).Color, Colors.Transparent, 90) { Opacity = .22 };
        Point? before = null;
        foreach (var item in history)
        {
            if (item.Load is not double load) { before = null; continue; }
            Point point = new((w - 3) * (1 - Stopwatch.GetElapsedTime(item.When, last).TotalSeconds / 60),
                3 + h * (1 - Math.Clamp(load, 0, 100) / 100));
            if (before is Point previous)
            {
                var shape = new StreamGeometry();
                using (var ctx = shape.Open())
                {
                    ctx.BeginFigure(previous, true, true);
                    ctx.LineTo(point, false, false);
                    ctx.LineTo(new(point.X, h + 3), false, false);
                    ctx.LineTo(new(previous.X, h + 3), false, false);
                }
                drawing.DrawGeometry(shade, null, shape);
                drawing.DrawLine(pen, previous, point);
            }
            before = point;
        }
        if (before is Point end) drawing.DrawEllipse(Stroke, null, end, 2.7, 2.7);
    }
}
