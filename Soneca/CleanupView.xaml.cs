using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Soneca;

public partial class CleanupView : UserControl
{
    private sealed record CleanupPreview(CleanPlan? Temp, CleanPlan? Dumps, CleanPlan? Prefetch, BinInfo? Bin)
    {
        public IEnumerable<CleanPlan> Eligible => new[] { Temp, Dumps, Prefetch }.OfType<CleanPlan>()
            .Where(plan => !plan.Protected && plan.Error is null && plan.Files.Count > 0);
        public bool IncludesBin => Bin is { Error: null, Items: > 0 };
        public bool CanClean => IncludesBin || Eligible.Any();
    }

    private sealed class PreviewRow(CleanupKind kind, string root, CleanFile file)
    {
        public CleanupKind Kind { get; } = kind;
        public CleanFile File { get; } = file;
        public string Name { get; } = NameOf(kind) + " · " + Path.GetRelativePath(root, file.Path);
        public string Size => Cleaner.Size(File.Length);
        public bool Selected { get; set; } = true;
    }
    private const int PageSize = 12;
    private PreviewRow[] rows = [], filtered = [];
    private int page;
    public bool Demo { get; set; }
    public bool Busy => operation is not null;
    private CleanupPreview? preview;
    private CancellationTokenSource? operation;

    public CleanupView() => InitializeComponent();

