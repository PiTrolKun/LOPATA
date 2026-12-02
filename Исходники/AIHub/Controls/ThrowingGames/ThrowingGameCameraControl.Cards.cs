using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCameraControl
{
    private static readonly Brush ConfirmedBrush = System.Windows.Media.Brushes.MediumSeaGreen;
    private readonly ThrowingGameCameraPose?[] _editingPoses = new ThrowingGameCameraPose?[3];
    private readonly List<CameraCard> _cards = [];

    private static void ArrangeCameraHeader(Grid header, UniformGrid cards)
    {
        var left = new ColumnDefinition();
        var right = new ColumnDefinition();
        header.ColumnDefinitions.Add(left);
        header.ColumnDefinitions.Add(right);
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.Children.Add(cards);

        void SetLayout(bool wide)
        {
            left.Width = new GridLength(1, GridUnitType.Star);
            right.Width = wide ? new GridLength(1.25, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(cards, wide ? 1 : 0);
            Grid.SetRow(cards, wide ? 0 : 1);
            cards.Margin = wide ? new Thickness(10, 0, 0, 6) : new Thickness(0, 0, 0, 6);
        }

        SetLayout(false);
        header.SizeChanged += (_, args) =>
        {
            if ((args.PreviousSize.Width >= 1000) != (args.NewSize.Width >= 1000))
                SetLayout(args.NewSize.Width >= 1000);
        };
    }

    private UniformGrid BuildCards()
    {
        var row = new UniformGrid { Columns = 3 };
        foreach (var stage in Enum.GetValues<ThrowingGameCameraStage>())
        {
            var image = new Image
            {
                Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed
            };
            AutomationProperties.SetAutomationId(image, Prefix + stage + ".Snapshot");
            var placeholder = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(2)
            };
            placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var preview = new Grid { Height = 78, ClipToBounds = true };
            preview.Children.Add(placeholder);
            preview.Children.Add(image);
            var title = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            var body = new StackPanel();
            body.Children.Add(title);
            body.Children.Add(preview);
            var select = new Button
            {
                Content = body, Padding = new Thickness(6), MinHeight = 24,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            select.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
            AutomationProperties.SetAutomationId(select, Prefix + stage);
            select.Click += (_, _) =>
            {
                SelectStage(stage);
                _view.Focus();
            };

            var state = new TextBlock
            {
                Margin = new Thickness(3, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right, FontWeight = FontWeights.Bold
            };
            AutomationProperties.SetAutomationId(state, Prefix + stage + ".State");
            var fix = new Button { Padding = new Thickness(7, 3, 7, 3), MinHeight = 28, Margin = new Thickness(0, 3, 0, 0) };
            fix.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
            AutomationProperties.SetAutomationId(fix, Prefix + stage + ".Fix");
            fix.Click += (_, _) => FixStage(stage);
            var card = new DockPanel { Margin = new Thickness(0, 0, stage == ThrowingGameCameraStage.Landing ? 0 : 6, 0) };
            var footer = new DockPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            DockPanel.SetDock(fix, Dock.Left);
            footer.Children.Add(fix);
            footer.Children.Add(state);
            card.Children.Add(footer);
            card.Children.Add(select);
            row.Children.Add(card);
            image.Source = ThrowingGameCameraSnapshot.Read(Settings.Thumbnails?.At(stage));
            _cards.Add(new(stage, select, title, placeholder, image, fix, state));
        }
        return row;
    }

    private void SelectStage(ThrowingGameCameraStage stage, bool showFrame = true)
    {
        _stage = stage;
        RefreshCards();
        if (showFrame) ShowStageFrame();
    }

    private ThrowingGameCameraPose EditingPose(ThrowingGameCameraStage stage) => _editingPoses[(int)stage] ?? Pose(stage);

    private void EditStagePose(ThrowingGameCameraPose pose)
    {
        _editingPoses[(int)_stage] = pose == Pose(_stage) ? null : pose;
        RefreshCards();
    }

    private void FixStage(ThrowingGameCameraStage stage)
    {
        if (_trial is null || _timer.IsEnabled || !IsEnabled || !_playback.CanCapture) return;
        SelectStage(stage);
        try
        {
            if (ThrowingGameCameraSnapshot.Take(_view) is { } snapshot)
            {
                Change(Settings.Capture(stage, EditingPose(stage), snapshot.Encoded));
                _editingPoses[(int)stage] = null;
                _cards[(int)stage].Image.Source = snapshot.Bitmap;
                RefreshCards();
                SetStatus("Captured", T(stage.ToString()));
                return;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or COMException)
        {
            Trace.TraceWarning("Throwing game camera snapshot: {0}.", error.GetType().Name);
        }
        SetStatus("CaptureFailed");
    }

    private void RefreshCards()
    {
        var playing = _timer.IsEnabled;
        foreach (var card in _cards)
        {
            var phase = T(card.Stage.ToString());
            card.Title.Text = Format("StepTitle", (int)card.Stage + 1, phase);
            card.Select.SetResourceReference(Button.BorderBrushProperty, card.Stage == _stage ? "AccentBrush" : "LineBrush");
            AutomationProperties.SetName(card.Select, card.Title.Text);
            AutomationProperties.SetItemStatus(card.Select, card.Stage == _stage ? T("Selected") : "");
            card.Select.IsEnabled = !playing;
            card.Fix.Content = T("Fix");
            AutomationProperties.SetName(card.Fix, T("Fix") + " · " + phase);
            card.Fix.IsEnabled = !playing && _trial is not null && _playback.CanCapture;
            var hasImage = card.Image.Source is not null;
            card.Image.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(card.Image, T("Snapshot") + " · " + phase);
            card.Placeholder.Visibility = hasImage ? Visibility.Collapsed : Visibility.Visible;
            card.Placeholder.Text = T("NoSnapshot");
            var edited = _editingPoses[(int)card.Stage] is not null;
            card.State.Visibility = edited || hasImage ? Visibility.Visible : Visibility.Collapsed;
            card.State.Text = edited ? T("Edited") : "✓";
            AutomationProperties.SetName(card.State, edited ? T("Edited") : T("Fixed"));
            if (edited) card.State.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            else card.State.Foreground = ConfirmedBrush;
        }
    }

    private sealed record CameraCard(ThrowingGameCameraStage Stage, Button Select, TextBlock Title,
        TextBlock Placeholder, Image Image, Button Fix, TextBlock State);
}
