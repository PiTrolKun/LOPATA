using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Image = System.Windows.Controls.Image;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private void OpenProjects()
    {
        ScenarioProjectRow RowFor(ProfessionalImageProject project) =>
            new(project.RootFolder, project.Name, project.CreatedAt, project.Versions.Count + project.Candidates.Count, true, true);
        var commands = new ScenarioProjectCommands("ProfessionalImage.Projects", key => _localize("Music.Projects." + key),
            () => !CanLeave() || Pending is not null,
            () => _project is { } project ? RowFor(project) : new("", T("DefaultName"), DateTimeOffset.Now, 0, false, false),
            () => _store.List().Select(RowFor).ToArray(),
            () => { if (_project is null) CreateProject(); else _store.Save(_project); },
            CreateProject, folder => SetProject(_store.Open(folder)), name =>
            {
                if (_project is null || string.IsNullOrWhiteSpace(name)) return;
                var oldName = _project.Name;
                _project.Name = name.Trim();
                try { _store.Save(_project); }
                catch { _project.Name = oldName; throw; }
                Refresh();
            }, ErrorText: _localize);
        new ScenarioProjectsWindow(commands) { Owner = OwnerWindow }.ShowDialog();
    }

    private void CreateProject()
    {
        var dialog = NewDialog("NewProject", 490);
        var input = new TextBox { Text = T("DefaultName"), MaxLength = 100 };
        var model = new ComboBox
        {
            DisplayMemberPath = nameof(Choice.Name),
            ItemsSource = _model.ItemsSource,
            SelectedIndex = Math.Max(0, _model.SelectedIndex)
        };
        var pane = new StackPanel { Margin = new(16) };
        pane.Children.Add(LabeledDimension("ProjectName", input));
        pane.Children.Add(LabeledDimension("MainModel", model));
        var create = ButtonFor("Create", () => dialog.DialogResult = true);
        create.IsDefault = true;
        pane.Children.Add(Row(create, ButtonFor("Cancel", dialog.Close)));
        dialog.Content = pane;
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        if (dialog.ShowDialog() == true && model.SelectedItem is Choice item)
            SetProject(_store.Create(input.Text, item.Id));
    }

    private Window NewDialog(string key, double width)
    {
        var window = new Window { Owner = OwnerWindow };
        MusicWishUi.PrepareWindow(window, T(key), "ProfessionalImage." + key + ".Dialog", width);
        return window;
    }

    private void ChangeModel()
    {
        if (_refreshing || _project is not { } project || _model.SelectedItem is not Choice choice) return;
        var old = project.ModelId;
        project.ModelId = choice.Id;
        try { _store.Save(project); }
        catch { project.ModelId = old; Refresh(); throw; }
        RefreshToolExecutor();
        RefreshMoveObjectModelMenu();
        UpdateCommands();
    }

    private void RefreshModelMenu(ProfessionalImageOperation operation, Button button, string? overrideKey = null)
    {
        button.ContextMenu = null;
        if (_project is not { } project) return;
        var key = overrideKey ?? ModelOverrideKey(operation);
        project.Overrides.TryGetValue(key, out var overridden);
        var active = EffectiveModel(project, key);
        if (operation == ProfessionalImageOperation.Generate)
        {
            var ideogram = IdeogramSession.Supports(active);
            _widthSlider.TickFrequency = _heightSlider.TickFrequency =
                _widthSlider.SmallChange = _heightSlider.SmallChange = ideogram ? 16 : 64;
            _widthSlider.Maximum = _heightSlider.Maximum = ImageGenerationCatalog.Get(active).MaximumSide;
            _width.ToolTip = _height.ToolTip = ideogram ? _localize("Generation.Ideogram.Limits") : null;
        }
        button.ToolTip = string.Format(T("ExecutorTooltip"), AutomationProperties.GetName(button), ModelName(active));
        AutomationProperties.SetHelpText(button, (string)button.ToolTip);
        var menu = new ContextMenu();
        AddMenuItem(T("FromDefault"), null, !ProfessionalImageExecutor.Profiles.Contains(overridden));
        foreach (var profile in ProfessionalImageExecutor.Profiles)
            AddMenuItem(ModelName(profile), profile, overridden == profile);
        button.ContextMenu = menu;

        void AddMenuItem(string text, string? id, bool isChecked)
        {
            var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = isChecked };
            item.Click += (_, _) => Safe(() =>
            {
                if (id is null) project.Overrides.Remove(key);
                else project.Overrides[key] = id;
                try { _store.Save(project); }
                catch
                {
                    if (overridden is null) project.Overrides.Remove(key);
                    else project.Overrides[key] = overridden;
                    throw;
                }
                RefreshModelMenu(operation, button, overrideKey);
                UpdateCommands();
            });
            menu.Items.Add(item);
        }
    }

    private string ModelOverrideKey(ProfessionalImageOperation operation) =>
        operation == ProfessionalImageOperation.Edit && !ManualTask ? $"Edit.{SelectedTask.Kind}" : operation.ToString();

    private string EffectiveModel(ProfessionalImageProject project, ProfessionalImageOperation operation) =>
        EffectiveModel(project, ModelOverrideKey(operation));

    private static string EffectiveModel(ProfessionalImageProject project, string overrideKey) =>
        project.Overrides.TryGetValue(overrideKey, out var model) && ProfessionalImageExecutor.Profiles.Contains(model)
            ? model : project.ModelId;

    private void ConfigureImportMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _import, Template = FlatListTemplates.Menu,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.SetResourceReference(ContextMenu.BackgroundProperty, "PanelBrush");
        menu.SetResourceReference(ContextMenu.ForegroundProperty, "TextPrimaryBrush");
        var basis = Item("ImportAsBasis", asLayer: false);
        var layer = Item("ImportAsLayer", asLayer: true);
        menu.Items.Add(basis);
        menu.Items.Add(layer);
        menu.Opened += (_, _) =>
        {
            basis.IsEnabled = _import.IsEnabled;
            layer.IsEnabled = _layersEditable;
        };
        _import.ContextMenu = menu;

        MenuItem Item(string key, bool asLayer)
        {
            var item = new MenuItem { Header = T(key), Template = FlatListTemplates.Item };
            AutomationProperties.SetAutomationId(item, "ProfessionalImage." + key);
            item.Click += (_, _) => RunUiAsync(() => ImportAsync(asLayer));
            return item;
        }
    }

    private void OpenImportMenu() => _import.ContextMenu.IsOpen = true;

    private async Task ImportAsync(bool asLayer)
    {
        if (_project is not { } project || !_import.IsEnabled || asLayer && !_layersEditable) return;
        var processor = new ImageUtilityProcessor();
        var filter = await ProfessionalImageImport.FilterAsync(T("ImportFilter"), processor, ApplicationBackgroundOperations.ExitToken);
        if (!ReferenceEquals(project, _project) || !_import.IsEnabled || asLayer && !_layersEditable) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = filter, CheckFileExists = true
        };
        if (dialog.ShowDialog(OwnerWindow) != true || !ReferenceEquals(project, _project) || asLayer && !_layersEditable) return;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        UpdateCommands();
        try
        {
            ProfessionalImageVersion version;
            if (Path.GetExtension(dialog.FileName).Equals(".svg", StringComparison.OrdinalIgnoreCase))
                version = await _store.ImportSvgAsync(project, dialog.FileName, asLayer, attempt.Token, keepCanvas: _sceneRefinement);
            else
            {
                var source = await ProfessionalImageImport.ReadAsync(dialog.FileName, processor, attempt.Token);
                attempt.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(project, _project)) return;
                version = asLayer ? _store.ImportLayer(project, source, keepCanvas: _sceneRefinement) : _store.Import(project, source);
            }
            ShowAccepted();
            if (_sceneRefinement) ChooseSceneTool(EditTask.Manual);
            else SelectLayerRows([ProfessionalImageStore.LayersFor(version)[0].Id]);
            _status.Text = T(asLayer ? "LayerImported" : "Imported");
        }
        finally
        {
            _attempt = null;
            UpdateCommands();
        }
    }

    private void ShowPins(ProfessionalImageProject project)
    {
        for (var i = 0; i < project.Pins.Count; i++)
        {
            var pin = project.Pins[i];
            _pins.Items.Add(new Choice(pin.Id, string.Format(T("PinNumber"), i + 1) + $" · {pin.Region.Width} × {pin.Region.Height}"));
        }
    }

    private void ShowAccepted()
    {
        var fromPreview = _candidate is not null || _viewVersion is not null;
        _candidate = null;
        _viewVersion = null;
        ClearSelection();
        if (fromPreview && _lastBasisSelection is { } last && last.VersionId == _project?.CurrentVersionId)
            _region = last.Region;
        if (CreatingTool && _project?.CurrentVersion is not null) SelectCanvasTool(EditTask.Manual);
        Refresh();
    }

    private (string VersionId, ProfessionalImageRegion Region)? _lastBasisSelection;

    private void RememberBasisSelection()
    {
        if (AllowsCanvasExpansion && _project?.CurrentVersionId is { } id)
            _lastBasisSelection = _region is { } region ? (id, region) : null;
    }

    private void AddPin()
    {
        if (CanMarkPixels && _project is { } project && _region is { } region)
        {
            _store.AddPin(project, region);
            ClearSelection();
            Refresh();
        }
    }

    private void RemovePin()
    {
        if (_project is { } project && _pins.SelectedItem is Choice pin)
        {
            _store.RemovePin(project, pin.Id);
            Refresh();
        }
    }

    private void SaveAppearance()
    {
        if (!CanMarkPixels || _project is not { CurrentVersion: { } version } project || _region is not { } region) return;
        var dialog = NewDialog("KeepAppearance", 490);
        var input = new TextBox { Text = project.Appearance?.Description ?? "", MaxLength = 1000 };
        var pane = new StackPanel { Margin = new(16) };
        pane.Children.Add(LabeledDimension("AppearanceHint", input));
        var apply = ButtonFor("Confirm", () => dialog.DialogResult = true);
        apply.IsDefault = true;
        pane.Children.Add(Row(apply, ButtonFor("Unpin", () => { input.Clear(); dialog.DialogResult = true; }), ButtonFor("Cancel", dialog.Close)));
        dialog.Content = pane;
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        if (dialog.ShowDialog() != true) return;
        var saved = project.Appearance;
        project.Appearance = string.IsNullOrWhiteSpace(input.Text) ? null : new(version.Id, region, input.Text.Trim());
        try { _store.Save(project); }
        catch { project.Appearance = saved; throw; }
        ClearSelection();
        RefreshCanvas();
        UpdateCommands();
        _status.Text = T(project.Appearance is null ? "AnchorRemoved" : "AnchorSaved");
    }

    private void Undo()
    {
        if (_project is not { } project) return;
        _store.Undo(project);
        ShowAccepted();
    }

    private void Branch()
    {
        if (_project is not { } project || _viewVersion is not { } version) return;
        _store.SetCurrentVersion(project, version.Id);
        ShowAccepted();
    }

    private void Accept(bool partial, bool allowCommit)
    {
        if (_project is not { } project || _candidate is not { } candidate) return;
        var region = partial ? _region : null;
        if (partial && region is null) return;
        if (allowCommit)
        {
            var version = _store.Accept(project, candidate, region);
            ShowAccepted();
            if (_sceneRefinement && candidate.TransparentLayer) SelectNewSceneLayer(version);
            _status.Text = T("ResultApplied");
            return;
        }
        var preview = _store.PreviewAcceptance(project, candidate, region);
        var dialog = NewDialog("CheckResult", 820);
        dialog.Height = 670;
        dialog.MinHeight = 350;
        var content = new DockPanel { Margin = new(14) };
        var info = new TextBlock();
        var preferNew = new CheckBox { Content = T("UseNew"), IsChecked = true };
        var image = new Image { Stretch = Stretch.Uniform };
        var apply = ButtonFor("AcceptFull", () => dialog.DialogResult = true);
        apply.IsDefault = true;
        var bottom = new StackPanel { Margin = new(0, 8, 0, 0) };
        if (IsBackgroundPreset(candidate))
            bottom.Children.Add(new TextBlock { Text = T("TaskBackgroundPreview"), TextWrapping = TextWrapping.Wrap });
        bottom.Children.Add(info);
        if (preview.OverlapPixels > 0) bottom.Children.Add(preferNew);
        bottom.Children.Add(Row(apply, ButtonFor("Cancel", dialog.Close)));
        DockPanel.SetDock(bottom, Dock.Bottom);
        content.Children.Add(bottom);
        content.Children.Add(image);
        dialog.Content = content;
        ShowPreview(preview);
        preferNew.Checked += (_, _) => Safe(() => ShowPreview(_store.PreviewAcceptance(project, candidate, region)));
        preferNew.Unchecked += (_, _) => Safe(() => ShowPreview(_store.PreviewAcceptance(project, candidate, region, preferCandidate: false)));
        if (dialog.ShowDialog() == true)
        {
            _store.Accept(project, candidate, region, preferCandidate: preferNew.IsChecked == true);
            ShowAccepted();
            _status.Text = T("ResultApplied");
        }

        void ShowPreview(ProfessionalImageAcceptancePreview result)
        {
            image.Source = result.Bitmap;
            info.Text = string.Format(T("Composition"), result.ChangedPixels, result.ProtectedPixels, result.OverlapPixels);
            apply.IsEnabled = result.ChangedPixels > 0;
        }
    }

    private async Task ExportAsync()
    {
        if (_project is not { CurrentVersion: { } version } project) return;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        UpdateCommands();
        try
        {
            var processor = new ImageUtilityProcessor();
            var formats = (!_sceneRefinement && processor.IsAvailable ? await processor.GetFormatsAsync(attempt.Token) : [])
                .Where(format => format.Id != "png").Prepend(ImageUtilityFormats.Get("png")).ToArray();
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = string.Join("|", formats.Select(FormatFilter)), DefaultExt = ".png", AddExtension = true,
                FileName = Path.GetFileNameWithoutExtension(project.Name)
            };
            if (dialog.ShowDialog(OwnerWindow) != true) return;
            var destination = dialog.FileName;
            if (string.IsNullOrEmpty(Path.GetExtension(destination)))
                destination = Path.ChangeExtension(destination, formats[dialog.FilterIndex - 1].Extension);
            var chosen = ImageUtilityFormats.Get(Path.GetExtension(destination).TrimStart('.'));
            if (!formats.Any(format => format.Id == chosen.Id))
                throw new InvalidDataException("ImageUtility.Error.Format");
            await ProfessionalImageExport.WriteAsync(_store, project, version, destination, _metadataAuthor(), processor,
                attempt.Token, scenario: _sceneRefinement ? "throwing-games/scene-refinement" : ProfessionalImageExecutor.Scenario);
            _status.Text = T("Exported");
        }
        catch (ImageUtilityException error)
        {
            _status.Text = error.MessageKey == "ImageUtility.Error.Processing" ? T("ExportFailed") : _localize(error.MessageKey);
        }
        finally
        {
            _attempt = null;
            UpdateCommands();
        }

        static string FormatFilter(ImageUtilityFormat format)
        {
            var patterns = format.Id switch { "jpeg" => "*.jpg;*.jpeg", "tiff" => "*.tif;*.tiff", _ => "*." + format.Extension };
            return $"{format.Id.ToUpperInvariant()} ({patterns})|{patterns}";
        }
    }
}
