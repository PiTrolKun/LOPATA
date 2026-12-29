using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private Button? _export;

    private SongClipKandinskyExport.Source? FindUnimprovedClip() =>
        !_busy && (OwnOperationState is not { } own || ApplicationBackgroundOperations.Current?.HasLiveOperation(own.Id) != true)
            ? SongClipKandinskyExport.Find(_store, _project) : null;

    private void RefreshExportAction()
    {
        if (_export is not null) _export.IsEnabled = SelectedResult() is not null || FindUnimprovedClip() is not null;
    }

    private void Export()
    {
        var result = SelectedResult();
        var intermediate = FindUnimprovedClip();
        if (intermediate is null)
        {
            if (result is not null) ExportFinished(result);
            return;
        }

        var menu = new ContextMenu { PlacementTarget = _export, Placement = PlacementMode.Bottom };
        _export!.ContextMenu = menu;
        menu.Closed += (_, _) => _export.ContextMenu = null;
        if (result is not null) AddItem("SongClip.ExportFinished", () => ExportFinished(result));
        AddItem("SongClip.KandinskyExport", () => _ = ExportWithoutKandinskyAsync(intermediate));
        menu.IsOpen = true;

        void AddItem(string key, Action action)
        {
            var item = new MenuItem { Header = _l(key) };
            AutomationProperties.SetAutomationId(item, key);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private SaveFileDialog ExportDialog(string suffix = "") => new()
    {
        InitialDirectory = AIHub.Services.ResultPaths.Preferred(AIHub.Models.ResultKind.Video),
        Filter = "MP4|*.mp4",
        FileName = (_project.Name.Length > 0 ? _project.Name : "clip") + suffix + ".mp4"
    };

    private void ExportFinished(SongClipResult result)
    {
        var dialog = ExportDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var input = _store.Resolve(_project.Id, result.File);
            if (!_store.CanExportTo(_project.Id, dialog.FileName)) { _status.Text = _l("SongClip.Library.ExportOutside"); return; }
            if (_project.HasArtwork || result.LightPro) ExportWithIntro(input, dialog.FileName, result.Id);
            else
            {
                File.Copy(input, dialog.FileName, true);
                _status.Text = _l("SongClip.Saved");
                RecordExport(_project, result.Id, false);
            }
        }
        catch (Exception error) { _status.Text = error.Message; }
    }

    private async Task ExportWithoutKandinskyAsync(SongClipKandinskyExport.Source source)
    {
        if (FindUnimprovedClip() != source) { _status.Text = _l(SongClipKandinskyExport.InvalidSource); return; }
        var dialog = ExportDialog(" — " + _l("SongClip.KandinskyExportSuffix"));
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var project = _project;
            var attemptId = project.PendingAttemptId;
            if (!_store.CanExportTo(project.Id, dialog.FileName)) { _status.Text = _l("SongClip.Library.ExportOutside"); return; }
            if (project.HasArtwork) ExportWithIntro(source.File, dialog.FileName, attemptId, source);
            else
            {
                await SongClipKandinskyExport.SaveAsync(source, dialog.FileName, ApplicationBackgroundOperations.ExitToken);
                _status.Text = _l("SongClip.Saved");
                RecordExport(project, attemptId, true);
            }
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
    }

    private void ExportWithIntro(string input, string target, string id, SongClipKandinskyExport.Source? intermediate = null)
    {
        var project = _project;
        if (Window.GetWindow(this) is not { } owner) return;
        bool required = project.Results.Any(r => r.Id == id && r.LightPro);
        if (project.Song.Length == 0 && (project.IntroEnabled || required))
        {
            _status.Text = _l("SongClip.Intro.NoSong");
            return;
        }
        var song = project.Song.Length == 0 ? "" : _store.Resolve(project.Id, project.Song);
        var fallbackTitle = IntroSongTitle(_project, song);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        var dialog = new Window { ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height };
        PromptDialogUi.Configure(dialog, owner, _l("SongClip.Export"));
        dialog.Width = 440; dialog.MinWidth = 350; dialog.MinHeight = 0;
        AutomationProperties.SetAutomationId(dialog, "SongClip.Intro.ExportWindow");
        var panel = new StackPanel { Margin = new(16) };
        var message = new TextBlock { Text = _l("SongClip.Intro.Exporting"), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(message);
        var progressBar = new System.Windows.Controls.ProgressBar { IsIndeterminate = true, Height = 6, Margin = new(0, 12, 0, 12) };
        AutomationProperties.SetAutomationId(progressBar, "SongClip.Intro.ExportProgress");
        panel.Children.Add(progressBar);
        var abort = PromptDialogUi.Button(_l("Common.Cancel"), dialog.Close);
        abort.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        panel.Children.Add(abort);
        dialog.Content = panel;
        bool finished = false;
        var progress = new Progress<SongClipIntro.ExportProgress>(update =>
        {
            if (finished || cancel.IsCancellationRequested) return;
            message.Text = update.Fraction is { } fraction ? string.Format(_l(update.Stage), fraction) : _l(update.Stage);
            progressBar.IsIndeterminate = !update.Fraction.HasValue;
            if (update.Fraction is { } value) progressBar.Value = value * 100;
        });
        dialog.Closing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            abort.IsEnabled = false;
            message.Text = _l("SongClip.Intro.Canceling");
            cancel.Cancel();
        };
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                await using var read = intermediate is not null
                    ? await SongClipKandinskyExport.OpenVerifiedAsync(intermediate, cancel.Token)
                    : File.OpenRead(input);
                var options = project.Credits ?? new();
                var text = options.Enabled || required ? (await ReadCreditsAsync(project, song, input, options, id, cancel.Token))
                    .Text.Apply(options, id) : new CreditText("", "", "", "");
                var artwork = new SongClipIntro.Artwork(project.IntroEnabled || required, project.IntroAge18,
                    CreditPlan.Create(text, options.SpeedPercent));
                await SongClipIntro.ExportAsync(input, song, fallbackTitle, target, cancel.Token, progress, artwork);
                _status.Text = _l("SongClip.Intro.Exported");
                RecordExport(project, id, intermediate != null);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                _status.Text = _l("SongClip.Intro.ExportCanceled");
            }
            catch (Exception error) { _status.Text = IntroError("SongClip.Intro.ExportFailed", error); }
            finally { finished = true; dialog.Close(); }
        };
        dialog.ShowDialog();
    }
}
