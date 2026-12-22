using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private void RefreshModelLabel()
    {
        _modelDownload.Visibility = IsUltra ? Visibility.Collapsed : Visibility.Visible;
        if (IsUltra)
        {
            _model.SetResourceReference(StyleProperty, "SongClipUltraModel");
            _model.Content = new TextBlock { Text = SongClipUltra.Title, FontWeight = FontWeights.SemiBold };
            _model.ToolTip = null;
            System.Windows.Automation.AutomationProperties.SetName(_model, SongClipUltra.Title);
            return;
        }
        _model.ClearValue(StyleProperty);
        _model.ToolTip = _l("SongClip.BundleSizeHint");
        System.Windows.Automation.AutomationProperties.SetName(_model, _l("SongClip.Model"));
        var variant=SongClipVariantCatalog.Current(_project.Model,_project.Settings.Motion.Mode);
        _model.Content=new TextBlock {Text=variant.Retired?_l("SongClip.RetiredModelLabel"):variant.Family+" → "+variant.Title+"…",TextWrapping=TextWrapping.Wrap};
    }
    internal bool SelectVariant(string id)
    {
        var variant=SongClipVariantCatalog.Find(id);
        if(!variant.Available || variant.Retired)return false;
        if(_busy || OwnOperation || IsUltra || !Checkpoint())return false;
        SongClipAttemptRetirement.ClearRetiredCheckpoint(_store, _project);
        if (variant.Id != SongClipDeno.Mode && _project.NewDirection == true)
        {
            if (!_project.CanChooseDirection) { _status.Text = _l("SongClip.Direction.Unsupported"); return false; }
            _project.NewDirection = false;
        }
        _project.Model=variant.Model;
        _project.Settings.Motion = _project.Settings.Motion with { Mode = variant.Mode };
        LoadFields();return Checkpoint();
    }
    private void OpenModelPicker()
    {
        if(_busy || OwnOperation || IsUltra || !Checkpoint())return;
        try {
            if(!Path.IsPathFullyQualified(_root)){_status.Text=_l("Generation.StorageRequired");return;}
            var picker=new SongClipModelWindow(Window.GetWindow(this),_l,_root,_project.Model,_project.Settings.Motion.Mode,
                denoAccelerated:_project.Settings.Deno?.UsesAcceleration==true);
            if(picker.ShowDialog()!=true || picker.Request is not {} request)return;
            // ShowDialog has returned: the picker is closed before any downloader is constructed.
            ApplyPickerRequest(request);
        }
        catch(Exception error){_status.Text=error.Message;}
    }
    internal void ApplyPickerRequest(SongClipPickerRequest request)
    {
        if(_busy || OwnOperation || IsUltra)return;
        if(request.Action is SongClipPickerAction.Use or SongClipPickerAction.Download
            &&SongClipVariantCatalog.Find(request.Id).Retired){_status.Text=_l(SongClipVariantCatalog.RetiredMessageKey);return;}
        if(request.Action==SongClipPickerAction.Use) {
            if(!SelectVariant(request.Id))return;
            var selectedCards = SongClipVariantCatalog.Cards(request.Id, _root, _project.Settings.Deno?.UsesAcceleration == true);
            if (OffersCodecOpsd(request.Id)) selectedCards = [.. selectedCards, SongClipDenoCodecOpsd.Card(_root)];
            if(SongClipVariantCatalog.Presence(selectedCards).Ready)return;
        }
        if(ApplicationBackgroundOperations.Current is {BlocksNewWork:true} background){background.ReportBlocked();_status.Text=_l("SongClip.OtherOperation");return;}
        var isGroup=request.Action is SongClipPickerAction.DownloadGroup or SongClipPickerAction.DownloadBase;
        var variant=isGroup?SongClipVariantCatalog.AvailableFamily(request.Id):SongClipVariantCatalog.Find(request.Id);
        if(variant is null){_status.Text=_l(SongClipVariantCatalog.Variants.Any(v=>v.Family==request.Id&&v.Retired)
            ?SongClipVariantCatalog.RetiredMessageKey:"SongClip.Pending");return;}
        var accelerated=_project.Settings.Deno?.UsesAcceleration==true;
        var cards=request.Action==SongClipPickerAction.DownloadBase?SongClipVariantCatalog.BaseCards(request.Id,_root)
            :request.Action==SongClipPickerAction.DownloadGroup?SongClipVariantCatalog.GroupCards(request.Id,_root,accelerated):null;
        var codec = !isGroup && OffersCodecOpsd(variant.Id);
        if (codec)
            cards = [.. SongClipVariantCatalog.Cards(variant.Id, _root, accelerated), SongClipDenoCodecOpsd.Card(_root)];
        if(cards is {Length:0})return;
        if(new SongClipDownloadWindow(Window.GetWindow(this),_l,_root,_connections,variant.Model,variant.Mode,
            autoDownload:!codec,requestedCards:cards,denoAccelerated:accelerated).ShowDialog()==true)_status.Text=_l("SongClip.ComponentsReady");
        RefreshModelLabel();
    }

    private bool OffersCodecOpsd(string variant) =>
        !IsUltra && variant == SongClipDeno.Mode && SongClipDenoCodecOpsd.NeedsManagedBundle(
            _project.Settings.Deno is { Turbo: true, SituationalTurbo: false }, SongClipReferences.For(_project).Length);

    private void OpenComponents()
    {
        if(_busy || OwnOperation || IsUltra)return;
        try {
            if(!Path.IsPathFullyQualified(_root)){_status.Text=_l("Generation.StorageRequired");return;}
            var variant=SongClipVariantCatalog.Current(_project.Model,_project.Settings.Motion.Mode);
            if(variant.Retired){OpenModelPicker();return;}
            if(!variant.Available){_status.Text=_l("SongClip.Pending");return;}
            ApplyPickerRequest(new(SongClipPickerAction.Download,variant.Id));
        }
        catch(Exception error){_status.Text=error.Message;}
    }
}
