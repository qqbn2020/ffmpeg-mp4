using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using VideoSubtitleStudio.Models;
using VideoSubtitleStudio.Services;

namespace VideoSubtitleStudio;

public partial class TranslationWindow : Window
{
    private readonly TranslationSettings _settings;
    private readonly Dictionary<string, List<string>> _modelCache = new();
    private TranslationProviderConfig? _selected;
    private bool _syncing;

    public TranslationSettings Result { get; private set; }

    public TranslationWindow(TranslationSettings initial)
    {
        InitializeComponent();
        _settings = initial.Clone();
        Result = _settings;

        SourceLangCombo.ItemsSource = new[] { "auto", "en", "ja", "ko", "zh-Hans", "zh-Hant", "fr", "de", "es", "ru" };
        TargetLangCombo.ItemsSource = new[] { "zh-Hans", "zh-Hant", "en", "ja", "ko", "fr", "de", "es", "ru" };

        ProviderList.ItemsSource = _settings.Providers;
        ActiveProviderCombo.ItemsSource = _settings.Providers;

        var opt = _settings.Default;
        EnableTranslationCheck.IsChecked = opt.Enabled;
        ActiveProviderCombo.SelectedItem = _settings.FindProvider(opt.ProviderId) ?? _settings.Providers.FirstOrDefault();
        SourceLangCombo.SelectedItem = SourceLangCombo.ItemsSource.Cast<string>().Contains(opt.SourceLanguage) ? opt.SourceLanguage : "auto";
        TargetLangCombo.SelectedItem = TargetLangCombo.ItemsSource.Cast<string>().Contains(opt.TargetLanguage) ? opt.TargetLanguage : "zh-Hans";
        BilingualCheck.IsChecked = opt.Bilingual;
        TranslationFirstCheck.IsChecked = opt.TranslationFirst;
        BatchSizeBox.Text = opt.BatchSize.ToString(CultureInfo.InvariantCulture);
        ContextBox.Text = opt.ContextCues.ToString(CultureInfo.InvariantCulture);
        RetryBox.Text = opt.RetryCount.ToString(CultureInfo.InvariantCulture);
        GlossaryBox.Text = opt.Glossary;
        StyleBox.Text = opt.StylePrompt;
        CacheCheck.IsChecked = opt.CacheEnabled;
        RefreshCacheStatus();

        if (_settings.Providers.Count > 0) ProviderList.SelectedIndex = 0;
    }

    private void RefreshCacheStatus()
    {
        using var cache = new TranslationCache();
        CacheStatusText.Text = $"缓存 {cache.Count()} 条";
    }

    private void SaveCurrentProviderFields()
    {
        if (_selected is null) return;
        _selected.Name = string.IsNullOrWhiteSpace(ProviderNameBox.Text) ? "未命名引擎" : ProviderNameBox.Text.Trim();
        _selected.Type = (TranslationProviderType)Math.Clamp(ProviderTypeCombo.SelectedIndex, 0, 1);
        _selected.BaseUrl = BaseUrlBox.Text.Trim();
        _selected.ApiKey = ApiKeyBox.Password.Trim();
        _selected.Model = ModelCombo.Text.Trim();
        _selected.Concurrency = ParseInt(ProviderConcurrencyBox.Text, 1, 1, 8);
        _selected.TimeoutSeconds = ParseInt(TimeoutBox.Text, 120, 15, 600);
        _selected.Enabled = ProviderEnabledCheck.IsChecked == true;
    }

