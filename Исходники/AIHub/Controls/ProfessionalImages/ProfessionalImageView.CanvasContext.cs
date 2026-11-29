using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly TextBlock _canvasContext = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _canvasAction = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Right };
    private readonly CheckBox _showPins = new() { IsChecked = true };
    private (string? CandidateId, string? VersionId) _pinDisplay;

    private StackPanel BuildCanvasHeader()
    {
        var header = new DockPanel { Margin = new(0, 0, 0, 4) };
        _canvasContext.Margin = new(0, 0, 12, 0);
        _canvasContext.VerticalAlignment = VerticalAlignment.Center;
        _viewAccepted.Margin = new(0, 0, 10, 0);
        _viewAccepted.MinHeight = 30;
        _viewAccepted.Padding = new(9, 4, 9, 4);
        _canvasAction.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(_canvasContext, "ProfessionalImage.CanvasContext");
        AutomationProperties.SetAutomationId(_canvasAction, "ProfessionalImage.CanvasAction");
        header.Children.Add(_canvasContext);
        header.Children.Add(_viewAccepted);
        header.Children.Add(_canvasAction);
        var toolbar = new StackPanel();
        toolbar.Children.Add(header);
        toolbar.Children.Add(BuildMouseTools());
        toolbar.Children.Add(BuildToolActions());
        toolbar.Children.Add(BuildObjectPlacementActions());
        return toolbar;
    }

    private void RefreshCanvasContext()
    {
        _canvasContext.Text = CanvasContextLabel();
        var viewing = (_candidate?.Id, _viewVersion?.Id);
        if (viewing != _pinDisplay)
        {
            ResetCanvasWheelZoom();
            _pinDisplay = viewing;
            _showPins.IsChecked = _candidate is null && _viewVersion is null;
        }
        RefreshObjectPlacement();
        UpdateCanvasMouseHint();
        UpdateCanvasAction();
    }

    private string CanvasContextLabel()
    {
        if (_project is not { } project || _canvasImage.Source is null) return T("CanvasNoBasis");
        if (_candidate is { } candidate) return string.Format(T("VariantNumber"), VariantNumber(project, candidate));
        if (_viewVersion is { } version)
        {
            for (var index = 0; index < project.Versions.Count; index++)
                if (project.Versions[index].Id == version.Id)
                    return string.Format(T("RevisionNumber"), index + 1);
        }
        return T("CanvasBasis");
    }

    private void UpdateCanvasAction()
    {
        _dimensions.Visibility = CreatingTool && _project is not null ? Visibility.Visible : Visibility.Collapsed;
        var detail = CanvasActionLabel();
        if (_canvasAction.Text == detail) return;
        _canvasAction.Text = detail;
        _canvasAction.ToolTip = detail.Length > 0 ? detail : null;
    }

    private string CanvasActionLabel()
    {
        if (_canvasImage.Source is not BitmapSource bitmap) return "";
        if (!AllowsCanvasExpansion || _project is not { CurrentVersion: { } source } project)
            return string.Format(T("CanvasImageSize"), bitmap.PixelWidth, bitmap.PixelHeight);

        var task = SelectedTask;
        var maximumSide = ImageGenerationCatalog.Get(EffectiveModel(project, ProfessionalImageOperation.Edit)).MaximumSide;
        if (task.Kind is EditTask.Manual or EditTask.Expand && IsExpansionSelection && _region is { } frame)
        {
            try
            {
                if (ProfessionalImageExpansion.FromSelection(source.Width, source.Height, frame) is { } expansion)
                    return expansion.Width > maximumSide || expansion.Height > maximumSide
                        ? string.Format(T("ExpansionTooLarge"), expansion.Width, expansion.Height, maximumSide)
                        : string.Format(T("CanvasExpansionSize"), expansion.Width, expansion.Height);
            }
            catch (InvalidDataException) { return T("ExpansionInvalid"); }
        }
        var portrait = task.Kind == EditTask.FullBody ? FullBodyFrame(source, maximumSide) : null;
        return string.Format(T("CanvasActionSize"), task.Name, portrait?.Width ?? source.Width, portrait?.Height ?? source.Height);
    }
}
