using System.Windows;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private LightInquiry? LightDetailAt(int step) =>
        Light.DetailCheck?.Step == step ? Light.Inquiry : null;

    private UIElement LightDetailPage(LightInquiry pending)
    {
        var card = Mat.Cards.FirstOrDefault(c => c.Id == pending.CardId);
        var body = MS(MH(_l("LightPro.Detail.Title")),
            LightText((card == null ? "" : CardName(card) + " · ") + pending.Item, 16, true),
            LightText(pending.Question, 19), MaterialHint(_l("LightPro.Detail.Help")),
            LightInput("DetailAnswer", pending.Input, v => pending.Input = v));
        var buttons = MW(LightButton(MT(pending.Photo.Length == 0 ? "FromFiles" : "ReplacePhoto"),
            () => _ = LightDetailPhotoAsync(pending), "DetailPhoto"));
        if (pending.Photo.Length != 0)
        {
            body.Children.Add(MaterialPhoto(pending.Photo, 170));
            buttons.Children.Add(LightButton(MT("RemovePhoto"), () =>
            {
                pending.Photo = ""; LightRefresh(); Checkpoint();
            }, "DropDetailPhoto"));
        }
        body.Children.Add(buttons);
        body.Children.Add(Panel(MS(MaterialHint(_l("LightPro.Detail.Proposal")), LightText(pending.Advice),
            LightButton(_l("LightPro.TrustOne"), () => _ = LightAnswerDetailAsync(pending, true), "DelegateDetail"))));
        return Panel(body);
    }

    private async Task LightDetailPhotoAsync(LightInquiry pending)
    {
        if (_materialImport || _lightWorking || Light.Inquiry != pending) return;
        var project = _project;
        _materialImport = true;
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = MT("FromFiles"), Filter = MT("Pictures") + "|*.png;*.jpg;*.jpeg;*.webp", CheckFileExists = true
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            var file = await _store.ImportAsync(project.Id, dialog.FileName, ApplicationBackgroundOperations.ExitToken);
            if (_lightHost == null || _project != project || !ReferenceEquals(Light.Inquiry, pending)) return;
            if (Mat.Cards.FirstOrDefault(c => c.AllFiles.Contains(file, StringComparer.OrdinalIgnoreCase)) is { } used)
            {
                LightNotice(MT("PhotoBusy", CardName(used)));
                return;
            }
            pending.Photo = file;
            LightRefresh(); Checkpoint();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LightNotice(FormatEngineProgress(ex.Message)); }
        finally { _materialImport = false; }
    }

    private async Task LightAnswerDetailAsync(LightInquiry pending, bool delegated)
    {
        if (_lightWorking || _materialImport || _lightHost == null ||
            !ReferenceEquals(pending, LightDetailAt(Light.Step))) return;
        if (!delegated && pending.Photo.Length == 0 && string.IsNullOrWhiteSpace(pending.Input))
        {
            LightNotice(_l("LightPro.Detail.Need"));
            return;
        }
        Light.ResolveDetail(pending.Input, delegated);
        UpdateLightReferences();
        _lightChecked = false;
        LightRefresh();
        if (Checkpoint() && Light.Inquiry == null) await LightRunAsync("details");
    }

    private string DetailValue(LightResolution answer) =>
        (answer.Delegated ? _l("LightPro.Detail.Chosen") + " · " : "") +
        (answer.Answer.Length == 0 ? _l("LightPro.Detail.FromPhoto") : answer.Answer);

    private IEnumerable<string> LightDetailText()
    {
        foreach (var card in Mat.Cards)
        foreach (var layer in card.Wardrobe)
        {
            var fields = new[]
            {
                ("LayerLook", layer.Look), ("LayerOver", layer.Over), ("LayerFit", layer.Fit),
                ("LayerInitial", layer.Initial), ("LayerAllowed", layer.Allowed),
                ("LayerAnswer", layer.Accepted is { } answer ? DetailValue(answer) : ""),
                ("LayerPhoto", layer.Description)
            };
            yield return string.Join("\n", new[] { CardName(card) + " · " + layer.Name }.Concat(fields
                .Where(x => !string.IsNullOrWhiteSpace(x.Item2)).Select(x => MT(x.Item1) + " · " + x.Item2)));
        }
        foreach (var item in Light.Resolutions.Except(Mat.Cards.SelectMany(c => c.Wardrobe)
            .Select(l => l.Accepted).OfType<LightResolution>()))
            yield return item.Item + " · " + DetailValue(item);
    }

    private UIElement LightDetailPhotos()
    {
        var strip = MW();
        foreach (var card in Mat.Cards)
        {
            foreach (var layer in card.Wardrobe.Where(x => x.File.Length > 0))
                strip.Children.Add(MS(MaterialPhoto(layer.File, 110), MaterialHint(CardName(card) + " · " + layer.Name)));
            if (Light.PropDetails?.Any(d => d.CardId == card.Id) == true)
                foreach (var file in card.Files)
                    strip.Children.Add(MS(MaterialPhoto(file, 110), MaterialHint(CardName(card))));
        }
        return strip;
    }
}
