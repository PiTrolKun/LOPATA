using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Controls.Characters;
using AIHub.Services.Characters;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly ComboBox _referenceChoice = new() { Margin = new(3), MinHeight = 32 };
    private readonly ComboBox _referenceKind = new() { Margin = new(3), MinHeight = 32 };
    private ExampleTextInput? _referenceRoleInput;
    private Grid? _promptAndReferences;
    private FrameworkElement? _referenceMeaningPanel;
    private System.Windows.Controls.Button? _castReview;
    private int _referenceIndex;
    private bool _loadingReference;
    private SongClipReference[] DisplayedReferences => _generationAttempt is { } attempt
        ? SongClipReferences.For(attempt) : SongClipReferences.For(_project);

    private FrameworkElement BuildReferenceMeaning()
    {
        var panel = new DockPanel { Margin = new(8, 0, 0, 0) };
        AutomationProperties.SetAutomationId(panel, "SongClip.ReferenceMeaningPanel");
        var title = Label("ReferenceExplanation"); title.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(title, Dock.Top); panel.Children.Add(title);
        _directionEdit = Button("DirRef.Edit", () => _ = EditDirectionReferenceAsync(), "DirRef.Open");
        _castReview = Button("Cast.Recheck", () => _ = ReviewSelectedCastAsync(), "Cast.Recheck");
        var editing = new DockPanel();
        DockPanel.SetDock(_castReview, Dock.Right);
        editing.Children.Add(_castReview);
        editing.Children.Add(_directionEdit);
        DockPanel.SetDock(editing, Dock.Top);
        panel.Children.Add(editing);
        var type = _legacyType = new DockPanel();
        var question = Label("ReferenceKindQuestion"); question.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(question, Dock.Left); type.Children.Add(question);
        foreach (var kind in new[] { "", "performer", "world", "object" })
            _referenceKind.Items.Add(new ComboBoxItem { Tag = kind, Content = ReferenceKindName(kind) });
        AutomationProperties.SetAutomationId(_referenceKind, "SongClip.ReferenceKind");
        AutomationProperties.SetName(_referenceKind, _l("SongClip.ReferenceKindQuestion"));
        type.Children.Add(_referenceKind); DockPanel.SetDock(type, Dock.Top); panel.Children.Add(type);
        var role = Label("ReferenceRoleQuestion"); DockPanel.SetDock(role, Dock.Top); panel.Children.Add(role);
        _referenceRoleInput = new(_l("SongClip.ReferenceRoleQuestion"), _l("SongClip.ReferenceRoleExample"),
            "SongClip.ReferenceRole", multiline: true);
        _referenceRoleInput.Input.Height = double.NaN;
        _referenceRoleInput.Input.Loaded += (sender, _) => LiterarySpellChecking.Enable((TextBox)sender, _l("VideoPrep.SpellingLanguage"));
        panel.Children.Add(_referenceRoleInput);
        AutomationProperties.SetAutomationId(_referenceChoice, "SongClip.ReferenceSelection");
        AutomationProperties.SetName(_referenceChoice, _l("SongClip.ReferenceSelection"));
        _referenceChoice.SelectionChanged += (_, _) => {
            if (_loadingReference || _referenceChoice.SelectedIndex < 0) return;
            _referenceIndex = _referenceChoice.SelectedIndex; RefreshReference();
        };
        _referenceKind.SelectionChanged += (_, _) => CaptureReferenceMeaning();
        _referenceRoleInput.Input.TextChanged += (_, _) => CaptureReferenceMeaning();
        return panel;
    }

    private string ReferenceKindName(string kind) => _l("SongClip." + (kind switch {
        "performer" => "ReferencePerformer", "world" => "ReferenceWorld", "object" => "ReferenceObject",
        _ => "ReferenceUnspecified"
    }));

    private void LoadReferenceMeaning(SongClipReference[] references)
    {
        var selected = references.Length == 0 ? null : references[_referenceIndex];
        var directed = selected?.Direction is not null || IsNewDirection && _generationAttempt is null;
        if (_legacyType is not null) _legacyType.Visibility = directed ? Visibility.Collapsed : Visibility.Visible;
        if (_directionEdit is not null)
        {
            _directionEdit.Visibility = directed ? Visibility.Visible : Visibility.Collapsed;
            _directionEdit.IsEnabled = IsNewDirection && !_busy && !OwnOperation && _generationAttempt is null && _referenceKind.IsEnabled;
            if (_castReview is not null)
            {
                _castReview.IsEnabled = _directionEdit.IsEnabled;
                _castReview.Visibility = directed && _generationAttempt is null && SongClipCast.CanReview(references, _referenceIndex)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        _referenceKind.SelectedItem = _referenceKind.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(item => (string)item.Tag == (selected?.Kind ?? ""));
        if (_referenceRoleInput is not null)
        {
            _referenceRoleInput.Input.IsReadOnly = directed || !_referenceKind.IsEnabled;
            _referenceRoleInput.Input.Text = selected?.Description ?? "";
        }
    }

    private void CaptureReferenceMeaning()
    {
        if (_loading || _loadingReference || _busy || _referenceRoleInput is null) return;
        var references = SongClipReferences.For(_project).ToArray();
        if (_referenceIndex < 0 || _referenceIndex >= references.Length) return;
        if (IsNewDirection || references[_referenceIndex].Direction is not null) return;
        var kind = (_referenceKind.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        references[_referenceIndex] = references[_referenceIndex] with { Kind = kind, Description = _referenceRoleInput.Input.Text };
        _project.References = references; _project.Reference = references[0].File;
        _reference.Text = $"{_referenceIndex + 1}. {ReferenceKindName(kind)}";
        if (_referenceChoice.Items.Count > _referenceIndex && _referenceChoice.Items[_referenceIndex] is ComboBoxItem item)
            item.Content = _reference.Text;
        _saveTimer.Stop(); _saveTimer.Start();
    }

    private void RefreshReferenceSplit()
    {
        if (_promptAndReferences is null || _referenceMeaningPanel is null) return;
        var split = DisplayedReferences.Length != 0;
        _promptAndReferences.ColumnDefinitions[1].Width = split ? new(1, GridUnitType.Star) : new(0);
        _referenceMeaningPanel.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetReferenceInputs(bool enabled, bool canRead)
    {
        _referenceChoice.IsEnabled = canRead; _referenceKind.IsEnabled = enabled;
        if (_directionEdit is not null) _directionEdit.IsEnabled = enabled && IsNewDirection;
        if (_castReview is not null) _castReview.IsEnabled = enabled && IsNewDirection;
        if (_pickCharacter is not null) _pickCharacter.IsEnabled = enabled;
        if (_referenceRoleInput is not null)
        {
            _referenceRoleInput.Input.IsEnabled = canRead;
            _referenceRoleInput.Input.IsReadOnly = !enabled || IsNewDirection;
        }
    }

    private void RemoveSelectedReference()
    {
        if (_busy || !Checkpoint()) return;
        var references = SongClipReferences.For(_project);
        if (references.Length == 0) return;
        _project.References = references.Where((_, index) => index != _referenceIndex).ToArray();
        _project.Reference = _project.References.FirstOrDefault()?.File ?? "";
        RefreshReference(); Checkpoint();
    }

    private async Task ImportReference()
    {
        if (_busy) return;
        var files = new Microsoft.Win32.OpenFileDialog { Filter = "Image|*.png;*.jpg;*.jpeg;*.webp", Multiselect = true };
        if (files.ShowDialog(Window.GetWindow(this)) != true || !Checkpoint()) return;
        _busy = true; SetInputs(false); RefreshActions();
        try {
            foreach (var file in files.FileNames) {
                if ((!IsMotion || !SongClipModes.IsMontage(_loadedH3Mode)) && SongClipReferences.For(_project).Length >= SongClipReferences.MaximumCount) {
                    _status.Text = _l("SongClip.ReferenceLimit"); break;
                }
                if (IsNewDirection)
                {
                    if (!await ImportDirectionFileAsync(file, ApplicationBackgroundOperations.ExitToken)) break;
                    continue;
                }
                var question = new SongClipReferenceWindow(Window.GetWindow(this), _l, file);
                if (question.ShowDialog() != true) break;
                await AddReferenceAsync(file, question.ChosenKind, question.Description, ApplicationBackgroundOperations.ExitToken);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _status.Text = FormatEngineProgress(error.Message); }
        finally { _busy = false; SetInputs(true); LoadFields(); }
    }

    private async Task ImportCharacterAsync()
    {
        if (_busy || !Checkpoint()) return;
        var project = _project;
        if (CharacterPickerWindow.Pick(Window.GetWindow(this), _l, id => SongClipReferences.For(project)
            .Where(item => item.CharacterId == id).Select(item => item.CharacterImageId).ToArray()) is not { } selection) return;
        _busy = true; SetInputs(false); RefreshActions();
        try
        {
            var references = await CharacterProjectImports.SongClipAsync(_store, project, selection,
                IsMotion && SongClipModes.IsMontage(_loadedH3Mode), _l, ApplicationBackgroundOperations.ExitToken);
            if (!ReferenceEquals(project, _project) || references.Length == 0) return;
            if (IsNewDirection) await ImportDirectionCharacterAsync(references);
            else SaveReferences(references, references.Length - 1);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _status.Text = FormatEngineProgress(error.Message); }
        finally { _busy = false; SetInputs(true); LoadFields(); }
    }

    internal async Task AddReferenceAsync(string file, string kind, string description, CancellationToken token)
    {
        if (kind is not ("performer" or "world" or "object") || string.IsNullOrWhiteSpace(description))
            throw new InvalidDataException(SongClipReferences.Invalid);
        var references = SongClipReferences.For(_project).ToList();
        if ((!IsMotion || !SongClipModes.IsMontage(_loadedH3Mode)) && references.Count >= SongClipReferences.MaximumCount)
            throw new InvalidDataException("SongClip.ReferenceLimit");
        var relative = await _store.ImportAsync(_project.Id, file, token);
        var index = references.FindIndex(reference => reference.File == relative);
        if (IsNewDirection)
        {
            var prior = index < 0 ? null : references[index];
            var defaults = new SongClipDirectionCard { Category = kind, Role = kind == "performer" ? "leadVocal" : "none" };
            var card = prior?.Direction is { } previous && prior.Kind == kind ? previous : defaults;
            var entry = SongClipDirectionReference.Create(relative, description, card) with
                { CharacterId = prior?.CharacterId, CharacterImageId = prior?.CharacterImageId };
            if (SongClipDirectionReference.Active(entry) is null)
                entry = entry with { Direction = entry.Direction! with { Reading = null } };
            SaveDirectionReference(entry);
            return;
        }
        if (index < 0) { index = references.Count; references.Add(new(relative, kind, description.Trim())); }
        else references[index] = new(relative, kind, description.Trim());
        SaveReferences(references.ToArray(), index);
        RefreshReference();
    }

    private void SaveReferences(SongClipReference[] references, int index)
    {
        var old = _project.References;
        var first = _project.Reference;
        var selected = _project.NewDirection;
        _project.References = references;
        _project.Reference = references[0].File;
        _project.NewDirection = IsNewDirection;
        try { _store.Save(_project); }
        catch
        {
            _project.References = old; _project.Reference = first;
            _project.NewDirection = selected;
            throw;
        }
        _referenceIndex = index;
    }
}
