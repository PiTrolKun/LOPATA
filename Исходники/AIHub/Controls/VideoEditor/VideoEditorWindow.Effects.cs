using System.Windows;
using System.Windows.Controls;
using AIHub.Services.VideoEditor;
using ComboBox = System.Windows.Controls.ComboBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private readonly ComboBox _overlayMaterial = new()
        { DisplayMemberPath = "Name", SelectedValuePath = "Id", MinWidth = 160, Margin = new(0, 0, 6, 4) };

    private TabItem BuildEffectsTab()
    {
        var panel = new StackPanel { Margin = new(10) };
        panel.Children.Add(new TextBlock { Text = T("EffectsOverlayHint"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) });
        var actions = new WrapPanel();
        actions.Children.Add(B("CreateSvgOverlay", () => Safe(GenerateSvgAsync)));
        actions.Children.Add(B("ImportOverlay", () => Safe(ImportOverlayAsync)));
        actions.Children.Add(B("CreateParticles", () => Safe(CreateParticlesAsync)));
        actions.Children.Add(B("GlTransition", () => Safe(ChooseGlTransitionAsync)));
        actions.Children.Add(B("WanAlpha", () => Safe(CreateWanAlphaAsync)));
        panel.Children.Add(actions);
        panel.Children.Add(BuildParticleStatus());
        panel.Children.Add(BuildGlDraft());
        panel.Children.Add(BuildWanAlphaDraft());
        var insert = new WrapPanel { Margin = new(0, 4, 0, 0) };
        Help(_overlayMaterial, "OverlayMaterial");
        insert.Children.Add(_overlayMaterial);
        var add = B("AddOverlay", () =>
        {
            if (_overlayMaterial.SelectedItem is VideoAsset asset) AddOverlayToProject(asset, _position);
        });
        add.IsEnabled = false;
        _overlayMaterial.SelectionChanged += (_, _) => add.IsEnabled = _overlayMaterial.SelectedItem is VideoAsset;
        insert.Children.Add(add);
        panel.Children.Add(insert);
        BindMenu(panel, menu =>
        {
            foreach (UIElement control in actions.Children) AddControlMenuItem(menu, control);
            AddControlMenuItem(menu, add);
        });
        return new TabItem { Header = T("EffectsTab"), Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
    }

    private void RefreshOverlayMaterials()
    {
        var selected = _overlayMaterial.SelectedValue;
        var assets = Project.Assets.Where(VideoOverlays.IsMaterial).ToArray();
        _overlayMaterial.ItemsSource = assets;
        _overlayMaterial.SelectedValue = assets.Any(asset => Equals(asset.Id, selected)) ? selected : assets.LastOrDefault()?.Id;
        UpdateParticleDraft();
        UpdateGlDraft();
        UpdateWanAlphaDraft();
    }

    private async Task ImportOverlayAsync()
    {
        if (_busy) return;
        var picker = new OpenFileDialog { Title = T("ImportOverlay"), Filter = "PNG, WebP, SVG, MOV|*.png;*.webp;*.svg;*.mov" };
        if (picker.ShowDialog(this) != true) return;
        var at = _position;
        var project = Project;
        _busy = true;
        VideoAsset asset;
        try
        {
            await VideoRuntime.PrepareAsync(_lifetime.Token);
            asset = await VideoImport.ReadAsync(picker.FileName, VideoPreviewAssets.DirectoryFor(project), _lifetime.Token);
            if (!VideoOverlays.IsMaterial(asset)) throw new InvalidOperationException("VideoEditor.UnsupportedMedia");
            if (asset.HasAlpha) await VideoPreviewAssets.PrepareAsync(project, asset, _lifetime.Token);
        }
        finally { _busy = false; }
        if (!_closed && ReferenceEquals(project, Project)) AddOverlayToProject(asset, at);
    }

    private void AddOverlayToProject(VideoAsset asset, double at) => Edit(project =>
    {
        var clip = VideoOverlays.Insert(project, asset, T("OverlayTrack"), at);
        _timeline.SelectItems([new(clip.Id)]);
    });
}
