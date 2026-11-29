using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly ProfessionalImageObjectLibrary _library;

    private void SaveObject()
    {
        var candidate = _candidate;
        var selection = CanMarkPixels ? _region : null;
        if (_project is not { } project || (candidate is null && selection is null) || PreviewSource(project) is not { } source) return;
        var wholeVariant = selection is null;
        var versionId = candidate is null
            ? (_viewVersion ?? project.CurrentVersion)?.Id
            : candidate.SourceVersionId is not null && CanCompose(project, candidate)
                ? project.CurrentVersionId : candidate.SourceVersionId;
        var provenance = candidate?.Provenance ?? (_viewVersion ?? project.CurrentVersion)?.Provenance;
        var window = NewDialog(wholeVariant ? "SaveVariantToLibrary" : "SaveObject", 480);
        window.MinHeight = 0;
        window.SizeToContent = SizeToContent.Height;
        var variantNumber = candidate is null ? 0 : VariantNumber(project, candidate);
        var suggestion = SuggestedName();
        var input = new TextBox { Text = suggestion, MaxLength = 120 };
        var body = new StackPanel { Margin = new(14) };
        FrameworkElement scope;
        if (candidate is not null && selection is not null)
        {
            var choices = new ComboBox
            {
                ItemsSource = new[] { T("LibraryWholeVariant"), T("LibrarySelectedFragment") },
                SelectedIndex = 1
            };
            choices.SelectionChanged += (_, _) =>
            {
                wholeVariant = choices.SelectedIndex == 0;
                var nextSuggestion = SuggestedName();
                if (input.Text == suggestion) input.Text = nextSuggestion;
                suggestion = nextSuggestion;
            };
            scope = choices;
        }
        else scope = new TextBlock { Text = T(wholeVariant ? "LibraryWholeVariant" : "LibrarySelectedFragment") };
        AutomationProperties.SetAutomationId(scope, "ProfessionalImage.LibrarySaveScope");
        AutomationProperties.SetAutomationId(input, "ProfessionalImage.LibraryObjectName");
        body.Children.Add(LabeledDimension("LibrarySaveScope", scope));
        body.Children.Add(LabeledDimension("ObjectName", input));
        var save = ButtonFor("Confirm", () => window.DialogResult = true);
        save.IsDefault = true;
        body.Children.Add(Row(save, ButtonFor("Cancel", window.Close)));
        window.Content = body;
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        if (window.ShowDialog() != true) return;
        var region = wholeVariant
            ? new ProfessionalImageRegion(0, 0, source.PixelWidth, source.PixelHeight)
            : selection!;
        var mask = _store.ReadMask(project, region, source.PixelWidth, source.PixelHeight);
        var objectSelection = wholeVariant ? null : _objectSelection;
        _library.Save(input.Text, source, mask, project.Id, versionId, candidate?.Id,
            objectSelection?.ModelId, objectSelection?.ModelRevision, sourceProvenance: provenance);
        _status.Text = T(wholeVariant ? "VariantSavedToLibrary" : "ObjectSaved");

        string SuggestedName() => variantNumber > 0
            ? string.Format(T(wholeVariant ? "VariantNumber" : "LibraryVariantFragmentName"), variantNumber)
            : T("ObjectDefaultName");
    }

    private void OpenObjectLibrary()
    {
        var window = NewDialog("ObjectLibrary", 840);
        window.Height = 620;
        var root = new Grid { Margin = new(14) };
        root.ColumnDefinitions.Add(new() { Width = new(245) });
        root.ColumnDefinitions.Add(new());
        var libraryPanel = new DockPanel { Margin = new(0, 0, 10, 0) };
        var projectPanel = new DockPanel { LastChildFill = true };
        var libraryList = ListStyle(new ListBox { DisplayMemberPath = nameof(ProfessionalImageLibraryObject.Name) }, 320, "LibraryItems");
        AutomationProperties.SetName(libraryList, T("ObjectLibrary"));
        var libraryItems = _library.List();
        libraryList.ItemsSource = libraryItems;
        var libraryObjects = libraryItems.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var references = ListStyle(new ListBox { DisplayMemberPath = nameof(Choice.Name) }, 125, "LibraryReferences");
        AutomationProperties.SetName(references, T("ProjectReferences"));
        RefreshReferences();
        var preview = new Image { Stretch = Stretch.Uniform, Margin = new(8) };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        Button add = null!, export = null!, remove = null!;
        add = ButtonFor("UseObjectReference", () => Check(() =>
        {
            if (libraryList.SelectedItem is not ProfessionalImageLibraryObject item || _project is not { } project) return;
            if (project.References.Any(reference => reference.ObjectOrigin?.ObjectId == item.Id)) return;
            _store.AddReference(project, _library.GetPath(item.Id), "object", objectOrigin: item.Origin, name: item.Name);
            RefreshReferences();
            message.Text = T("ObjectReferenceAdded");
            UpdateButtons();
        }));
        export = ButtonFor("ExportObject", () => Check(() =>
        {
            if (libraryList.SelectedItem is not ProfessionalImageLibraryObject item) return;
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", DefaultExt = ".png", AddExtension = true };
            if (dialog.ShowDialog(window) == true)
            {
                _library.Export(item.Id, dialog.FileName, _metadataAuthor());
                message.Text = T("Exported");
            }
        }));
        remove = ButtonFor("RemoveObjectReference", () => Check(() =>
        {
            if (_project is not { } project || references.SelectedItem is not Choice reference) return;
            _store.RemoveReference(project, reference.Id);
            RefreshReferences();
            UpdateButtons();
        }));
        libraryList.SelectionChanged += (_, _) => Check(() =>
        {
            preview.Source = libraryList.SelectedItem is ProfessionalImageLibraryObject item ? _library.GetImage(item.Id) : null;
            UpdateButtons();
        });
        references.SelectionChanged += (_, _) => UpdateButtons();
        AttachListCommandMenu(libraryList, "LibraryItems", add, export);
        AttachListCommandMenu(references, "LibraryReferences", remove);
        DockPanel.SetDock(libraryList, Dock.Top);
        libraryPanel.Children.Add(libraryList);
        var libraryButtons = Row(add, export);
        DockPanel.SetDock(libraryButtons, Dock.Top);
        libraryPanel.Children.Add(libraryButtons);
        var lower = new StackPanel();
        lower.Children.Add(GroupLabel("ProjectReferences"));
        lower.Children.Add(references);
        lower.Children.Add(remove);
        libraryPanel.Children.Add(lower);
        var footer = Row(message, ButtonFor("Cancel", window.Close));
        DockPanel.SetDock(footer, Dock.Bottom);
        projectPanel.Children.Add(footer);
        projectPanel.Children.Add(preview);
        Add(root, libraryPanel, 0, 0);
        Add(root, projectPanel, 0, 1);
        window.Content = root;
        if (libraryList.Items.Count > 0) libraryList.SelectedIndex = 0;
        else message.Text = T("ObjectLibraryEmpty");
        UpdateButtons();
        window.ShowDialog();

        void UpdateButtons()
        {
            export.IsEnabled = libraryList.SelectedItem is ProfessionalImageLibraryObject;
            add.IsEnabled = libraryList.SelectedItem is ProfessionalImageLibraryObject item && _project is { } project &&
                !project.References.Any(reference => reference.ObjectOrigin?.ObjectId == item.Id);
            remove.IsEnabled = _project is not null && references.SelectedItem is Choice;
        }

        void RefreshReferences()
        {
            references.ItemsSource = _project?.References
                .Select(reference => new Choice(reference.Id, ReferenceName(reference))).ToArray();
        }

        string ReferenceName(ProfessionalImageReference reference)
        {
            var name = reference.Name;
            if (reference.ObjectOrigin is not { } origin || name is not { Length: 68 } ||
                !name.EndsWith(".png", StringComparison.Ordinal) || !ProfessionalImageObjectLibrary.IsHash(name[..64]))
                return name;
            return libraryObjects.TryGetValue(origin.ObjectId, out var libraryObject)
                ? libraryObject.Name : T("LibraryReferenceFallback");
        }

        void Check(Action operation)
        {
            try { operation(); }
            catch (Exception error) { message.Text = _localize(error.Message); }
        }
    }
}
