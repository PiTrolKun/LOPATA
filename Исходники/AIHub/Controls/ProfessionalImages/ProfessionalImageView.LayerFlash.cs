using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Image = System.Windows.Controls.Image;
using Button = System.Windows.Controls.Button;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly Image _layerFlash = new() { Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private string? _layerFlashClicked;
    private CancellationTokenSource? _layerFlashRequest;
    private long _layerFlashRevision;

    private void ConfigureLayerFlash()
    {
        AutomationProperties.SetAutomationId(_layerFlash, "ProfessionalImage.LayerFlash");
        _imageFrame.Children.Insert(2, _layerFlash);
        _layerList.PreviewMouseLeftButtonDown += (_, e) =>
            _layerFlashClicked = FlashRowAt(e)?.Layer.Id;
        _layerList.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            var id = _layerFlashClicked;
            _layerFlashClicked = null;
            if (id is not null && FlashRowAt(e)?.Layer.Id == id)
                FlashLayerAsync(id);
        }), handledEventsToo: true);
        Unloaded += (_, _) => ClearLayerFlash();
    }

    private LayerRow? FlashRowAt(MouseButtonEventArgs e)
    {
        if (LayerItemAt(e.OriginalSource) is not { Content: LayerRow row } container) return null;
        for (var node = e.OriginalSource as DependencyObject; node is not null && node != container;)
        {
            if (node is Button) return null;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return row;
    }

    private async void FlashLayerAsync(string id)
    {
        ClearLayerFlash();
        if (_project is not { } project || _layerVersion is not { } version || _candidate is not null ||
            _canvasImage.Source is null || ObjectPlacementIsDraft) return;
        var revision = _layerFlashRevision;
        var color = (TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? System.Windows.Media.Colors.DeepSkyBlue;
        using var request = new CancellationTokenSource();
        _layerFlashRequest = request;
        try
        {
            var bitmap = await Task.Run(() => _store.ReadLayerFlash(project, version, id, color.R, color.G, color.B, request.Token), request.Token);
            if (revision != _layerFlashRevision || !ReferenceEquals(_project, project) || !ReferenceEquals(_layerVersion, version) ||
                _candidate is not null || bitmap is null) return;
            _layerFlash.Source = bitmap;
            _layerFlash.Visibility = Visibility.Visible;
            var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(.48, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(.48, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(275))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(850))));
            fade.Completed += (_, _) =>
            {
                if (revision == _layerFlashRevision) ClearLayerFlash();
            };
            _layerFlash.BeginAnimation(OpacityProperty, fade);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (revision == _layerFlashRevision) _status.Text = _localize(error.Message);
        }
        finally
        {
            if (ReferenceEquals(_layerFlashRequest, request)) _layerFlashRequest = null;
        }
    }

    private void ClearLayerFlash()
    {
        _layerFlashRevision++;
        _layerFlashRequest?.Cancel();
        _layerFlashRequest = null;
        _layerFlash.BeginAnimation(OpacityProperty, null);
        _layerFlash.Source = null;
        _layerFlash.Visibility = Visibility.Collapsed;
    }
}
