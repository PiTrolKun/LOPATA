using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameEffectRow : StackPanel
{
    private const string Prefix = "ThrowingGames.Effect.";
    private readonly ThrowingGameProjects _store;
    private readonly string _projectId;
    private readonly ThrowingGameEffect _effect;
    private readonly ThrowingGameEffectPreview _preview;
    private readonly Action _stopOtherAudio;
    private readonly TextBlock _title;
    private readonly CheckBox _mode = new() { Margin = new(0, 0, 10, 0) };
    private readonly CheckBox? _enabled;
    private readonly Button _edit;
    private readonly Button _listen;
    private readonly TextBlock _file = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private ThrowingGameEffectSettings _state;
    private Func<string, string> _localize;
    private string? _statusKey;
    private CancellationTokenSource? _import;

    internal ThrowingGameEffectRow(ThrowingGameProjects store, string projectId, ThrowingGameProject? project,
        ThrowingGameEffect effect, TextBlock title, Func<string, string> localize,
        ThrowingGameEffectPreview preview, Action stopOtherAudio)
    {
        _store = store;
        _projectId = projectId;
        _effect = effect;
        _title = title;
        _localize = localize;
        _preview = preview;
        _stopOtherAudio = stopOtherAudio;
        try { _state = project is not null ? ThrowingGameProjects.ReadEffect(project, effect) : new(); }
        catch (Exception error) when (IsEffectError(error))
        {
            Trace.TraceWarning("Throwing game sound effect {0}: {1}", effect, error);
            _state = new();
            _statusKey = "ReadFailed";
        }

        Children.Add(_title);
        AutomationProperties.SetAutomationId(_mode, Id("Source"));
        AutomationProperties.SetLabeledBy(_mode, _title);
        _mode.Click += async (_, _) =>
        {
            var useFile = _mode.IsChecked == true;
            if (useFile && _state.File is null)
            {
                Refresh();
                await ChooseFileAsync();
            }
            else Save(current => current with { UseFile = useFile });
        };
        _edit = Command("Edit", () => _ = EditAsync());
        _listen = Command("Listen", () => _ = ListenAsync());
        var actions = new WrapPanel { Children = { _mode, _edit, _listen } };
        if (ThrowingGameEffects.Optional.Contains(effect))
        {
            _enabled = new CheckBox { Margin = new(6, 0, 0, 0) };
            AutomationProperties.SetAutomationId(_enabled, Id("Enabled"));
            _enabled.Click += (_, _) => Save(current => current with { Enabled = _enabled.IsChecked == true });
            actions.Children.Add(_enabled);
        }
        Children.Add(actions);
        _file.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _file.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        AutomationProperties.SetAutomationId(_file, Id("FileName"));
        Children.Add(_file);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _status.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        AutomationProperties.SetAutomationId(_status, Id("Status"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Children.Add(_status);
        Unloaded += (_, _) => _import?.Cancel();
        Configure(localize);
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        Refresh();
    }

    private void Refresh()
    {
        _mode.IsChecked = _state.UseFile;
        _mode.Content = T(_state.UseFile ? "File" : "Code");
        _mode.ToolTip = T("Source");
        AutomationProperties.SetName(_mode, _title.Text + " · " + T("Source"));
        Label(_edit, _state.UseFile ? "ChooseFile" : "Edit");
        Label(_listen, "Listen");
        if (_enabled is not null)
        {
            _enabled.Content = T("Enabled");
            _enabled.IsChecked = _state.Enabled;
            AutomationProperties.SetName(_enabled, _title.Text + " · " + T("Enabled"));
        }
        _file.Text = _state.UseFile ? _state.File?.Name ?? "" : "";
        _file.Visibility = _file.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = _statusKey is null ? "" : T(_statusKey);
        _status.Visibility = _statusKey is null ? Visibility.Collapsed : Visibility.Visible;
        _mode.IsEnabled = _edit.IsEnabled = _listen.IsEnabled = _import is null;
        if (_enabled is not null) _enabled.IsEnabled = _import is null;
    }

    private void Save(Func<ThrowingGameEffectSettings, ThrowingGameEffectSettings> update)
    {
        _preview.Stop();
        try
        {
            _state = _store.SaveEffect(_projectId, _effect, update);
            Status(null);
        }
        catch (Exception error) when (IsEffectError(error)) { Report("SaveFailed", error); }
    }

    private async Task EditAsync()
    {
        if (_state.UseFile)
        {
            await ChooseFileAsync();
            return;
        }
        if (Window.GetWindow(this) is not { } owner) return;
        _stopOtherAudio();
        _preview.Stop();
        var defaults = ThrowingGameEffects.Preset(_effect);
        var editor = new ThrowingGameEffectEditor(owner, _effect, _state.Code ?? defaults, _localize, _preview);
        if (editor.ShowDialog() == true)
            Save(current => current with { Code = editor.Sound == defaults ? null : editor.Sound });
    }

    private async Task ChooseFileAsync()
    {
        if (_import is not null || Window.GetWindow(this) is not { } owner) return;
        var dialog = new OpenFileDialog { Title = T("ChooseFile"), Filter = T("FileFilter"), CheckFileExists = true };
        if (dialog.ShowDialog(owner) != true) return;
        _stopOtherAudio();
        _preview.Stop();
        using var import = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _import = import;
        Status("Importing");
        try
        {
            _state = await _store.ImportEffectAsync(_projectId, _effect, dialog.FileName, import.Token);
            Status(null);
        }
        catch (OperationCanceledException) { Status(null); }
        catch (Exception error) when (IsEffectError(error)) { Report("ImportFailed", error); }
        finally { _import = null; Refresh(); }
    }

    private async Task ListenAsync()
    {
        _stopOtherAudio();
        try
        {
            Status(null);
            await _preview.PlayAsync(token => Task.Run(() => _store.PreviewEffectAsync(_projectId, _effect, token), token));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsEffectError(error)) { Report("PlaybackFailed", error); }
    }

    private void Report(string key, Exception error)
    {
        Trace.TraceWarning("Throwing game sound effect {0}: {1}", _effect, error);
        Status(key);
    }

    private void Status(string? key)
    {
        _statusKey = key;
        Refresh();
    }

    private string T(string key) => _localize(Prefix + key);
    private string Id(string key) => Prefix + _effect + "." + key;

    private Button Command(string key, Action action)
    {
        var button = MusicWishUi.Button(T(key), Id(key), action);
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        return button;
    }

    private void Label(Button button, string key)
    {
        ((TextBlock)button.Content).Text = T(key);
        AutomationProperties.SetName(button, _title.Text + " · " + T(key));
    }

    internal static bool IsEffectError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or InvalidOperationException or ArgumentException or FormatException or TimeoutException
        or Win32Exception or NAudio.MmException;
}
