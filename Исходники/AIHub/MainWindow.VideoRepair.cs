using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoRepair;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;

namespace AIHub;

public partial class MainWindow
{
    VideoRepairView? _videoRepair;
    bool _openingRepair;

    VideoRepairComponents RepairComponents() => new(
        _storageSettings.Models.Locations.Select(l => l.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "",
        _appSettings.ModelDownloads?.MaximumParallelConnections ?? 0, L);

    (string File,bool Create)? SelectRepairFile()
    {
        var box = new StackPanel { Margin = new Thickness(22) };
        var dialog = new Window { Owner = this, Title = L("VideoRepair.Title"), Width = 460,
            SizeToContent = SizeToContent.Height, Content = box, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        foreach (var key in new[] { "WindowBackgroundBrush", "TextPrimaryBrush", "SecondaryButtonBackgroundBrush",
            "AccentBrush", "AccentDarkBrush", "LineBrush", "UiButtonHeight", "UiButtonFontSize",
            "UiPrimaryButtonMinWidth", "UiSecondaryButtonMinWidth" })
            if (TryFindResource(key) is { } resource) dialog.Resources[key] = resource;
        dialog.SetResourceReference(BackgroundProperty,"WindowBackgroundBrush");
        dialog.SetResourceReference(ForegroundProperty,"TextPrimaryBrush");
        box.Children.Add(new TextBlock { Text = L("VideoRepair.ChooseProject"), FontSize = 21,
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        box.Children.Add(new TextBlock { Text = L("VideoRepair.ProjectLocation"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0,8,0,14) });
        (string,bool)? choice = null;
        void Add(string key,bool create)
        {
            var button = new Button { Content = L("VideoRepair."+key), Padding = new Thickness(14,10,14,10),
                Margin = new Thickness(0,4,0,4), IsDefault = create,
                Style = (Style)FindResource(create ? "PrimaryButtonStyle" : "SecondaryButtonStyle") };
            System.Windows.Automation.AutomationProperties.SetAutomationId(button,"VideoRepair."+key);
            button.Click += (_,_) =>
            {
                Microsoft.Win32.FileDialog file = create
                    ? new Microsoft.Win32.SaveFileDialog { OverwritePrompt = false }
                    : new Microsoft.Win32.OpenFileDialog { CheckFileExists = true };
                file.DefaultExt = VrpStore.Extension;
                file.AddExtension = true;
                file.Title = L("VideoRepair."+(create ? "Where" : key));
                file.Filter = L("VideoRepair.Title")+"|*"+VrpStore.Extension;
                if (file.ShowDialog(dialog) != true) return;
                if (create && File.Exists(file.FileName))
                {
                    MessageBox.Show(dialog,L("VideoRepair.AlreadyExists"),dialog.Title);
                    return;
                }
                choice = (file.FileName,create);
                dialog.DialogResult = true;
            };
            box.Children.Add(button);
        }
        Add("NewProject",true);
        Add("OpenProject",false);
        dialog.PreviewKeyDown += (_,e) => { if (e.Key == System.Windows.Input.Key.Escape) dialog.Close(); };
        dialog.ShowDialog();
        return choice;
    }

    async Task OpenVideoRepairAsync(string? existing = null)
    {
        if (_openingRepair || _videoRepair != null) return;
        _openingRepair = true;
        VrpStore? store = null;
        VideoRepairSession? session = null;
        try
        {
            using var audit = ComponentAudit.CaptureOperation();
            var token = _backgroundLifetime.Token;
            var components = RepairComponents();
            if (existing == null && !await components.PrepareAsync(this,false,false,token)) return;
            (string File,bool Create)? choice = existing == null ? SelectRepairFile() : (existing,false);
            if (choice is not { } entry) return;
            store = await Task.Run(() => entry.Create ? VrpStore.Create(entry.File) : VrpStore.Open(entry.File,token),token);
            var project = store.Project;
            var edit = project.Layers.Find(l => l.Id == project.SelectedLayerId)?.Edit ?? new VrpEdit();
            bool model = edit.Method != "surface";
            bool expression = edit.Method == "detail" && edit.Expression;
            // Direct history entry has no initial preparation. A normal open already checked H3.
            if ((existing != null || model && (edit.Lite || edit.ControlNet || expression) &&
                    components.NeedsDownload(edit.Lite, edit.ControlNet, expression)) &&
                !await components.PrepareAsync(this, model && edit.Lite, model && edit.ControlNet, token, expression))
                return;
            var media = await components.MediaAsync(_ => { },token);
            session = new VideoRepairSession(store,components,media);
            store = null;
            var view = new VideoRepairView(this,L,session,components,async change =>
            {
                CloseVideoRepair();
                ScenarioNavigationPage.Visibility = Visibility.Visible;
                ScenarioNavigationPage.ReturnFromScenario();
                RefreshScenarioNavigationState();
                if (change) await OpenVideoRepairAsync();
            });
            session = null;
            _videoRepair = view;
            Closed += OnVideoRepairClosed;
            ScenarioNavigationPage.Visibility = Visibility.Collapsed;
            Grid.SetRowSpan(view,2);
            WorkStartPage.Children.Add(view);
            RefreshScenarioNavigationState();
            await view.LoadAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CloseVideoRepair();
            if (!ex.Message.StartsWith("VideoRepair.",StringComparison.Ordinal)) ComponentAuditFailures.Report(ex);
            MessageBox.Show(this,ex.Message.StartsWith("VideoRepair.",StringComparison.Ordinal)
                ? L(ex.Message) : ex.Message,L("VideoRepair.Title"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally
        {
            store?.Dispose();
            session?.Dispose();
            _openingRepair = false;
            if (_videoRepair == null)
            {
                ScenarioNavigationPage.Visibility = Visibility.Visible;
                ScenarioNavigationPage.ReturnFromScenario();
                RefreshScenarioNavigationState();
            }
        }
    }

    async Task OpenRepairFromHistoryAsync(Window history,string file)
    {
        if (_videoRepair != null && !string.Equals(_videoRepair.ProjectPath,file,StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(history,L("VideoRepair.CloseProject"),L("VideoRepair.Title"));
            return;
        }
        history.Close();
        if (_videoRepair != null) { _videoRepair.Focus(); return; }
        ShowWorkStartPage();
        if (WorkStartPage.Visibility != Visibility.Visible) return;
        PrepareScenarioNavigation(ScenarioNavigationCatalog.VideoRepair);
        await OpenVideoRepairAsync(file);
    }

    void OnVideoRepairClosed(object? sender, EventArgs e) => CloseVideoRepair();

    void CloseVideoRepair()
    {
        if (_videoRepair is not { } view) return;
        _videoRepair = null;
        Closed -= OnVideoRepairClosed;
        WorkStartPage.Children.Remove(view);
        view.Dispose();
    }

    async Task ResumeVideoRepairAsync(BackgroundOperationState state,CancellationToken token)
    {
        var input = state.Input.Deserialize<VideoRepairSession.Reservation>();
        if (input == null || state.Kind != VideoRepairSession.Kind ||
            !string.Equals(input.File,state.Project,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L("VideoRepair.InvalidProject"));
        if (_videoRepair is { } view && view.ProjectPath.Equals(input.File,StringComparison.OrdinalIgnoreCase))
        {
            if (view.CurrentJob is not { } job || job.Id != input.JobId)
                throw new InvalidDataException(L("VideoRepair.ProjectChanged"));
            await view.RunJobAsync(job,state,token);
            return;
        }
        using var audit = ComponentAudit.CaptureOperation();
        var components = RepairComponents();
        using var store = await Task.Run(() => VrpStore.Open(input.File,token),token);
        if (store.Project.Job is not { } pending || pending.Id != input.JobId)
            throw new InvalidDataException(L("VideoRepair.ProjectChanged"));
        using var session = new VideoRepairSession(store,components,await components.MediaAsync(_ => { },token));
        await session.LoadSourceAsync(null,token);
        await session.RunAsync(pending,L("VideoRepair.Title")+" · "+store.Project.Title,token,state);
    }
}
