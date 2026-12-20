using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoRepair;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;
using Cursors = System.Windows.Input.Cursors;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.IO.Path;

namespace AIHub.Controls;

public partial class VideoRepairView
{
    internal string ProjectPath => session.Store.FilePath;
    internal async Task LoadAsync()
    {
        if (P.SourceId.Length == 0) { Say(T("ImportHint")); return; }
        Import.IsEnabled=false;
        await WorkAsync(async ct =>
        {
            await session.LoadSourceAsync(null,ct);
            OpenPlayer();
        },"Loading");
    }
    async Task PickVideoAsync()
    {
        if (Ready || Busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("Video")+"|*.mp4;*.mov;*.avi;*.m4v;*.webm;*.mkv" };
        if (dialog.ShowDialog(owner)==true) await ImportAsync(dialog.FileName);
    }
    async Task ImportAsync(string path)
    {
        if (Ready || Busy || P.SourceId!="") return;
        try
        {
            var bytes = new FileInfo(path).Length;
            var sameDisk=string.Equals(Path.GetPathRoot(ProjectPath),Path.GetPathRoot(session.Folder),StringComparison.OrdinalIgnoreCase);
            if (VrpStore.AvailableBytes(ProjectPath)<(sameDisk?2:1)*bytes || VrpStore.AvailableBytes(session.Folder)<bytes)
                throw new IOException("VideoRepair.ProjectSpace");
            if (MessageBox.Show(owner,F("CopySize",bytes/1048576d),T("Import"),MessageBoxButton.OKCancel)!=MessageBoxResult.OK) return;
            await WorkAsync(async ct =>
            {
                await session.LoadSourceAsync(path,ct);
                OpenPlayer();
            },"Importing");
        }
        catch (Exception ex) { Error(ex); }
    }
    void OpenPlayer()
    {
        FileTitle.Text = $"{Path.GetFileName(ProjectPath)}   ·   {P.Width} × {P.Height}   ·   {P.Fps:0.###} fps";
        thumbnails = LoadBitmap(session.Strip);
        Original.Source = new Uri(session.Source);
        Original.Play(); Original.Pause();
        if (P.Layers.Count==0) AddLayer(true);
        else SelectLayer(Selected ?? P.Layers[0]);
        RefreshEnabled(); LayoutFrame(); DrawFilm(); UpdatePreview();
    }

    async Task LeaveAsync(bool choose)
    {
        if (Busy || disposed) return;
        PauseVideo();
        if (!await SaveNowAsync()) return;
        leave(choose);
    }

    void Changed()
    {
        if (updating || disposed) return;
        dirty = true;
        if (saving) { pending = true; return; }
        _ = SaveNowAsync();
    }
    async Task<bool> SaveNowAsync()
    {
        if (saving || disposed) return false;
        saving = true;
        Save.IsEnabled = false;
        try
        {
            do
            {
                pending = false;
                await session.Store.SaveAsync();
            } while (pending);
            dirty = false;
            Save.ToolTip = T("Saved");
            if (Status.Text == T("Unsaved")) Say(T("Saved"));
            return true;
        }
        catch (Exception ex)
        {
            dirty = true; Log(ex.Message); Say(T("Unsaved")); Save.ToolTip = ex.Message;
            return false;
        }
        finally { saving = false; if (!disposed) RefreshEnabled(); }
    }

    async Task PickSampleAsync()
    {
        if (!Writable) return;
        var file = new Microsoft.Win32.OpenFileDialog { Filter = T("Image")+"|*.png;*.jpg;*.jpeg;*.bmp" };
        if (file.ShowDialog(owner)!=true) return;
        var e = Edit;
        await WorkAsync(async ct =>
        {
            _ = LoadBitmap(file.FileName,240);
            e.SampleId = await Task.Run(()=>session.Store.AddFile(file.FileName,ct),ct);
            Changed(); await UpdateSampleAsync();
        },"Importing");
    }
    async Task UpdateSampleAsync()
    {
        var id = (candidate?.Edit ?? Selected?.Edit)?.SampleId;
        SampleRow.Visibility=Show(!string.IsNullOrEmpty(id));
        Sample.Source = null;
        if (string.IsNullOrEmpty(id)) return;
        try
        {
            var path = await session.GetAsync(id,lifetime.Token);
            if (!disposed && (candidate?.Edit ?? Selected?.Edit)?.SampleId == id) Sample.Source = LoadBitmap(path,148);
        }
        catch (Exception ex) { Error(ex); }
    }
    void ExportMenu()
    {
        if (!Ready || extra!=null || cropping) return;
        PauseVideo();
        var menu = new ContextMenu { PlacementTarget = Export };
        void Add(string title,int first,int end)
        {
            var item = new System.Windows.Controls.MenuItem { Header = T(title) };
            item.Click += async (_,_) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "MP4|*.mp4", DefaultExt = ".mp4",
                    FileName = Path.GetFileNameWithoutExtension(ProjectPath)+" - "+T(title),
                    InitialDirectory = Path.GetDirectoryName(ProjectPath), OverwritePrompt = false };
                if (dlg.ShowDialog(owner)!=true) return;
                if (File.Exists(dlg.FileName)) { Say(T("Exists")); return; }
                await WorkAsync(async ct =>
                {
                    await session.ExportAsync(dlg.FileName,first,end,ct);
                    Say(F("Exported",dlg.FileName));
                },"Exporting");
            };
            menu.Items.Add(item);
        }
        Add("Whole",0,P.FrameCount);
        if (Selected!=null) Add("Fragment",Edit.StartFrame,Edit.EndFrame);
        menu.IsOpen=true;
    }
}
