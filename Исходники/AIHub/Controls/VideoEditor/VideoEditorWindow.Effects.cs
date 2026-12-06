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
        panel.Children.Add(actions);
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
        var assets = Project.Assets.Where(asset => asset.Kind is "image" or "svg").ToArray();
        _overlayMaterial.ItemsSource = assets;
        _overlayMaterial.SelectedValue = assets.Any(asset => Equals(asset.Id, selected)) ? selected : assets.LastOrDefault()?.Id;
    }

    private async Task ImportOverlayAsync()
    {
        if (_busy) return;
        var picker = new OpenFileDialog { Title = T("ImportOverlay"), Filter = "PNG, WebP, SVG|*.png;*.webp;*.svg" };
        if (picker.ShowDialog(this) != true) return;
        var at = _position;
        var project = Project;
        _busy = true;
        VideoAsset asset;
        try
        {
            await VideoRuntime.PrepareAsync(_lifetime.Token);
            asset = await VideoImport.ReadAsync(picker.FileName, VideoPreviewAssets.DirectoryFor(project), _lifetime.Token);
        }
        finally { _busy = false; }
        if (!_closed && ReferenceEquals(project, Project)) AddOverlayToProject(asset, at);
    }

    private void AddOverlayToProject(VideoAsset asset, double at) => Edit(project =>
    {
        if (asset.Kind is not ("image" or "svg")) throw new InvalidOperationException("VideoEditor.UnsupportedMedia");
        if (project.Tracks.Count >= 256) throw new InvalidOperationException("VideoEditor.MoveTrackLimit");
        if (project.Assets.All(existing => existing.Id != asset.Id)) project.Assets.Add(asset);
        var clip = new VideoClip { AssetId = asset.Id, Start = at, Duration = Math.Min(2, Math.Max(1 / project.Fps, project.Duration - at)) };
        var track = new VideoTrack { Kind = "video", Name = T("OverlayTrack"), Clips = [clip] };
        project.Tracks.Add(track);
        _timeline.SelectItems([new(clip.Id)]);
    });
}
