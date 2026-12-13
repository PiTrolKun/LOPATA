using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.PhotoNarrator;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;

namespace AIHub.Controls.PhotoNarrator;

internal sealed class NarratorGuideWindow : Window
{
    internal NarratorGuide Choice { get; private set; }

    internal NarratorGuideWindow(Window owner, NarratorAudio source, NarratorAudioLayers stems, NarratorGuide current,
        NarratorCanvas preview, NarratorAnimation animation, NarratorMotion vocals,
        Func<NarratorGuide, CancellationToken, Task<NarratorMotion>> loadMotion, Func<string, string> l, Func<bool> dark)
    {
        Owner = owner;
        MusicWishUi.PrepareWindow(this, l("PhotoNarrator.Guide"), "PhotoNarrator.Guide.Window", 1040);
        Resources.MergedDictionaries.Insert(Resources.MergedDictionaries.Count - 1, owner.Resources);
        Height = 620;
        MinHeight = 440;
        MinWidth = 740;
        ShowInTaskbar = false;
        SourceInitialized += (_, _) => WindowTitleBarThemeService.Apply(this, dark());

        var root = new DockPanel { Margin = new(18) };
        Content = root;
        var help = MusicWishUi.Text(l("PhotoNarrator.GuideHelp"));
        DockPanel.SetDock(help, Dock.Top);
        root.Children.Add(help);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var cancel = MusicWishUi.Button(l("PhotoNarrator.Cancel"), "PhotoNarrator.Guide.Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        var apply = MusicWishUi.Button(l("PhotoNarrator.Apply"), "PhotoNarrator.Guide.Apply", () => DialogResult = true);
        apply.IsDefault = true;
        apply.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        if (apply.Content is TextBlock caption)
            caption.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { Source = apply });
        buttons.Children.Add(apply);
        root.Children.Add(buttons);

        var controls = new StackPanel { Width = 342, Margin = new(12, 0, 0, 0) };
        DockPanel.SetDock(controls, Dock.Right);
        root.Children.Add(controls);
        var border = new Border { Child = preview, BorderThickness = new(1), Padding = new(5) };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetResourceReference(Border.BackgroundProperty, "SecondaryButtonBackgroundBrush");
        AutomationProperties.SetAutomationId(border, "PhotoNarrator.Guide.Preview");
        root.Children.Add(border);

        var status = MusicWishUi.Text("");
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var start = vocals.FirstSpeech();
        var noVoice = start is null ? l("PhotoNarrator.NoVoice") : "";
        var clock = MusicWishUi.Text("");
        var position = new Slider { Maximum = Math.Max(0, source.Seconds - .1), SmallChange = 1, LargeChange = 5,
            Value = Math.Clamp((start ?? 0) - .3, 0, Math.Max(0, source.Seconds - .1)), IsMoveToPointEnabled = true };
        AutomationProperties.SetAutomationId(position, "PhotoNarrator.Guide.Position");
        AutomationProperties.SetName(position, l("PhotoNarrator.SamplePosition"));
        var player = new NarratorAudioPlayer(message => status.Text = l("PhotoNarrator.AudioInvalid") + " " + message);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        CancellationTokenSource? pending = null;
        NarratorMotion? motion = null;
        Button? active = null;

        void SetClock(double? time = null) => clock.Text = time is { } playing
            ? $"{Format(playing)} / {Format(source.Seconds)}"
            : l("PhotoNarrator.SamplePosition") + " " + Format(position.Value);
        void ReleasePreview()
        {
            timer.Stop();
            if (active?.Content is TextBlock text) text.Text = l("PhotoNarrator.PlayShort");
            active = null;
            motion = null;
            preview.Animate(null, null, null);
            SetClock();
        }
        void Stop()
        {
            var old = pending;
            pending = null;
            old?.Cancel();
            player.Stop();
            ReleasePreview();
        }
        async Task ListenAsync(NarratorGuide role, Button button)
        {
            var alreadyActive = ReferenceEquals(active, button);
            Stop();
            status.Text = role == NarratorGuide.Voice ? noVoice : "";
            if (alreadyActive) return;
            using var operation = new CancellationTokenSource();
            pending = operation;
            active = button;
            if (active.Content is TextBlock text) text.Text = l("PhotoNarrator.StopShort");
            var playbackStart = position.Value;
            try
            {
                if (role != NarratorGuide.Voice) status.Text = l("PhotoNarrator.PreparingPreview");
                var ready = role == NarratorGuide.Voice ? vocals : await loadMotion(role, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                motion = ready;
                status.Text = role == NarratorGuide.Voice ? noVoice : "";
                player.PlayOriginal(PhotoNarratorSession.GuidePath(source, stems, role) ?? source.Path, playbackStart);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                or TimeoutException or System.Text.Json.JsonException)
            {
                ReleasePreview();
                status.Text = l("PhotoNarrator.AudioInvalid") + " " + ex.Message;
            }
            finally { if (ReferenceEquals(pending, operation)) pending = null; }
        }
        player.OriginalPlaybackChanged += playing =>
        {
            if (playing) timer.Start();
            else ReleasePreview();
        };
        timer.Tick += (_, _) =>
        {
            if (player.Position is not { } time) return;
            preview.Animate(animation, motion, time.TotalSeconds);
            SetClock(time.TotalSeconds);
        };
        position.ValueChanged += (_, _) => { Stop(); status.Text = noVoice; };
        SetClock();
        controls.Children.Add(clock);
        controls.Children.Add(position);

        var choices = new ListBox { MinHeight = 175 };
        choices.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        AutomationProperties.SetAutomationId(choices, "PhotoNarrator.Guide.Choices");
        foreach (var guide in Enum.GetValues<NarratorGuide>())
        {
            var row = new DockPanel { LastChildFill = true };
            Button? listen = null;
            listen = MusicWishUi.Button(l("PhotoNarrator.PlayShort"), "PhotoNarrator.Guide.Listen." + guide,
                () => _ = ListenAsync(guide, listen!));
            DockPanel.SetDock(listen, Dock.Right);
            row.Children.Add(listen);
            var title = MusicWishUi.Text(l("PhotoNarrator.Guide." + guide));
            title.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(title);
            choices.Items.Add(new ListBoxItem { Content = row, Tag = guide, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        Choice = current;
        choices.SelectedIndex = (int)current;
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedItem is ListBoxItem { Tag: NarratorGuide selected }) Choice = selected;
        };
        controls.Children.Add(choices);
        status.Text = noVoice;
        controls.Children.Add(status);
        Closed += (_, _) => { Stop(); player.Dispose(); };
    }

    internal static string Format(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
}
