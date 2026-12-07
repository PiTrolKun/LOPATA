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
        try { File.Copy(_store.Resolve(_project.Id, result.File), dialog.FileName, true); _status.Text = _l("SongClip.Saved"); }
        catch (Exception error) { _status.Text = error.Message; }
    }

    private async Task ExportWithoutKandinskyAsync(SongClipKandinskyExport.Source source)
    {
        if (FindUnimprovedClip() != source) { _status.Text = _l(SongClipKandinskyExport.InvalidSource); return; }
        var dialog = ExportDialog(" — " + _l("SongClip.KandinskyExportSuffix"));
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await SongClipKandinskyExport.SaveAsync(source, dialog.FileName, ApplicationBackgroundOperations.ExitToken);
            _status.Text = _l("SongClip.Saved");
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
    }
}