    private void LoadProvider(TranslationProviderConfig? config)
    {
        _syncing = true;
        try
        {
            SaveCurrentProviderFields();
            _selected = config;
            if (config is null) return;
            ProviderNameBox.Text = config.Name;
            ProviderTypeCombo.SelectedIndex = (int)config.Type;
            BaseUrlBox.Text = config.BaseUrl;
            ApiKeyBox.Password = config.ApiKey;
            ProviderConcurrencyBox.Text = config.Concurrency.ToString(CultureInfo.InvariantCulture);
            TimeoutBox.Text = config.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            ProviderEnabledCheck.IsChecked = config.Enabled;
            TestStatusText.Text = string.Empty;

            if (_modelCache.TryGetValue(config.Id, out var models))
                ModelCombo.ItemsSource = models;
            else
                ModelCombo.ItemsSource = new List<string>();
            ModelCombo.Text = config.Model;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ProviderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        LoadProvider(ProviderList.SelectedItem as TranslationProviderConfig);
    }

    private void ProviderTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _selected is null) return;
        _selected.Type = (TranslationProviderType)Math.Clamp(ProviderTypeCombo.SelectedIndex, 0, 1);
        if (_selected.Type == TranslationProviderType.Ollama && _selected.BaseUrl.Contains("api.deepseek.com", StringComparison.OrdinalIgnoreCase))
        {
            _selected.BaseUrl = "http://localhost:11434";
            _selected.Model = "qwen2.5:7b";
            _selected.Concurrency = 1;
            LoadProvider(_selected);
        }
        else if (_selected.Type == TranslationProviderType.OpenAICompatible && _selected.BaseUrl.Contains("localhost:11434", StringComparison.OrdinalIgnoreCase))
        {
            _selected.BaseUrl = "https://api.deepseek.com/v1";
            _selected.Model = "deepseek-chat";
            _selected.Concurrency = 3;
            LoadProvider(_selected);
        }
    }

    private void AddProvider_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentProviderFields();
        var p = new TranslationProviderConfig
        {
            Name = $"新引擎 {_settings.Providers.Count + 1}",
            Type = TranslationProviderType.OpenAICompatible,
            BaseUrl = "https://api.openai.com/v1",
            Model = "gpt-4o-mini",
            Concurrency = 3
        };
        _settings.Providers.Add(p);
        ProviderList.Items.Refresh();
        ActiveProviderCombo.Items.Refresh();
        ProviderList.SelectedItem = p;
    }

    private void DeleteProvider_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (_settings.Providers.Count <= 1)
        {
            TestStatusText.Text = "至少保留一个翻译引擎";
            return;
        }
        _settings.Providers.Remove(_selected);
        ProviderList.Items.Refresh();
        ActiveProviderCombo.Items.Refresh();
        ProviderList.SelectedIndex = 0;
        if (ReferenceEquals(ActiveProviderCombo.SelectedItem, _selected))
            ActiveProviderCombo.SelectedIndex = 0;
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentProviderFields();
        if (_selected is null) return;
        TestStatusText.Text = "正在拉取模型列表...";
        FetchModelsButton.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var impl = TranslationProviderFactory.Create(_selected);
            var models = await impl.ListModelsAsync(cts.Token);
            _modelCache[_selected.Id] = models;
            ModelCombo.ItemsSource = models;
            if (models.Count > 0 && !models.Contains(_selected.Model)) ModelCombo.Text = models[0];
            TestStatusText.Text = models.Count > 0 ? $"已拉取 {models.Count} 个模型" : "接口返回空模型列表";
        }
        catch (Exception ex)
        {
            TestStatusText.Text = "拉取失败：" + ex.Message;
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
        }
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentProviderFields();
        if (_selected is null) return;
        TestStatusText.Text = "正在测试连接...";
        TestButton.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var impl = TranslationProviderFactory.Create(_selected);
            TestStatusText.Text = await impl.TestConnectionAsync(cts.Token);
        }
        catch (Exception ex)
        {
            TestStatusText.Text = "连接失败：" + ex.Message;
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void ClearKey_Click(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Password = string.Empty;
        SaveCurrentProviderFields();
        TestStatusText.Text = "密钥已清空";
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        using var cache = new TranslationCache();
        cache.Clear();
        RefreshCacheStatus();
    }

    private static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, min, max) : fallback;

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentProviderFields();
        var opt = _settings.Default;
        opt.Enabled = EnableTranslationCheck.IsChecked == true;
        opt.ProviderId = (ActiveProviderCombo.SelectedItem as TranslationProviderConfig)?.Id ?? _settings.Providers.First().Id;
        opt.SourceLanguage = SourceLangCombo.SelectedItem?.ToString() ?? "auto";
        opt.TargetLanguage = TargetLangCombo.SelectedItem?.ToString() ?? "zh-Hans";
        opt.Bilingual = BilingualCheck.IsChecked == true;
        opt.TranslationFirst = TranslationFirstCheck.IsChecked == true;
        opt.BatchSize = ParseInt(BatchSizeBox.Text, 25, 5, 60);
        opt.ContextCues = ParseInt(ContextBox.Text, 2, 0, 5);
        opt.RetryCount = ParseInt(RetryBox.Text, 2, 0, 4);
        opt.Glossary = GlossaryBox.Text.Trim();
        opt.StylePrompt = StyleBox.Text.Trim();
        opt.CacheEnabled = CacheCheck.IsChecked == true;
        Result = _settings;
        DialogResult = true;
        Close();
    }
}