    private void Scope_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || Busy) return;
        ResetPreview();
        SummaryLabel.Text = "Seleção alterada. Faça uma nova análise.";
        ResultLabel.Text = "";
        UpdateButtons();
    }

    private void ResetPreview()
    {
        preview = null;
        rows = filtered = [];
        SelectedSize.Text = "";
        FileSearch.Clear();
        PreviewList.ItemsSource = null;
        Preview.Visibility = Visibility.Collapsed;
        Preview.IsExpanded = false;
        TotalCaption.Text = "Espaço recuperável";
        TotalLabel.Text = "—";
        SummaryDetail.Text = "";
        TempLabel.Text = Waiting(TempCheck);
        DumpsLabel.Text = Waiting(DumpsCheck);
        PrefetchLabel.Text = Waiting(PrefetchCheck);
        BinLabel.Text = Waiting(BinCheck);
    }

    private static string Waiting(CheckBox check) => check.IsChecked == true ? "Aguardando análise" : "Não selecionado";

    private void UpdateButtons()
    {
        SafePreset.IsEnabled = Preview.IsEnabled = !Busy;
        TempCheck.IsEnabled = DumpsCheck.IsEnabled = PrefetchCheck.IsEnabled = BinCheck.IsEnabled = !Busy;
        TempAge.IsEnabled = !Busy && TempCheck.IsChecked == true;
        AnalyzeButton.IsEnabled = !Busy && new[] { TempCheck, DumpsCheck, PrefetchCheck, BinCheck }.Any(check => check.IsChecked == true);
        CleanButton.IsEnabled = !Busy && preview != null && (preview.IncludesBin || rows.Any(row => row.Selected));
    }

    private CancellationTokenSource Begin()
    {
        operation = new CancellationTokenSource();
        ScanProgress.IsIndeterminate = true;
        ScanProgress.Visibility = Visibility.Visible;
        UpdateButtons();
        AllowCancel(true);
        return operation;
    }

    private void End()
    {
        operation = null;
        ScanProgress.IsIndeterminate = false;
        ScanProgress.Visibility = Visibility.Collapsed;
        AllowCancel(false);
        UpdateButtons();
    }

    private void AllowCancel(bool value)
    {
        CancelButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = value && operation?.IsCancellationRequested == false;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        operation?.Cancel();
        CancelButton.IsEnabled = false;
        ResultLabel.Text = "Interrompendo…";
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        ResetPreview();
        using var run = Begin();
        SummaryLabel.Text = "Analisando categorias";
        ResultLabel.Text = "Nenhum arquivo será removido nesta etapa.";
        try
        {
            bool readingTemp = true;
            var progress = new Progress<int>(count =>
            {
                if (operation == run && readingTemp && !run.IsCancellationRequested)
                    ResultLabel.Text = $"Temporários · {count:N0} itens conferidos";
            });
            int days = int.Parse((string)((ComboBoxItem)TempAge.SelectedItem).Tag);
            var temp = await ScanCategory(TempCheck, CleanupKind.Temp,
                () => Task.Run(() => Cleaner.ScanTemp(days, run.Token, progress)));
            readingTemp = false;
            run.Token.ThrowIfCancellationRequested();

            if (DumpsCheck.IsChecked == true) ResultLabel.Text = "Analisando os dumps de falha…";
            var dumps = await ScanCategory(DumpsCheck, CleanupKind.CrashDumps,
                () => Task.Run(() => Cleaner.ScanCrashDumps(run.Token)));
            run.Token.ThrowIfCancellationRequested();

            if (PrefetchCheck.IsChecked == true) ResultLabel.Text = "Analisando o Prefetch. O Windows pode pedir autorização.";
            var prefetch = await ScanCategory(PrefetchCheck, CleanupKind.Prefetch,
                () => Cleaner.ReadPrefetchAsync(run.Token));
            run.Token.ThrowIfCancellationRequested();

            BinInfo? bin = BinCheck.IsChecked == true ? (Demo ? new BinInfo(8, 25000000) : await Task.Run(Cleaner.QueryBin)) : null;
            run.Token.ThrowIfCancellationRequested();
            preview = new CleanupPreview(temp, dumps, prefetch, bin);
            var files = preview.Eligible.ToArray();
            rows = await Task.Run(() => files.SelectMany(plan => plan.Files.Select(file =>
                new PreviewRow(plan.Kind, plan.Root, file))).OrderByDescending(row => row.File.Length).ToArray(), run.Token);
            run.Token.ThrowIfCancellationRequested();
            ShowPreview(preview);
        }
        catch (OperationCanceledException)
        {
            ResetPreview();
            SummaryLabel.Text = "Análise interrompida";
            ResultLabel.Text = "Faça uma nova análise para limpar.";
        }
        catch (Exception ex)
        {
            ResetPreview();
            SummaryLabel.Text = "Análise incompleta";
            ResultLabel.Text = ex.Message;
        }
        finally { End(); }
    }

    private async Task<CleanPlan?> ScanCategory(CheckBox check, CleanupKind kind, Func<Task<CleanPlan>> scan)
    {
        if (check.IsChecked != true) return null;
        if (Demo)
        {
            string sample = kind switch
            {
                CleanupKind.Prefetch => "aplicativo.pf",
                CleanupKind.CrashDumps => "aplicativo.4820.dmp",
                _ => "instalador.tmp"
            };
            long size = kind switch { CleanupKind.Prefetch => 12000000, CleanupKind.CrashDumps => 78000000, _ => 48000000 };
            return new CleanPlan("Demonstração", kind, [new(Path.Combine("Demonstração", sample), size, 0)], 1, kind == CleanupKind.Temp ? 3 : 0);
        }
        try { return await scan(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return new CleanPlan("", kind, [], 0, 0, Error: ex.Message); }
    }

    private void ShowPreview(CleanupPreview report)
    {
        TempLabel.Text = Describe(report.Temp);
        DumpsLabel.Text = Describe(report.Dumps);
        PrefetchLabel.Text = Describe(report.Prefetch);
        BinLabel.Text = report.Bin is { } bin
            ? bin.Error ?? $"{CountLabel(bin.Items, "item", "itens")} · {Cleaner.Size(bin.Bytes)}" : "Não selecionado";
        Preview.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Preview.IsExpanded = rows.Length > 0;
        FilterFiles();
        UpdateSelection();
        ResultLabel.Text = Demo ? "Demonstração com arquivos de exemplo." : "";
    }

    private void Safe_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        TempCheck.IsChecked = true;
        DumpsCheck.IsChecked = PrefetchCheck.IsChecked = BinCheck.IsChecked = false;
        TempAge.SelectedIndex = 1;
        Scope_Changed(sender, e);
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && preview is not null) FilterFiles();
    }

    private void FilterFiles()
    {
        string query = FileSearch.Text.Trim();
        filtered = query.Length == 0 ? rows : rows.Where(row => row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        page = 0;
        ShowPage();
    }

    private void ShowPage()
    {
        PreviewList.ItemsSource = filtered.Skip(page * PageSize).Take(PageSize).ToArray();
        PreviousFiles.IsEnabled = page > 0;
        NextFiles.IsEnabled = (page + 1) * PageSize < filtered.Length;
        PageInfo.Text = filtered.Length == 0 ? "Nenhum resultado" :
            $"{page * PageSize + 1:N0}–{Math.Min(filtered.Length, (page + 1) * PageSize):N0} de {filtered.Length:N0}";
    }

    private void Next_Click(object sender, RoutedEventArgs e) { page++; ShowPage(); }
    private void Previous_Click(object sender, RoutedEventArgs e) { page--; ShowPage(); }
    private void Include_Click(object sender, RoutedEventArgs e) => SelectFiltered(true);
    private void Exclude_Click(object sender, RoutedEventArgs e) => SelectFiltered(false);
    private void File_Click(object sender, RoutedEventArgs e) => UpdateSelection();

    private void SelectFiltered(bool value)
    {
        foreach (var row in filtered) row.Selected = value;
        ShowPage();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (preview is not { } report) return;
        int selected = rows.Count(row => row.Selected);
        long size = rows.Where(row => row.Selected).Sum(row => row.File.Length) + (report.IncludesBin ? report.Bin!.Bytes : 0);
        bool incomplete = new[] { report.Temp, report.Dumps, report.Prefetch }.Any(plan => plan?.Error is not null || plan?.Protected == true)
            || report.Bin?.Error is not null;
        SummaryLabel.Text = report.CanClean ? $"{selected:N0} de {rows.Length:N0} arquivos" + (report.IncludesBin ? " + Lixeira" : "") : "Nenhum item elegível";
        SummaryDetail.Text = incomplete ? "Confira as categorias que não puderam ser analisadas."
            : rows.Length > 0 ? "Desmarque abaixo o que deseja manter." : "";
        TotalCaption.Text = "Espaço selecionado";
        TotalLabel.Text = Cleaner.Size(size);
        SelectedSize.Text = report.CanClean ? TotalLabel.Text : "";
        UpdateButtons();
    }

    private CleanupPreview SelectedPreview(CleanupPreview report)
    {
        CleanPlan? Filter(CleanPlan? plan) => plan is null ? null : plan with
        {
            Files = rows.Where(row => row.Selected && row.Kind == plan.Kind).Select(row => row.File).ToList()
        };
        return new(Filter(report.Temp), Filter(report.Dumps), Filter(report.Prefetch), report.Bin);
    }

    private static string NameOf(CleanupKind kind) => kind switch
    {
        CleanupKind.Prefetch => "Prefetch",
        CleanupKind.CrashDumps => "Dumps de falha",
        _ => "Temporários"
    };

    private static string Describe(CleanPlan? plan)
    {
        if (plan is null) return "Não selecionado";
        if (plan.Error is not null || plan.Protected) return plan.Error ?? "Acesso bloqueado.";
        return $"{CountLabel(plan.Files.Count, "arquivo", "arquivos")} · {Cleaner.Size(plan.Bytes)}"
            + (plan.Recent == 0 ? "" : $" · {CountLabel(plan.Recent, "recente preservado", "recentes preservados")}")
            + (plan.Ignored == 0 ? "" : $" · {CountLabel(plan.Ignored, "ignorado", "ignorados")}");
    }

    private static string CountLabel(long count, string singular, string plural) => $"{count:N0} {(count == 1 ? singular : plural)}";

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (preview is not { CanClean: true } original || Busy) return;
        var report = SelectedPreview(original);
        if (!report.CanClean) return;
        var categories = report.Eligible
            .Select(plan => $"• {NameOf(plan.Kind)} · {CountLabel(plan.Files.Count, "arquivo", "arquivos")} ({Cleaner.Size(plan.Bytes)})").ToList();
        if (report.IncludesBin) categories.Add("• Todo o conteúdo da sua Lixeira");
        var owner = Window.GetWindow(this);
        string message = (Demo ? "Demonstração\n\n" : "") + "Remover os itens desta prévia?\n\n"
            + string.Join("\n", categories) + "\n\nA remoção é permanente.";
        if (MessageBox.Show(owner, message, "Confirmar limpeza", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        using var run = Begin();
        ResultLabel.Text = "Limpando os itens da prévia…";
        SummaryLabel.Text = "Limpeza em andamento";
        var lines = new List<string>();
        int removed = 0, skipped = 0;
        long bytes = 0;
        try
        {
            foreach (var plan in report.Eligible)
            {
                if (run.IsCancellationRequested) break;
                string name = NameOf(plan.Kind);
                ResultLabel.Text = $"Limpando {name}…";
                AllowCancel(plan.Kind != CleanupKind.Prefetch);
                var progress = new Progress<int>(count =>
                {
                    if (operation == run && !run.IsCancellationRequested && ResultLabel.Text.StartsWith($"Limpando {name}"))
                        ResultLabel.Text = $"Limpando {name} · {count:N0} de {plan.Files.Count:N0} conferidos";
                });
                CleanResult result;
                try
                {
                    result = Demo ? new CleanResult(plan.Files.Count, 0, plan.Bytes)
                        : plan.Kind == CleanupKind.Prefetch ? await Cleaner.CleanPrefetchAsync(plan)
                        : await Task.Run(() => Cleaner.CleanFiles(plan, run.Token, progress));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { result = new CleanResult(0, 0, 0, ex.Message); }
                removed += result.Deleted;
                skipped += result.Skipped;
                bytes += result.Bytes;
                lines.Add($"{name} · {CountLabel(result.Deleted, "removido", "removidos")} · {CountLabel(result.Skipped, "ignorado", "ignorados")}."
                    + (result.Error is not null ? " " + result.Error : ""));
                if (result.Cancelled) break;
            }

            if (report.IncludesBin && !run.IsCancellationRequested)
            {
                AllowCancel(false);
                ResultLabel.Text = "Conferindo se a Lixeira mudou…";
                IntPtr handle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
                lines.Add(Demo ? "Lixeira esvaziada na demonstração." : await Task.Run(() => Cleaner.EmptyBin(report.Bin!, handle)));
            }
        }
        catch (Exception ex) { lines.Add("Uma etapa foi interrompida. " + ex.Message); }
        finally
        {
            ResetPreview();
            TotalCaption.Text = "Volume removido em arquivos";
            TotalLabel.Text = Cleaner.Size(bytes);
            SummaryLabel.Text = Demo ? "Demonstração concluída" : run.IsCancellationRequested ? "Limpeza interrompida" : "Resultado da limpeza";
            SummaryDetail.Text = $"{CountLabel(removed, "arquivo removido", "arquivos removidos")} · {CountLabel(skipped, "ignorado", "ignorados")}";
            ResultLabel.Text = string.Join("\n", lines);
            End();
        }
    }
}
