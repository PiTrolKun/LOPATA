using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Models;
using AIHub.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AIHub.Controls;

public sealed partial class ImageGenerationControl
{
    internal bool IsVideoReferenceWorkspace { get; init; }
    private IEnumerable<ImageGenerationModel> AvailableModels => IsVideoReferenceWorkspace
        ? ImageGenerationCatalog.VideoWorkspaceModels : ImageGenerationCatalog.Manifest.Models;

    public ContextMenu ModelMenu()
    {
        var menu = new ContextMenu();
        var installed = AvailableModels.Where(m => _installation.IsReady(_modelsRoot, m.Id)).ToArray();
        foreach (var model in installed)
        {
            var item = new MenuItem { Header = new TextBlock { Text = model.Name }, IsCheckable = true,
                IsChecked = model.Id == _modelId, IsEnabled = CanChangeModel };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "Generation.InstalledModel." + model.Id);
            item.Click += async (_, _) => await TryAction(() => SwitchModelAsync(model.Id)); menu.Items.Add(item);
        }
        if (installed.Length == 0) menu.Items.Add(new MenuItem { Header = L("NoInstalledModels"), IsEnabled = false });
        menu.Items.Add(new Separator());
        var more = new MenuItem { Header = L("OtherModels"), IsEnabled = CanChangeModel };
        more.Click += (_, _) => { EndWarmupOnExit(); _page = 0; Render(); }; menu.Items.Add(more); return menu;
    }
    public void ShowModelMenu(FrameworkElement target)
    { var menu = ModelMenu(); menu.PlacementTarget = target; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; }
    private async Task SwitchModelAsync(string id)
    {
        if (!CanChangeModel || id == _modelId || !_installation.IsReady(_modelsRoot, id)) return;
        // Installed profiles still require integrity and license checks before use.
        if (await PrepareAsync(false, id))
        {
            (_width, _height) = IdeogramSession.Supports(id)
                ? IdeogramSizes.Fit(_width, _height, Math.Max(_width, _height))
                : ImageGenerationDimensions.Fit(_width, _height, Math.Max(_width, _height), ImageGenerationCatalog.Get(id).MaximumSide);
            await WarmSelectedModelAsync(_preparationCards);
        }
        Render();
    }
}
