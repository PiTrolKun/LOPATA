using System.Windows;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private string? _lightLayerFocus;

    private UIElement LightLayerEditor(LightCard card)
    {
        if (card.Category is not ("performer" or "character" or "creature" or "crowd"))
            return new W.StackPanel { Visibility = Visibility.Collapsed };
        var body = MS(LightText(MT("Layers"), 17, true), MaterialHint(MT("LayersHint")));
        foreach (var layer in card.Layers ?? [])
        {
            var row = MS();
            void Field(string key, string value, Action<string> write, int lines = 1)
            {
                row.Children.Add(LightText(MT(key), 15, true));
                var field = MaterialInput(key, value, write, lines, layer.Id);
                row.Children.Add(field);
                if (key == "LayerName" && _lightLayerFocus == layer.Id)
                {
                    _lightLayerFocus = null;
                    field.Loaded += (_, _) =>
                    {
                        field.Focus();
                        field.BringIntoView(new Rect(0, -45, field.ActualWidth, field.ActualHeight + 145));
                    };
                }
            }
            Field("LayerName", layer.Name, text => layer.Name = text);
            Field("LayerLook", layer.Look, text => layer.Look = text, 2);
            Field("LayerOver", layer.Over, text => layer.Over = text);
            Field("LayerFit", layer.Fit, text => layer.Fit = text);
            Field("LayerInitial", layer.Initial, text => layer.Initial = text);
            Field("LayerAllowed", layer.Allowed, text => layer.Allowed = text, 2);
            if (layer.Resolution is { } answer)
            {
                row.Children.Add(MaterialHint(answer.Question));
                Field("LayerAnswer", answer.Answer, text => layer.Resolution = answer with { Answer = text, Delegated = false }, 2);
            }
            var actions = MW(MB(layer.File.Length > 0 ? "ReplacePhoto" : "LayerPhoto",
                () => _ = AttachLightPhotosAsync(card, layer: layer), suffix: layer.Id));
            if (layer.File.Length > 0)
            {
                row.Children.Add(MaterialPhoto(layer.File, 110));
                actions.Children.Add(MB("RemovePhoto", () =>
                {
                    layer.File = layer.Description = "";
                    UpdateLightReferences(); LightChanged(); LightRefresh();
                }, suffix: layer.Id));
            }
            actions.Children.Add(MB("RemoveLayer", () =>
            {
                if (!layer.Empty && !MaterialDialog(MT("RemoveLayer"), LightText(MT("LayerRemoveHint")))) return;
                card.Layers!.Remove(layer);
                if (card.Layers.Count == 0) card.Layers = null;
                UpdateLightReferences(); LightChanged(); LightRefresh();
            }, suffix: layer.Id));
            row.Children.Add(actions);
            body.Children.Add(Panel(row));
        }
        body.Children.Add(MB("AddLayer", () =>
        {
            var added = new LightLayer();
            (card.Layers ??= []).Add(added);
            _lightLayerFocus = added.Id;
            LightChanged(); LightRefresh();
        }, suffix: card.Id));
        return Panel(body);
    }
}
