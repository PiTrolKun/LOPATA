using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using Image = System.Windows.Controls.Image;

namespace AIHub.Controls.CharacterCards;

internal sealed partial class CharacterCardsControl
{
    private void ChooseFolder()
    {
        if (!CanEdit) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T("Browse"), InitialDirectory = _store.Root };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        var store = new CardStore(dialog.FolderName);
        if (store.Root.Equals(_store.Root, StringComparison.OrdinalIgnoreCase)) return;
        SaveDraft();
        CardLocations.Remember(store.Root);
        _store = store;
        _folder.Text = store.Root;
        if (_project is not null) NewProject();
        Status("FolderChanged");
    }

    private void OpenLibrary(bool allowNew)
    {
        if (!CanEdit) return;
        SaveDraft();
        var library = _store.List();
        var window = new Window { Owner = OwnerWindow };
        MusicWishUi.PrepareWindow(window, T("Library"), "Cards.Database", 730);
        window.MaxHeight = SystemParameters.WorkArea.Height * .9;
        var page = new DockPanel { Margin = new(20) };
        if (allowNew || library.Count == 0)
        {
            var create = MusicWishUi.Button(T("New"), "Cards.New", () =>
            {
                NewProject();
                window.DialogResult = true;
            });
            DockPanel.SetDock(create, Dock.Top);
            page.Children.Add(create);
        }
        var rows = new StackPanel();
        if (allowNew)
        {
            foreach (var draft in CardDrafts.List())
            {
                var title = string.Format(T("Draft"), draft.Name, draft.Age);
                rows.Children.Add(MusicWishUi.Button(title, "Cards.Draft." + draft.Id, () => Guard(() =>
                {
                    NewProject();
                    SetGender(draft.Gender);
                    _adultChoice = draft.Age >= 18 && draft.Beige;
                    _name.Text = draft.Name;
                    _age.Text = draft.Age.ToString();
                    window.DialogResult = true;
                })));
            }
        }
        if (library.Count == 0 && rows.Children.Count == 0) rows.Children.Add(MusicWishUi.Text(T("Empty")));
        foreach (var project in library)
        {
            var pick = MusicWishUi.Button(project.Name, "Cards.Open." + project.Id, () => Guard(() =>
            {
                OpenProject(_store.Load(project.Id), true);
                window.DialogResult = true;
            }));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            try
            {
                var png = _store.Read(project.Id, project.SelectedId);
                row.Children.Add(new Image { Width = 160, Height = 90, Source = CardImages.Preview(png, 240), Margin = new(0, 0, 16, 0) });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                pick.ToolTip = T("ArchiveInvalid");
            }
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 390 };
            details.Children.Add(MusicWishUi.Text(project.Name, true));
            details.Children.Add(MusicWishUi.Text(string.Format(T("Overview"), project.Age, project.Looks.Count)));
            row.Children.Add(details);
            pick.Content = row;
            AutomationProperties.SetName(pick, project.Name);
            rows.Children.Add(pick);
        }
        page.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows });
        window.Content = page;
        window.ShowDialog();
    }

    private void NewProject()
    {
        SaveDraft();
        _project = null;
        _sources = new CardSource?[3];
        _hasFailed = _adultChoice = false;
        _engine?.ResetContext();
        _refreshing = true;
        try
        {
            _creationTab.IsChecked = true;
            SetGender(CardGender.Female);
            _name.Clear();
            _age.Clear();
            ShowSources();
            ResetWardrobe();
        }
        finally { _refreshing = false; }
        Status("Start");
        UpdateCommands();
    }

    private readonly Dictionary<string, BitmapSource> _thumbnails = new();

    private void ResetWardrobe()
    {
        _thumbnails.Clear();
        _input.Clear();
        _draftDirty = false;
        _chat.Children.Clear();
        _looks.Children.Clear();
        _personName.Text = T("Choose");
        _lookTitle.Text = "";
        ShowCard(null);
        SetSample(null);
    }

    internal bool ShowShapeWardrobe(string id)
    {
        if (!CanEdit || UsingModels) return false;
        try
        {
            SaveDraft();
            var store = new CardStore(CardLocations.Locate(id, _store.Root));
            var project = store.Load(id);
            if (project.ShapeOrigin is null) return false;
            _store = store;
            OpenProject(project, true);
            _draw.IsChecked = true;
            _discuss.IsChecked = false;
            UpdateCommands();
            return true;
        }
        catch (Exception e) { Report(e); return false; }
    }

    internal bool ShowResult(string id)
    {
        if (_busy) return false;
        if (_project?.Id == id) return true;
        try
        {
            SaveDraft();
            var store = new CardStore(CardLocations.Locate(id, _store.Root));
            var project = store.Load(id);
            _store = store;
            OpenProject(project, true);
            return true;
        }
        catch (Exception e) { Report(e); return false; }
    }

    private void OpenProject(CardProject project, bool wardrobe, bool retainInputs = false)
    {
        var baseline = CardImages.Preview(_store.Read(project.Id, project.Looks[0].Id));
        _refreshing = true;
        try
        {
            if (!retainInputs) _sources = new CardSource?[3];
            if (_project?.Id != project.Id || !retainInputs)
            {
                _thumbnails.Clear();
                SetSample(null);
            }
            _folder.Text = _store.Root;
            _project = project;
            _hasFailed = false;
            _engine?.ResetContext(project);
            SetGender(project.Gender);
            _adultChoice = project.Age >= 18 && project.Beige;
            _name.Text = project.Name;
            _age.Text = project.Age.ToString();
            _input.Text = project.Draft;
            _draftDirty = false;
            for (int i = 0; i < 3; i++)
            {
                var frame = new CroppedBitmap(baseline, new Int32Rect(i * 640, 0, 640, 1080));
                frame.Freeze();
                ShowView(i, frame);
            }
            if (wardrobe) _wardrobeTab.IsChecked = true;
            else _creationTab.IsChecked = true;
            RenderWardrobe();
        }
        finally { _refreshing = false; }
        Status(wardrobe ? "WardrobeReady" : "Ready");
        UpdateCommands();
    }

    private void RenderWardrobe()
    {
        if (_project is not { } project) return;
        _personName.Text = project.ShapeOrigin is { } origin
            ? $"{project.Name} · 3D {origin.VersionId[..8]}" : project.Name;
        _personName.ToolTip = project.ShapeOrigin is { } link
            ? string.Format(_localize("Character3D.Link"), link.ProjectId, link.VersionId) : null;
        _chat.Children.Clear();
        foreach (var message in project.Messages)
        {
            var label = message.Kind == "sent" && project.Looks.FirstOrDefault(l => l.Id == message.LookId) is { } result
                ? string.Format(T("Added"), result.Title) : null;
            AddMessage(message.Kind, message.Text, label);
            if (message.Prompt is { Length: > 0 } prompt)
                _chat.Children[^1].SetValue(ToolTipProperty, prompt);
        }
        _chatScroll.ScrollToEnd();
        _looks.Children.Clear();
        foreach (var look in project.Looks)
        {
            var selected = look.Id == project.SelectedId;
            // Saved looks are immutable. Reuse just the small thumbnails for this open project.
            byte[]? bytes = null;
            if (!_thumbnails.TryGetValue(look.Id, out var thumbnail))
            {
                bytes = _store.Read(project.Id, look.Id);
                _thumbnails[look.Id] = thumbnail = CardImages.Preview(bytes, 300);
            }
            AddLook(look.Title, thumbnail, selected, () => Guard(() => SelectLook(look)),
                look.Id == project.Looks[0].Id ? null : () => Guard(() => RemoveLook(look.Id)));
            if (!selected) continue;
            _lookTitle.Text = look.Title;
            _lookTitle.ToolTip = look.Title;
            ShowCard(CardImages.Preview(bytes ?? _store.Read(project.Id, look.Id)));
        }
    }

    private void RemoveLook(string lookId)
    {
        if (!CanEdit || _project is not { } project) return;
        SaveDraft();
        _project = _store.RemoveLook(project, lookId);
        _thumbnails.Remove(lookId);
        _engine?.ResetContext(_project);
        RenderWardrobe();
        Status("LookRemoved");
        UpdateCommands();
    }

    private void SelectLook(CardLook look)
    {
        if (!CanEdit || _project is not { } project || project.SelectedId == look.Id) return;
        SaveDraft();
        var candidate = _store.Load(project.Id);
        candidate.SelectedId = look.Id;
        candidate.Messages.Add(new(Guid.NewGuid().ToString("N"), "selected", look.Title, look.Id));
        _store.Save(candidate);
        _project = candidate;
        RenderWardrobe();
        Status("WardrobeReady");
        UpdateCommands();
    }

    private void ShowSources()
    {
        for (int i = 0; i < 3; i++)
            ShowView(i, _sources[i] is { } source ? CardImages.Preview(source.Path, 760) : null);
    }

    private void ChooseSource(int slot)
    {
        if (!CanEdit) return;
        var menu = new ContextMenu { PlacementTarget = _add[slot], Placement = PlacementMode.Bottom };
        void Option(string key, Action action)
        {
            var item = new MenuItem { Header = T(key) };
            AutomationProperties.SetAutomationId(item, "Cards." + key);
            item.Click += (_, _) => Guard(action);
            menu.Items.Add(item);
        }
        Option("Photo", () => Guard(() => ImportAsync(0, true)));
        Option("Angle", () => Guard(() => ImportAsync(slot, false)));
        if (_sources[slot] is not null && _project is null)
            Option("RemoveView", () => { _sources[slot] = null; ShowView(slot, null); DraftChanged(); });
        menu.IsOpen = true;
    }

    private string? PickImage(string title)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = T("Filter"), CheckFileExists = true, Multiselect = false };
        if (picker.ShowDialog(OwnerWindow) != true) return null;
        var source = picker.FileName;
        IdeogramReferences.Validate([source]);
        _ = CardImages.Preview(source, 64);
        var folder = ManagedWorkStorage.Current.Job("CharacterCards", Guid.NewGuid().ToString("N"), temporary: true);
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(source));
        File.Copy(source, copy, false);
        return copy;
    }

    private void Attach()
    {
        if (!CanEdit) return;
        void ChooseFile()
        {
            if (CanEdit && PickImage(T("Attach")) is { } path) SetSample(path);
        }
        if (_project is not { ShapeOrigin: not null } current)
        {
            ChooseFile();
            return;
        }
        var menu = new ContextMenu { PlacementTarget = _attach, Placement = PlacementMode.Bottom };
        void Option(string key, Action action)
        {
            var item = new MenuItem { Header = _localize("Character3D." + key) };
            AutomationProperties.SetAutomationId(item, "Character3D." + key);
            item.Click += (_, _) => Guard(action);
            menu.Items.Add(item);
        }
        if (current.Looks[0].Id != current.SelectedId) Option("UseSelectedLook", () =>
        {
            if (CanEdit && _project == current)
                SetSample(WardrobeRequest(CardAction.Dress).Reference(_store),
                    current.Looks.First(look => look.Id == current.SelectedId).Title);
        });
        Option("UseFile", ChooseFile);
        Option("UseLookSample", () =>
        {
            if (ShapeCardDialogs.Pick(OwnerWindow, _localize, outfit: true) is not { } sample ||
                !CanEdit || _project != current) return;
            SetSample(Character3DTransfer.CopyOutfitSample(sample), sample.Name);
        });
        menu.IsOpen = true;
    }

    private void SetSample(string? path, string? label = null)
    {
        ShowSample(label ?? Path.GetFileName(path), path is null ? null : CardImages.Preview(path, 120));
        _sample = path;
        UpdateCommands();
    }
}
