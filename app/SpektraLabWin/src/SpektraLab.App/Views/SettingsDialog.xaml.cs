using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SpektraLab.App.Interop;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Views;

public sealed record LanguageOption(AppLanguage Language, string Label);
public sealed record StockChoiceOption(string? Id, string Label);

public partial class SettingsDialog : Window
{
    private static readonly JsonSerializerOptions PrettyOpts = new() { WriteIndented = true };
    private readonly MainViewModel _vm;
    private bool _syncing;

    public SettingsDialog(MainViewModel vm)
    {
        InitializeComponent();
        DwmHelper.ApplyDarkTitleBar(this);
        _vm = vm;

        InitChoices();
        LoadFromSettings();
        RefreshEngineDiagnostics();
        LoadLegalNotices();
    }

    private void InitChoices()
    {
        _syncing = true;
        try
        {
            CmbLanguage.ItemsSource = Enum.GetValues<AppLanguage>()
                .Select(l => new LanguageOption(l, l.OwnName()))
                .ToList();

            var filmChoices = new List<StockChoiceOption> { new(null, "(Last used)") };
            filmChoices.AddRange(_vm.StockCatalog.Films.Select(f => new StockChoiceOption(f.Id, f.Name)));
            CmbDefaultFilm.ItemsSource = filmChoices;

            var paperChoices = new List<StockChoiceOption> { new(null, "(Last used)") };
            paperChoices.AddRange(_vm.StockCatalog.Papers.Select(p => new StockChoiceOption(p.Id, p.Name)));
            CmbDefaultPaper.ItemsSource = paperChoices;

            CmbCanvasGamut.ItemsSource = Enum.GetValues<CanvasGamut>();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void LoadFromSettings()
    {
        _syncing = true;
        try
        {
            var s = _vm.Settings.Data;
            var curLang = string.IsNullOrWhiteSpace(s.LanguageCode)
                ? Localizer.Shared.Current
                : AppLanguageExtensions.FromCode(s.LanguageCode);

            if (CmbLanguage.ItemsSource is IList<LanguageOption> langs)
                CmbLanguage.SelectedItem = langs.FirstOrDefault(x => x.Language == curLang);

            SldUiScale.Value = Math.Clamp(s.UiScale, 0.8, 1.5);
            TxtUiScaleVal.Text = $"{Math.Round(SldUiScale.Value * 100)}%";

            if (CmbDefaultFilm.ItemsSource is IList<StockChoiceOption> films)
                CmbDefaultFilm.SelectedItem = films.FirstOrDefault(x => string.Equals(x.Id, s.NewFrameFilm, StringComparison.OrdinalIgnoreCase)) ?? films[0];

            if (CmbDefaultPaper.ItemsSource is IList<StockChoiceOption> papers)
                CmbDefaultPaper.SelectedItem = papers.FirstOrDefault(x => string.Equals(x.Id, s.NewFramePaper, StringComparison.OrdinalIgnoreCase)) ?? papers[0];

            TxtBodySeed.Text = s.BodySeed.ToString(CultureInfo.InvariantCulture);
            CmbCanvasGamut.SelectedItem = s.CanvasGamut;

            ChkProControl.IsChecked = s.ProControl;
            ChkCropRemapsFrame.IsChecked = s.CropRemapsFrame;
            ChkHdrDefault.IsChecked = s.HdrByDefault;
            ChkEdrDefault.IsChecked = s.EdrByDefault;
            ChkDiBlue.IsChecked = s.DiBlueCompensation;

            TxtWorkingLimitGb.Text = (s.WorkingCopiesLimitBytes / (double)(1L << 30)).ToString("0.##", CultureInfo.InvariantCulture);
            TxtPreviewLimitGb.Text = (s.PreviewCopiesLimitBytes / (double)(1L << 30)).ToString("0.##", CultureInfo.InvariantCulture);
            TxtFullLimitGb.Text = (s.FullRenderCacheLimitBytes / (double)(1L << 30)).ToString("0.##", CultureInfo.InvariantCulture);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnTabSwitchClick(object sender, RoutedEventArgs e)
    {
        bool gen = TabGeneral.IsChecked == true;
        PanelGeneral.Visibility = gen ? Visibility.Visible : Visibility.Collapsed;
        PanelEngine.Visibility = gen ? Visibility.Collapsed : Visibility.Visible;
        if (!gen) RefreshEngineDiagnostics();
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || CmbLanguage.SelectedItem is not LanguageOption opt) return;
        Localizer.Shared.Current = opt.Language;
        _vm.Settings.Update(s => s with { LanguageCode = opt.Language.WireCode() });
    }

    private void OnUiScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtUiScaleVal != null)
            TxtUiScaleVal.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (_syncing) return;
        double scale = Math.Round(e.NewValue, 2);
        _vm.Settings.Update(s => s with { UiScale = scale });
    }

    private void OnDefaultStockChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        string? film = (CmbDefaultFilm.SelectedItem as StockChoiceOption)?.Id;
        string? paper = (CmbDefaultPaper.SelectedItem as StockChoiceOption)?.Id;
        _vm.Settings.Update(s => s with { NewFrameFilm = film, NewFramePaper = paper });
    }

