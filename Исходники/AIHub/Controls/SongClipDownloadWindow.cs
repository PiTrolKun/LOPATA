using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Button=System.Windows.Controls.Button;
using ProgressBar=System.Windows.Controls.ProgressBar;
using Orientation=System.Windows.Controls.Orientation;

namespace AIHub.Controls;

internal sealed class SongClipDownloadWindow:Window
{
    internal System.Net.Http.HttpClient? DownloadClient { get; init; }
    private CancellationTokenSource? _cancel;
    private readonly Func<string,string> _l;
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap};
    private readonly StackPanel _files=new();
    private readonly ProgressBar _progress=new(){Minimum=0,Maximum=100,Height=9,Margin=new(0,8,0,8)};
    private readonly Button _download=new(),_stop=new();
    private readonly ManagedModelArtifactCard[] _cards;
    private bool WaveCut => _cards.Any(c => c.ModelArtifactId == SongClipWaveCut.Id);
    private bool UsesMaintenanceComfy => _cards.Any(card => card.ModelArtifactId == VideoH3Catalog.Comfy047Id);
    private readonly Dictionary<string, TextBlock> _rows = new();
    private readonly ManagedModelLibraryStore _store;
    private readonly int _connections;
    private bool _busy;
    private readonly string _model, _root;
    private readonly bool _deno, _acquisitionOnly, _denoAccelerated;
    internal SongClipDownloadWindow(Window owner,Func<string,string> l,string root,int connections,string model=H3MusicRunner.ModelId,string? mode=SongClipDeno.Mode,bool autoDownload=false,ManagedModelArtifactCard[]? requestedCards=null,bool denoAccelerated=false, long? missingBytes=null, ManagedModelLibraryStore? store=null)
    {
        if(SongClipVariantCatalog.IsRetiredModel(model, mode))throw new InvalidOperationException(l(SongClipVariantCatalog.RetiredMessageKey));
        Owner=owner;_l=l;_connections=connections;MusicWishUi.PrepareWindow(this,l("SongClip.Components"),"SongClip.Download.Window",820);Height=580;MinWidth=600;MinHeight=400;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;SetResourceReference(BackgroundProperty,"WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty,"TextPrimaryBrush");
        Resources.MergedDictionaries.Insert(0,owner.Resources);
        _model=model;_root=root;
        _store = store ?? new();
        _deno = model == H3MusicRunner.ModelId && mode == SongClipDeno.Mode;
        _denoAccelerated = _deno && denoAccelerated;
        _acquisitionOnly=requestedCards is not null;
        _cards = requestedCards ?? SongClipVariantCatalog.Cards(SongClipVariantCatalog.Current(model, mode).Id, root, _denoAccelerated);
        if (missingBytes is > 0)
            _files.Children.Add(new TextBlock { Text = string.Format(l("SongClip.WaveCutMissing"), Math.Ceiling(missingBytes.Value / 1048576d)),
                TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        foreach (var card in _cards) _store.Upsert(card);
        foreach(var card in _cards) {
            _files.Children.Add(new TextBlock{Text=card.DisplayName,FontWeight=FontWeights.SemiBold,Margin=new(0,9,0,4)});
            foreach(var file in card.Files) {
                var row=new TextBlock{Text="○ "+file.RelativePath,Margin=new(0,3,0,3),TextWrapping=TextWrapping.Wrap};
                _rows[card.ModelArtifactId+"/"+file.RelativePath]=row;_files.Children.Add(row);
            }
        }
        var panel=new DockPanel{Margin=new(20)};Content=panel;
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);panel.Children.Add(bottom);
        bottom.Children.Add(_status);bottom.Children.Add(_progress);var buttons=new StackPanel{Orientation=Orientation.Horizontal};bottom.Children.Add(buttons);
        _download.Content=l("SongClip.Download");_download.Padding=new(12,8,12,8);_download.Click+=async(_,_)=>await Prepare(true);buttons.Children.Add(_download);
        _stop.Content=l("SongClip.Stop");_stop.Padding=new(12,8,12,8);_stop.Click+=(_,_)=>_cancel?.Cancel();buttons.Children.Add(_stop);
        panel.Children.Add(new ScrollViewer{Content=_files,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        AutomationProperties.SetAutomationId(this,"SongClip.Download.Window");
        Loaded+=async(_,_)=>await Prepare(autoDownload);
        Closing+=(_,_)=>_cancel?.Cancel();
    }
    private async Task Prepare(bool download)
    {
        if(_busy)return;_busy=true;_download.IsEnabled=false;_stop.IsEnabled=true;
        var cancel = _cancel = new CancellationTokenSource();
        var token = cancel.Token;
        bool IsCurrent() => _cancel == cancel && !token.IsCancellationRequested;
        var total=_cards.Sum(c=>c.TotalBytes);long completed=0;
        var preparing = false;
        using var acquisition=new ManagedModelAcquisitionService(_store, DownloadClient){MaximumParallelConnections=_connections};
        try {
            using var audit=ComponentAudit.CaptureOperation();
            if(download)await ComponentLicenseGate.EnsureAsync(_cards.Select(c=>c.ModelArtifactId).ToArray(),token);
            var ready=true;
            foreach(var card in _cards) {
                var offset=completed;
                _status.Text=card.DisplayName;
                var progress=new Progress<ManagedModelDownloadProgress>(p=>{
                    if (!IsCurrent() || preparing) return;
                    var value=100d*(offset+p.DownloadedBytes)/Math.Max(1,total);
                    var checking=WaveCut && p.Stage is "assembling" or "verifying" or "verified";
                    _progress.Value=checking ? Math.Max(_progress.Value,value) : value;
                    if(_rows.TryGetValue(card.ModelArtifactId+"/"+p.FileName,out var row))row.Text=(p.Stage=="verifying"?"… ":"↓ ")+p.FileName;
                    _status.Text=checking
                        ? $"{card.DisplayName} · {_l("Models.Stage."+p.Stage)}" + (p.FileName.Length>0 ? " · "+p.FileName : "")
                        : $"{card.DisplayName} · {(offset+p.DownloadedBytes)/1048576d:F0}/{total/1048576d:F0} MB · {p.BytesPerSecond/1048576d:F1} MB/s";
                });
                // An older library receipt must not hide a changed file detected during preflight.
                ManagedModelArtifactCard checkedCard;
                using (WaveCut ? ComponentAudit.ForceFull() : null)
                    checkedCard=await acquisition.VerifyAsync(card.ModelArtifactId,progress,token);
                if(checkedCard.Status!=ManagedModelStatuses.Installed && download)checkedCard=await acquisition.DownloadAsync(card.ModelArtifactId,progress,token);
                ready &= checkedCard.Status==ManagedModelStatuses.Installed;completed+=card.TotalBytes;
                if(checkedCard.Status==ManagedModelStatuses.Installed)foreach(var f in card.Files)_rows[card.ModelArtifactId+"/"+f.RelativePath].Text="✓ "+f.RelativePath;
            }
            if (ready)
            {
                preparing = true;
                _status.Text = _l("SongClip.Preparing");
                if (!_acquisitionOnly)
                {
                    var report = BindPreparationStatus(_status, IsCurrent);
                    if (_deno) await SongClipDenoComponents.PrepareAsync(_root, _connections, token, report, _denoAccelerated, UsesMaintenanceComfy);
                    else if (_model == PiH3Components.ModelId) await GeekatplayComponents.PrepareAsync(_root, _connections, token, report, _model);
                }
                token.ThrowIfCancellationRequested();
                _progress.Value = 100;
                DialogResult = true;
            }
            else _status.Text=_l("SongClip.DownloadRequired");
        }
        catch(OperationCanceledException)
        {
            preparing = true;
            _status.Text = _l(WaveCut ? "SongClip.WaveCutCanceled" : "SongClip.Canceled");
        }
        catch(System.Net.Http.HttpRequestException error) when (WaveCut)
        {
            preparing = true;
            _status.Text = _l(error.StatusCode == System.Net.HttpStatusCode.NotFound
                ? "SongClip.WaveCutNotFound" : "SongClip.WaveCutNetwork") + "\n" + error.Message;
        }
        catch(System.IO.InvalidDataException error) when (WaveCut)
        {
            preparing = true;
            _status.Text = _l("SongClip.WaveCutIncomplete") + "\n" + error.Message;
        }
        catch(Exception error){preparing = true; _status.Text=error.Message;}
        finally{_cancel=null;cancel.Dispose();_busy=false;_download.IsEnabled=true;_stop.IsEnabled=false;}
    }

    internal static Action<string> BindPreparationStatus(TextBlock target, Func<bool> isCurrent)
    {
        var dispatcher = target.Dispatcher;
        return message =>
        {
            void Update()
            {
                if (isCurrent()) target.Text = message;
            }

            if (dispatcher.CheckAccess()) Update();
            else dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)Update);
        };
    }
}
