using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameExportControl : UserControl
{
    private const string Prefix = "ThrowingGames.Export.";
    private readonly ThrowingGameProjects _store;
    private readonly ThrowingGameProject _project;
    private readonly Func<bool> _worldHasChanges;
    private readonly Func<string> _language;
    private Func<string, string> _localize;
    private readonly List<Action> _translate = [];
    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly Dictionary<string, (ThrowingGameExportNumber Field, TextBox Input)> _numbers = [];
    private Dictionary<string, string> _pendingEdits = [];
    private readonly HashSet<string> _expandedGroups = [];
    private readonly StackPanel _numericGroups = new();
    private readonly StackPanel _form = new();
    private readonly Button _create;
    private readonly CheckBox _lock;
    private readonly ComboBox _signing;
    private readonly TextBlock _iconLabel;
    private readonly TextBlock _status;
    private ThrowingGameExportOptions _options;
    private IReadOnlyList<ThrowingGameExportNumber>? _numericValues;
    private string? _revision;
    private string? _icon;
    private string? _statusKey;
    private string? _statusDetail;

    internal bool IsBusy { get; private set; }
    internal event Action? BusyChanged;

    internal ThrowingGameExportControl(ThrowingGameProjects store, ThrowingGameProject project, Func<string, string> localize,
        Func<bool> worldHasChanges, Func<string> language)
    {
        _store = store;
        _project = project;
        _worldHasChanges = worldHasChanges;
        _language = language;
        _localize = localize;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        try { _options = store.LoadExportOptions(project); }
        catch (Exception error) when (IsExportError(error))
        {
            Trace.TraceWarning("Game export options: {0}", error.GetType().Name);
            _options = new() { Title = project.Title, FileName = "Lopatomet" };
        }
        _icon = _options.IconPath;
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new(7, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new(4, GridUnitType.Star) });
        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var bottom = new StackPanel();
        _status = Text(secondary: true);
        _status.Margin = new Thickness(0, 4, 0, 7);
        AutomationProperties.SetAutomationId(_status, Prefix + "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        bottom.Children.Add(_status);
        _create = ActionButton("Create", async () => await ExportAsync(), primary: true);
        _create.HorizontalAlignment = HorizontalAlignment.Stretch;
        _create.IsEnabled = false;
        bottom.Children.Add(_create);
        DockPanel.SetDock(bottom, Dock.Bottom);
        left.Children.Add(bottom);
        _form.Children.Add(Header("Title"));
        _form.Children.Add(Header("Destination"));
        AddField("FileName", _options.FileName);
        AddField("Folder", _options.Folder);
        _form.Children.Add(ActionButton("BrowseFolder", PickFolder));
        _form.Children.Add(Header("Metadata"));
        AddField("GameTitle", _options.Title);
        AddField("GameDescription", _options.Description);
        AddField("GameVersion", _options.GameVersion);
        AddField("Author", _options.Author);
        AddField("Studio", _options.Studio);
        AddField("Copyright", _options.Copyright);
        var fixedFacts = Text(secondary: true);
        fixedFacts.Margin = new Thickness(0, 7, 0, 7);
        _translate.Add(() => fixedFacts.Text = string.Format(T("FixedFacts"), ApplicationBuildVersion.Value));
        _form.Children.Add(fixedFacts);
        _form.Children.Add(Header("Icon"));
        _iconLabel = Text(secondary: true);
        AutomationProperties.SetAutomationId(_iconLabel, Prefix + "IconFile");
        _form.Children.Add(_iconLabel);
        var iconButtons = new WrapPanel();
        iconButtons.Children.Add(ActionButton("BrowseIcon", PickIcon));
        iconButtons.Children.Add(ActionButton("ResetIcon", () => { _icon = null; RefreshIcon(); }));
        _form.Children.Add(iconButtons);
        var signLabel = Text();
        signLabel.Margin = new Thickness(0, 10, 0, 3);
        _form.Children.Add(signLabel);
        _signing = new ComboBox { Margin = new Thickness(0, 0, 0, 5) };
        AutomationProperties.SetAutomationId(_signing, Prefix + "Certificate");
        _form.Children.Add(_signing);
        var unsigned = new ComboBoxItem();
        _signing.Items.Add(unsigned);
        _signing.SelectedIndex = 0;
        _translate.Add(() =>
        {
            signLabel.Text = T("Signing");
            AutomationProperties.SetName(_signing, signLabel.Text);
            unsigned.Content = T("Unsigned");
        });
        AddCertificates();
        left.Children.Add(Scroll(_form));
        columns.Children.Add(left);

        var right = new DockPanel { Margin = new Thickness(12, 0, 0, 0) };
        var rightHeading = new StackPanel();
        rightHeading.Children.Add(Header("WorldSettings"));
        var hint = Text(secondary: true);
        hint.Margin = new Thickness(0, 0, 0, 10);
        _translate.Add(() => hint.Text = T("WorldHint"));
        rightHeading.Children.Add(hint);
        DockPanel.SetDock(rightHeading, Dock.Top);
        right.Children.Add(rightHeading);
        _lock = new CheckBox { IsChecked = _options.Locked, Margin = new Thickness(0, 12, 0, 4) };
        AutomationProperties.SetAutomationId(_lock, Prefix + "Lock");
        _translate.Add(() => _lock.Content = T("Lock"));
        _lock.Checked += (_, _) => UpdateLock();
        _lock.Unchecked += (_, _) => UpdateLock();
        DockPanel.SetDock(_lock, Dock.Bottom);
        right.Children.Add(_lock);
        right.Children.Add(Scroll(_numericGroups));
        Grid.SetColumn(right, 1);
        columns.Children.Add(right);
        Content = columns;
        Configure(localize);
        Loaded += async (_, _) =>
        {
            if (_numericValues is null && !IsBusy) await LoadNumbersAsync();
        };
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var update in _translate) update();
        AutomationProperties.SetName(this, T("Title"));
        RefreshIcon();
        RefreshStatus();
        if (_numericValues is not null) RenderNumbers(ReadEdits());
    }

    private async Task LoadNumbersAsync()
    {
        SetBusy(true);
        Report("Loading");
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var result = await Task.Run(() => _store.ReadExportNumbersAsync(_project.Id, token), token);
            _numericValues = result.Fields;
            _revision = result.Revision;
            if (_options.Values.Count > 0 && _options.SettingsRevision != _revision)
            {
                Report("SettingsReset");
                RenderNumbers([]);
            }
            else
            {
                RenderNumbers(_options.Values);
                Report(null);
            }
        }
        catch (OperationCanceledException) { Report(null); }
        catch (Exception error) when (IsExportError(error))
        {
            Trace.TraceWarning("Game export settings: {0}", error);
            Report("SceneMissing");
        }
        finally { SetBusy(false); }
    }

    private void RenderNumbers(Dictionary<string, string> edits)
    {
        _pendingEdits = edits;
        _numericGroups.Children.Clear();
        _numbers.Clear();
        foreach (var group in _numericValues!.GroupBy(field => field.Key.Split('/')[0]))
        {
            var section = new Expander
            {
                Header = T("Group." + group.Key), Margin = new Thickness(0, 3, 0, 3),
                IsExpanded = _expandedGroups.Contains(group.Key) || group.Key == "world"
            };
            section.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            AutomationProperties.SetAutomationId(section, Prefix + "Group." + group.Key);
            section.Expanded += (_, _) => { _expandedGroups.Add(group.Key); FillSection(section, group); };
            section.Collapsed += (_, _) => _expandedGroups.Remove(group.Key);
            _numericGroups.Children.Add(section);
            if (section.IsExpanded) FillSection(section, group);
        }
        UpdateLock();
    }

    private void FillSection(Expander section, IEnumerable<ThrowingGameExportNumber> fields)
    {
        if (section.Content is not null) return;
        var rows = new StackPanel { Margin = new Thickness(8, 4, 0, 4) };
        foreach (var field in fields)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            var label = Text();
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 6, 0);
            var labelParts = field.Key.Split('/').Skip(1);
            label.Text = string.Join(" / ", labelParts.Select(part => int.TryParse(part, out var index)
                ? (index + 1).ToString() : TranslateField(part)));
            row.Children.Add(label);
            var input = Input(_pendingEdits.GetValueOrDefault(field.Key, field.Value), label.Text,
                Prefix + "Number." + field.Key.Replace('/', '.'), 32);
            input.IsReadOnly = _lock.IsChecked != false || !field.Editable;
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            rows.Children.Add(row);
            _numbers.Add(field.Key, (field, input));
        }
        section.Content = rows;
    }

    private string TranslateField(string part)
    {
        var key = Prefix + "Field." + part;
        var value = _localize(key);
        return value != key ? value : System.Text.RegularExpressions.Regex.Replace(part, "(?<=[a-z])([A-Z])", " $1");
    }

    private Dictionary<string, string> ReadEdits()
    {
        var values = new Dictionary<string, string>(_pendingEdits, StringComparer.Ordinal);
        foreach (var (field, input) in _numbers.Values)
        {
            var text = input.Text.Trim();
            if (field.Editable && text != field.Value) values[field.Key] = text;
            else values.Remove(field.Key);
        }
        return values;
    }

    private void UpdateLock()
    {
        foreach (var (field, input) in _numbers.Values) input.IsReadOnly = _lock.IsChecked != false || !field.Editable;
    }

    private async Task ExportAsync()
    {
        if (IsBusy || _numericValues is null) return;
        if (_worldHasChanges()) { Report("SaveWorld"); return; }
        try
        {
            var options = _options with
            {
                FileName = Value("FileName"), Folder = Value("Folder"), Title = Value("GameTitle"),
                Description = Value("GameDescription"), GameVersion = Value("GameVersion"), Author = Value("Author"),
                Studio = Value("Studio"), Copyright = Value("Copyright"), IconPath = _icon,
                Certificate = (_signing.SelectedItem as ComboBoxItem)?.Tag as string,
                Locked = _lock.IsChecked != false, SettingsRevision = _revision, Values = ReadEdits(),
                BuildNumber = _options.GameVersion == Value("GameVersion") ? _options.BuildNumber + 1 : 1
            };
            var target = options.Destination();
            var overwrite = File.Exists(target);
            if (overwrite && MessageBox.Show(Window.GetWindow(this), string.Format(T("Overwrite"), target), T("Title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            SetBusy(true);
            Report("Building");
            using var progress = ThrowingGameExportProgress.Show(this, T("Building"));
            var language = _language();
            var attribution = T("Attribution");
            var token = ApplicationBackgroundOperations.ExitToken;
            await Task.Run(() => ThrowingGameExportBundle.CreateAsync(_store, _project.Id, options, language,
                attribution, overwrite, token), token);
            _options = options;
            try { await Task.Run(() => _store.SaveExportOptions(_project.Id, options)); }
            catch (Exception error) when (IsExportError(error))
            {
                Trace.TraceWarning("Game export preferences: {0}", error);
                Report("CreatedPreferencesFailed", target);
                return;
            }
            Report("Created", target);
        }
        catch (OperationCanceledException) { Report("Cancelled"); }
        catch (TemporaryWorkspaceException error) { Report("WorkspaceFailed", error.Message); }
        catch (Exception error) when (IsExportError(error))
        {
            Trace.TraceWarning("Game export: {0}", error);
            var key = error.Message.StartsWith(Prefix, StringComparison.Ordinal) ? error.Message[Prefix.Length..]
                : error.Message.StartsWith("ThrowingGames.", StringComparison.Ordinal) ? "InvalidNumber" : "Failed";
            Report(key);
            if (key == "SettingsChanged")
            {
                _options = _options with { Values = [] };
                await LoadNumbersAsync();
                Report("SettingsReset");
            }
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        if (IsBusy == busy) return;
        IsBusy = busy;
        _form.IsEnabled = _lock.IsEnabled = _numericGroups.IsEnabled = !busy;
        _create.IsEnabled = !busy && _numericValues is not null;
        BusyChanged?.Invoke();
    }

    private void PickFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = T("BrowseFolder") };
        if (Directory.Exists(Value("Folder"))) dialog.InitialDirectory = Value("Folder");
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _fields["Folder"].Text = dialog.FolderName;
    }

    private void PickIcon()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("IconFilter"), Title = T("BrowseIcon") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        _icon = dialog.FileName;
        RefreshIcon();
    }

    private void RefreshIcon() => _iconLabel.Text = _icon is null ? T("DefaultIcon") : Path.GetFileName(_icon);

    private void AddCertificates()
    {
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var certificates = store.Certificates.Find(X509FindType.FindByApplicationPolicy, "1.3.6.1.5.5.7.3.3", true);
            foreach (var certificate in certificates)
            {
                using (certificate)
                {
                    if (!certificate.HasPrivateKey) continue;
                    var item = new ComboBoxItem
                    {
                        Content = certificate.GetNameInfo(X509NameType.SimpleName, false) + " · " + certificate.Thumbprint[^8..],
                        Tag = certificate.Thumbprint
                    };
                    _signing.Items.Add(item);
                    if (certificate.Thumbprint == _options.Certificate) _signing.SelectedItem = item;
                }
            }
        }
        catch (CryptographicException error) { Trace.TraceWarning("Game export certificates: {0}", error.GetType().Name); }
    }

    private void AddField(string key, string value)
    {
        var label = Text();
        label.Margin = new Thickness(0, 5, 0, 2);
        var input = Input(value, "", Prefix + key, key == "Folder" ? 32767 : 200);
        _translate.Add(() =>
        {
            label.Text = T(key);
            AutomationProperties.SetName(input, label.Text);
        });
        _fields.Add(key, input);
        _form.Children.Add(label);
        _form.Children.Add(input);
    }

    private string Value(string key) => _fields[key].Text.Trim();
    private string T(string key) => _localize(Prefix + key);
    private void Report(string? key, string? detail = null) { _statusKey = key; _statusDetail = detail; RefreshStatus(); }
    private void RefreshStatus() => _status.Text = _statusKey is null ? "" : _statusDetail is null
        ? T(_statusKey) : string.Format(T(_statusKey), _statusDetail);

    private TextBlock Header(string key)
    {
        var text = Text();
        text.FontWeight = FontWeights.SemiBold;
        text.Margin = new Thickness(0, 8, 0, 5);
        text.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        _translate.Add(() => text.Text = T(key));
        return text;
    }

    private static TextBlock Text(bool secondary = false)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        text.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        return text;
    }

    private static TextBox Input(string value, string name, string id, int maxLength)
    {
        var text = new TextBox { Text = value, MinHeight = 28, Padding = new Thickness(6, 3, 6, 3), MaxLength = maxLength };
        text.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        text.SetResourceReference(BackgroundProperty, "SecondaryButtonBackgroundBrush");
        text.SetResourceReference(BorderBrushProperty, "LineBrush");
        text.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetName(text, name);
        return text;
    }

    private Button ActionButton(string key, Action action, bool primary = false)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 6, 2),
            MinHeight = primary ? 54 : 32
        };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.Click += (_, _) => action();
        _translate.Add(() => button.Content = T(key));
        return button;
    }

    private static ScrollViewer Scroll(FrameworkElement child) => new()
    {
        Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private static bool IsExportError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or ArgumentException or FormatException or InvalidOperationException or NotSupportedException
        or System.ComponentModel.Win32Exception or CryptographicException;
}
