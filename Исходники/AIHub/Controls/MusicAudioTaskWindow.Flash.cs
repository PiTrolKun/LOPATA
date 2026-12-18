using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

public sealed partial class MusicAudioTaskWindow
{
    private readonly FrameworkElement _sourceRange;
    private readonly StackPanel _flashTarget = new();
    private readonly TextBox _sampleStart = new() { Text = "0", Width = 90 };
    private readonly TextBox _sampleEnd = new() { Text = "12", Width = 90 };
    private readonly TextBox _sampleLyrics = new() {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 75, MaxHeight = 150,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private int _sampleRevision;

    private StackPanel AddFlashModes(StackPanel body, MusicAudioTask task, WrapPanel lyricActions)
    {
        var cover = new StackPanel();
        cover.Children.Add(_harmony);
        cover.Children.Add(MusicWishUi.Text(T("FlashHint")));
        cover.Children.Add(lyricActions);
        AddTab("TabCover", MusicAudioTaskMode.Cover, cover);
        AddTab("Mode.StyleAndVoice", MusicAudioTaskMode.StyleAndVoice, FlashSamplePanel(task));
        var restore = new StackPanel();
        restore.Children.Add(_noise); restore.Children.Add(_normalize);
        restore.Children.Add(MusicWishUi.Text(T("SourceProcessingRole")));
        AddTab("Mode.Restore", MusicAudioTaskMode.Restore, restore);
        if (_tabs.SelectedIndex < 0) _tabs.SelectedIndex = 0;
        body.Children.Add(_tabs);
        body.Children.Add(_flashTarget);
        _harmony.Checked += (_, _) => RefreshInputUsage(); _harmony.Unchecked += (_, _) => RefreshInputUsage();
        return cover;

        void AddTab(string title, MusicAudioTaskMode mode, StackPanel panel)
        {
            var tab = new TabItem { Header = T(title), Content = panel, Tag = mode };
            _tabs.Items.Add(tab);
            if (task.Mode == mode) _tabs.SelectedItem = tab;
        }
    }

    private StackPanel FlashSamplePanel(MusicAudioTask task)
    {
        if (task.Mode == MusicAudioTaskMode.StyleAndVoice && task.Source is { } source) {
            _sampleStart.Text = Number(source.Start);
            _sampleEnd.Text = source.End is { } end ? Number(end) : "";
            _sampleLyrics.Text = task.SourceLyrics;
        }
        Id(_sampleStart, "SampleStart"); Id(_sampleEnd, "SampleEnd"); Id(_sampleLyrics, "SampleLyrics");
        _sampleStart.TextChanged += InvalidateSample;
        _sampleEnd.TextChanged += InvalidateSample;
        _source.TextChanged += InvalidateSample;
        _sampleLyrics.TextChanged += (_, _) => { if (!_readingLyrics) _status.Text = ""; };
        var panel = new StackPanel();
        panel.Children.Add(MusicWishUi.Text(T("Summary.StyleAndVoice")));
        var range = Range("FlashSampleTimes", _sampleStart, _sampleEnd);
        range.Children.Add(MusicWishUi.Button(T("FlashListenSample"), "Music.Transform.ListenSample", PreviewFlashSample));
        panel.Children.Add(range);
        panel.Children.Add(Label("FlashSampleLyrics"));
        panel.Children.Add(_sampleLyrics);
        var actions = new WrapPanel();
        actions.Children.Add(MusicWishUi.Button(T("RecognizeLyrics"), "Music.Transform.RecognizeSample",
            () => _ = LoadLyricsAsync(true, sample: true)));
        panel.Children.Add(actions);
        return panel;
    }

    private void InvalidateSample(object sender, TextChangedEventArgs e)
    {
        _sampleRevision++;
        if (sender == _source) {
            _sampleStart.Text = "0";
            _sampleEnd.Text = "12";
        }
        if (_sampleLyrics.Text.Length == 0) return;
        _sampleLyrics.Clear();
        _status.Text = T("FlashSampleChanged");
    }

    private MusicAudioInput ReadFlashSample()
    {
        try {
            var start = Read(_sampleStart);
            var end = ReadOptional(_sampleEnd);
            MusicAudioTask.ValidateFlashSample(start, end);
            return new(_source.Text) { Start = start, End = end };
        } catch (FormatException error) { throw new InvalidDataException("Music.Transform.FlashSampleRange", error); }
    }

    private void PreviewFlashSample()
    {
        try { Preview(_source.Text, ReadFlashSample()); }
        catch (InvalidDataException error) { _status.Text = _l(error.Message); }
    }

    private void RefreshFlashUsage(MusicAudioTaskMode mode)
    {
        var sample = mode == MusicAudioTaskMode.StyleAndVoice;
        _sourceRange.Visibility = sample ? Visibility.Collapsed : Visibility.Visible;
        _flashTarget.Visibility = mode == MusicAudioTaskMode.Restore ? Visibility.Collapsed : Visibility.Visible;
        _inputUsage.Text = T(_enabled.IsChecked != true ? "FlashOff" : mode != MusicAudioTaskMode.Cover
            ? "Mode." + mode : _harmony.IsChecked == true ? "FlashMelodyChords" : "FlashMelody");
        _sourceRole.Text = T(sample ? "FlashSampleSource" : "FlashSourceRole");
    }
}
