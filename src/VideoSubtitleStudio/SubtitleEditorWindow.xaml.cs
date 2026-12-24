using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VideoSubtitleStudio.Models;

namespace VideoSubtitleStudio;

public sealed class CueEditRow : INotifyPropertyChanged
{
    private string _translated;
    public int Number { get; set; }
    public string Start { get; set; }
    public string End { get; set; }
    public string Original { get; set; }
    public string Translated
    {
        get => _translated;
        set { if (_translated != value) { _translated = value; OnPropertyChanged(); } }
    }

    public CueEditRow(SubtitleCue original, SubtitleCue translated)
    {
        Number = original.Index;
        Start = Format(original.Start);
        End = Format(original.End);
        Original = original.Text;
        _translated = translated.Text;
    }

    private static string Format(TimeSpan t) =>
        $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2},{t.Milliseconds:D3}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class SubtitleEditorWindow : Window
{
    private readonly JobItem _job;
    private readonly ObservableCollection<CueEditRow> _rows = new();
    public bool RerunRequested { get; private set; }

    public SubtitleEditorWindow(JobItem job)
    {
        InitializeComponent();
        _job = job;
        HeaderText.Text = $"译文校对 · {job.FileName}";
        var tr = job.TranslationResult;
        if (tr is null) return;

        SummaryText.Text = $"引擎：{tr.ProviderName} · 共 {tr.Original.Count} 条 · 缓存命中 {tr.CacheHits} · 模型调用 {tr.ApiCalls} 次" +
                           (tr.Warnings.Count > 0 ? $" · 警告 {tr.Warnings.Count} 条（{tr.Warnings[0]}）" : "");
        for (var i = 0; i < tr.Original.Count; i++)
            _rows.Add(new CueEditRow(tr.Original[i], i < tr.Translated.Count ? tr.Translated[i] : tr.Original[i]));
        CueGrid.ItemsSource = _rows;
    }

    private void ApplyEdits()
    {
        CueGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var tr = _job.TranslationResult;
        if (tr is null) return;
        for (var i = 0; i < _rows.Count && i < tr.Translated.Count; i++)
            tr.Translated[i].Text = _rows[i].Translated;
        _job.ManualTranslations.Clear();
        for (var i = 0; i < _rows.Count && i < tr.Original.Count; i++)
            if (!string.Equals(_rows[i].Translated, tr.Original[i].Text, StringComparison.Ordinal))
                _job.ManualTranslations[i] = _rows[i].Translated;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ApplyEdits();
        _job.AppendLog($"译文校对已保存（{_job.ManualTranslations.Count} 条人工修订）");
        DialogResult = true;
        Close();
    }

    private void SaveAndRerun_Click(object sender, RoutedEventArgs e)
    {
        ApplyEdits();
        _job.AppendLog($"译文校对已保存（{_job.ManualTranslations.Count} 条人工修订），重新压制任务");
        RerunRequested = true;
        DialogResult = true;
        Close();
    }

    private void ExportSrt_Click(object sender, RoutedEventArgs e)
    {
        ApplyEdits();
        var doc = new SubtitleDocument();
        var tr = _job.TranslationResult;
        if (tr is null) return;
        for (var i = 0; i < tr.Original.Count; i++)
            doc.Cues.Add(new SubtitleCue
            {
                Index = i + 1,
                Start = tr.Original[i].Start,
                End = tr.Original[i].End,
                Text = _rows[i].Translated
            });
        var dlg = new SaveFileDialog
        {
            Title = "导出校对后字幕",
            Filter = "SRT 字幕|*.srt|ASS 字幕|*.ass",
            FileName = System.IO.Path.GetFileNameWithoutExtension(_job.FilePath) + "_translated.srt"
        };
        if (dlg.ShowDialog() != true) return;
        var content = dlg.FilterIndex == 2 ? doc.ToAss(_job.SubtitleOverride?.Style ?? new SubtitleStyle()) : doc.ToSrt();
        File.WriteAllText(dlg.FileName, content, new UTF8Encoding(false));
        _job.AppendLog($"译文已导出：{dlg.FileName}");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
