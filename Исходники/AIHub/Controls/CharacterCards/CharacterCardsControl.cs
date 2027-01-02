using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using AIHub.Services.VisualScenario;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.CharacterCards;

internal sealed partial class CharacterCardsControl : UserControl
{
    internal const string Kind = "character-cards.operation";
    internal Func<string> LanguageCode { get; init; } = () => "ru";
    internal Action<string> CopyText { get; init; } = System.Windows.Clipboard.SetText;
    private readonly Func<VisualComponents> _components;
    private readonly Func<string?> _author;
    private Func<string, string> _localize;
    private CardStore _store;
    private CardEngine? _engine;
    private CardProject? _project;
    private CardSource?[] _sources = new CardSource?[3];
    private CancellationTokenSource? _attempt;
    private string? _sample;
    private bool _busy, _refreshing, _adultChoice, _draftDirty, _hasFailed;

    internal CharacterCardsControl(Func<string, string> localize, Func<VisualComponents> components,
        Func<string?> author, string? initialFolder = null)
    {
        _localize = localize;
        _components = components;
        _author = author;
        _store = new(initialFolder ?? CardLocations.DefaultRoot());
        Content = BuildLayout();
        _folder.Text = _store.Root;
        _library.Click += (_, _) => Guard(() => OpenLibrary(true));
        _pickCharacter.Click += (_, _) => Guard(() => OpenLibrary(false));
        _chooseFolder.Click += (_, _) => Guard(ChooseFolder);
        for (var i = 0; i < _add.Length; i++)
        {
            var slot = i;
            _add[i].Click += (_, _) => Guard(() => ChooseSource(slot));
        }
        _name.TextChanged += (_, _) => DraftChanged();
        _age.TextChanged += (_, _) => DraftChanged();
        _female.Checked += (_, _) => DraftChanged();
        _male.Checked += (_, _) =>
        {
            if (_refreshing) return;
            _adultChoice = true;
            DraftChanged();
        };
        _beige.Checked += (_, _) => SetAdultOutfit(true);
        _beige.Unchecked += (_, _) => SetAdultOutfit(false);
        _create.Click += (_, _) => Guard(() => CreateAsync(false));
        _regenerate.Click += (_, _) => Guard(() => CreateAsync(true));
        _wardrobeTab.Checked += (_, _) => TabChanged();
        _creationTab.Checked += (_, _) => TabChanged();
        _attach.Click += (_, _) => Guard(Attach);
        _removeSample.Click += (_, _) => SetSample(null);
        _draw.Checked += (_, _) => UpdateCommands();
        _discuss.Checked += (_, _) => UpdateCommands();
        _input.Loaded += (_, _) => LiterarySpellChecking.Enable(_input, LanguageCode());
        _input.TextChanged += (_, _) =>
        {
            if (_refreshing) return;
            _draftDirty = true;
            UpdateCommands();
        };
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !_send.IsEnabled) return;
            e.Handled = true;
            Guard(SendAsync);
        };
        _send.Click += (_, _) => Guard(SendAsync);
        _pause.Click += (_, _) => Guard(async () =>
        {
            if ((Pending ?? ActiveWarmup) is { } p && ApplicationBackgroundOperations.Current is { } host)
                await host.PauseAsync(p.Id);
            UpdateCommands();
        });
        _resume.Click += (_, _) => Guard(async () =>
        {
            if (Pending is { } p && ApplicationBackgroundOperations.Current is { } host)
                await host.ResumeAsync(p.Id, ApplicationBackgroundOperations.ExitToken);
        });
        _cancel.Click += (_, _) =>
        {
            if (_attempt is not null) _attempt.Cancel();
            else if (_warmAttempt is not null) _warmAttempt.Cancel();
            else if (Pending is { } p) ApplicationBackgroundOperations.Current?.DiscardPending(p.Id);
            Status("Cancelled");
            UpdateCommands();
        };
        Loaded += (_, _) => UpdateCommands();
        IsVisibleChanged += (_, _) => UpdateCommands();
        Unloaded += (_, _) => StopWardrobeWarmup();
        RefreshLanguage(localize);
        Status("Start");
    }

    private Window OwnerWindow => Window.GetWindow(this) ?? System.Windows.Application.Current.MainWindow;
    private string T(string key) => _localize("Cards." + key);
    private (string Key, string Text)? _simpleStatus;
    private void Status(string key, params object[] args)
    {
        _status.Text = string.Format(T(key), args);
        _simpleStatus = args.Length == 0 ? (key, _status.Text) : null;
    }
    private int Age => int.TryParse(_age.Text, out var age) && age is >= 1 and <= 999 ? age : 0;
    private CardGender Gender => _male.IsChecked == true ? CardGender.Male :
        _female.IsChecked == true ? CardGender.Female : CardGender.Unspecified;

    private void SetGender(CardGender gender)
    {
        _female.IsChecked = gender == CardGender.Female;
        _male.IsChecked = gender == CardGender.Male;
    }

    private bool IsJunior => Age is > 0 and < 18;
    private bool CanEdit => !_busy && Pending is null && (InWardrobe || _warmAttempt is null);
    private BackgroundOperationState? Pending => ApplicationBackgroundOperations.Current?.PendingOperations
        .FirstOrDefault(state => state.Kind == Kind || state.Kind == WarmupKind &&
            state.Phase != BackgroundOperationPhase.Running);
    internal string? CurrentProject => _project?.Id;
    internal bool InWardrobe => _wardrobeTab.IsChecked == true;
    internal event Action? ContextChanged;
    internal StudioContextMeter? Meter => _engine?.Meter ?? _project?.AdvisorMeter;
    internal bool HasSummary => !string.IsNullOrEmpty(_project?.Summary);
    internal bool CanManageContext => InWardrobe && CanEdit && _warmAttempt is null && _project?.Messages.Count > 0;
    internal bool UsingModels => _busy || _warmAttempt is not null || _warmReady;

    internal void RefreshLanguage(Func<string, string> localize)
    {
        _localize = localize;
        RefreshLabels();
        if (_simpleStatus is { } status && _status.Text == status.Text) Status(status.Key);
        if (_input.IsLoaded) LiterarySpellChecking.Enable(_input, LanguageCode());
        UpdateCommands();
    }

    private void SetAdultOutfit(bool beige)
    {
        if (IsJunior || !CanEdit || _adultChoice == beige) return;
        _adultChoice = beige;
        DraftChanged();
    }

    private void DraftChanged()
    {
        if (_refreshing) return;
        if (_hasFailed) ShowSources();
        _hasFailed = false;
        if (_project is not null && _creationTab.IsChecked == true && CanLeave())
        {
            _project = null;
            _engine?.ResetContext();
            ResetWardrobe();
            ShowSources();
        }
        Status(Age == 0 ? "AgeRequired" :
            _sources.Any(s => s is not null) && !string.IsNullOrWhiteSpace(_name.Text) ? "CanCreate" : "Start");
        UpdateCommands();
    }

    private void TabChanged()
    {
        if (_refreshing) return;
        Status(InWardrobe ? _project is null ? "Choose" : "WardrobeReady" : _project is null ? "Start" : "Ready");
        UpdateCommands();
    }

    internal void UpdateCommands()
    {
        SyncWardrobeWarmup();
        var pending = Pending ?? ActiveWarmup;
        var free = CanEdit;
        var count = _sources.Count(s => s is not null);
        var ready = _project is not null;
        _name.IsEnabled = _age.IsEnabled = _chooseFolder.IsEnabled = _library.IsEnabled = _pickCharacter.IsEnabled =
            _creationTab.IsEnabled = _wardrobeTab.IsEnabled = free;
        _female.IsEnabled = _male.IsEnabled = free;
        _beige.IsChecked = IsJunior || _adultChoice;
        _beige.IsEnabled = free && !IsJunior;
        _beige.Content = T((IsJunior, Gender) switch
        {
            (true, CardGender.Male) => "Boxers",
            (true, _) => "Junior",
            (false, CardGender.Male) => "Briefs",
            _ => "Beige"
        });
        foreach (var button in _add) button.IsEnabled = free;
        _create.IsEnabled = free && !ready && Age > 0 && !string.IsNullOrWhiteSpace(_name.Text) && count > 0;
        _regenerate.IsEnabled = free && (ready || _hasFailed && _create.IsEnabled);
        _count.Text = ready ? "✓  " + T("Complete") : string.Format(T(count switch { 0 => "Count0", 1 => "Count1", _ => "Count" }), count);
        _count.SetResourceReference(TextBlock.ForegroundProperty, ready ? "KaraokeChangeBrush" : count > 0 ? "ChatUserTextBrush" : "TextSecondaryBrush");
        _looks.IsEnabled = _input.IsEnabled = _draw.IsEnabled = _discuss.IsEnabled =
            _attach.IsEnabled = _removeSample.IsEnabled = free && ready;
        var hint = _discuss.IsChecked == true ? "BasisDiscussion" : _sample is not null ? "BasisSample" :
            _project is { ShapeOrigin: null } p && p.SelectedId != p.Looks[0].Id ? "BasisSelected" : "Basis";
        _basisHint.SetResourceReference(TextBlock.TextProperty, "Cards." + hint);
        _send.IsEnabled = free && ready && _warmAttempt is null && (!string.IsNullOrWhiteSpace(_input.Text) || _draw.IsChecked == true && _sample is not null);
        var paused = pending?.Phase is BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Countdown;
        _pause.Visibility = pending?.Phase == BackgroundOperationPhase.Running ? Visibility.Visible : Visibility.Collapsed;
        _resume.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        _resume.IsEnabled = paused && !_busy;
        _cancel.Visibility = _attempt is not null || pending is not null ? Visibility.Visible : Visibility.Collapsed;
        _progress.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        if (paused) _status.Text = pending!.Detail is { Length: > 0 } key ? _localize(key) : T("Paused");
        ContextChanged?.Invoke();
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Report(e); }
    }

    private async void Guard(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { Status(Pending is not null ? "Paused" : "Cancelled"); }
        catch (Exception e) { Report(e); }
        finally { UpdateCommands(); }
    }

    private void Report(Exception error)
    {
        ComponentAuditFailures.Report(error);
        var text = _localize(error.Message);
        if (string.IsNullOrWhiteSpace(text) || text == error.Message && error.Message.StartsWith("Cards.", StringComparison.Ordinal))
            text = T("Failed");
        _status.Text = error.Data[nameof(CardSequence)] is int index
            ? string.Format(T("RejectedView"), ViewTitle(index), CardCheckpoint.MaxAttempts, text)
            : text;
    }

    private string ViewTitle(int index) => T(index switch { 0 => "Front", 1 => "Turn", _ => "Back" });

    private async Task<CardEngine> GetEngineAsync()
    {
        var components = _components();
        if (_engine is not null && !_engine.Root.Equals(components.Root, StringComparison.OrdinalIgnoreCase))
            await ReleaseAsync();
        return _engine ??= new(components);
    }

    private async Task ReleaseAsync()
    {
        var engine = _engine;
        _warmReady = false;
        _engine = null;
        if (engine is not null) await engine.RetireAsync();
    }

    internal bool CanLeave()
    {
        try { if (!_busy) SaveDraft(); return true; }
        catch (Exception e) { Report(e); return false; }
    }

    private void SaveDraft()
    {
        if (!_draftDirty || _project is null) return;
        _project.Draft = _input.Text;
        _store.Save(_project);
        _draftDirty = false;
    }
}