    private void OnRandomizeBodySeedClick(object sender, RoutedEventArgs e)
    {
        int next = Random.Shared.Next(1, 999_999);
        TxtBodySeed.Text = next.ToString(CultureInfo.InvariantCulture);
        _vm.Settings.Update(s => s with { BodySeed = next });
    }

    private void OnBodySeedLostFocus(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        if (int.TryParse(TxtBodySeed.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed) && seed > 0)
            _vm.Settings.Update(s => s with { BodySeed = seed });
        else
            TxtBodySeed.Text = _vm.Settings.Data.BodySeed.ToString(CultureInfo.InvariantCulture);
    }

    private void OnHdrChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool wantHdr = ChkHdrDefault.IsChecked == true;
        _vm.Settings.Update(s => s with { HdrByDefault = wantHdr });
        SyncExclusiveHdrEdr();
    }

    private void OnEdrChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool wantEdr = ChkEdrDefault.IsChecked == true;
        _vm.Settings.Update(s => s with { EdrByDefault = wantEdr });
        SyncExclusiveHdrEdr();
    }

    private void SyncExclusiveHdrEdr()
    {
        _syncing = true;
        try
        {
            ChkHdrDefault.IsChecked = _vm.Settings.Data.HdrByDefault;
            ChkEdrDefault.IsChecked = _vm.Settings.Data.EdrByDefault;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnToggleOrComboChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool pro = ChkProControl.IsChecked == true;
        bool cropRemaps = ChkCropRemapsFrame.IsChecked == true;
        bool diBlue = ChkDiBlue.IsChecked == true;
        var gamut = CmbCanvasGamut.SelectedItem is CanvasGamut cg ? cg : CanvasGamut.ProPhoto;
        _vm.Settings.Update(s => s with
        {
            ProControl = pro,
            CropRemapsFrame = cropRemaps,
            DiBlueCompensation = diBlue,
            CanvasGamut = gamut
        });
    }

    private void OnCacheLimitLostFocus(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        long ParseGb(TextBox tb, long fallback) =>
            double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double gb) && gb >= 0.5
                ? (long)Math.Round(Math.Clamp(gb, 0.5, 512.0) * (1L << 30))
                : fallback;

        var d = _vm.Settings.Data;
        _vm.Settings.Update(s => s with
        {
            WorkingCopiesLimitBytes = ParseGb(TxtWorkingLimitGb, d.WorkingCopiesLimitBytes),
            PreviewCopiesLimitBytes = ParseGb(TxtPreviewLimitGb, d.PreviewCopiesLimitBytes),
            FullRenderCacheLimitBytes = ParseGb(TxtFullLimitGb, d.FullRenderCacheLimitBytes)
        });
    }

    private void RefreshEngineDiagnostics()
    {
        try
        {
            TxtCapabilities.Text = PrettyJson(_vm.Engine.CapabilitiesJson());
            TxtMemoryReport.Text = PrettyJson(_vm.Engine.MemoryReportJson());
        }
        catch (Exception ex)
        {
            TxtCapabilities.Text = ex.Message;
        }
    }

    private void OnRefreshMemoryClick(object sender, RoutedEventArgs e)
    {
        TxtTrimStatus.Text = "";
        RefreshEngineDiagnostics();
    }

    private void OnTrimPoolClick(object sender, RoutedEventArgs e)
    {
        ulong freed = _vm.Engine.TrimPool(0);
        TxtTrimStatus.Text = $"Trimmed {freed / (1024.0 * 1024.0):0.0} MB";
        RefreshEngineDiagnostics();
    }

    private void LoadLegalNotices()
    {
        var sb = new StringBuilder();
        void AppendIfFound(string heading, IEnumerable<string> candidatePaths)
        {
            foreach (string p in candidatePaths)
            {
                if (!System.IO.File.Exists(p)) continue;
                sb.AppendLine($"=== {heading} ===");
                sb.AppendLine(System.IO.File.ReadAllText(p));
                sb.AppendLine();
                return;
            }
        }

        string resNotice = System.IO.Path.Combine(_vm.Engine.ResourcesDir, "PRODUCT_PROFILES_NOTICE.md");
        AppendIfFound("PRODUCT_PROFILES_NOTICE.md", [resNotice]);

        string[] noticeNames = ["NOTICE.md", "SPEKTRAFILM_LICENSE.txt", "LICENSE"];
        foreach (string name in noticeNames)
        {
            var cands = new List<string> { System.IO.Path.Combine(AppContext.BaseDirectory, "Licenses", name) };
            string? cur = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && cur != null; i++)
            {
                cands.Add(System.IO.Path.Combine(cur, "LICENSE", name));
                cur = System.IO.Path.GetDirectoryName(cur);
            }
            AppendIfFound(name, cands);
        }

        TxtNotices.Text = sb.Length > 0
            ? sb.ToString()
            : "SpektraLab is licensed under GPL-3.0-or-later. Measured profiles under engine/resources/profiles/ are licensed under CC BY-SA 4.0.";
    }

    private static string PrettyJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "{}";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, PrettyOpts);
        }
        catch
        {
            return raw;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
