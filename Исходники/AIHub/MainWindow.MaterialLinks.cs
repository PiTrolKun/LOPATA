using System.Windows;
using AIHub.Controls.MaterialLinks;
using AIHub.Services.ExternalAgents;
using AIHub.Services.MaterialLinks;

namespace AIHub;

public partial class MainWindow
{
    private readonly Lazy<MaterialLinkQueue> _materialLinks = new(() => new MaterialLinkQueue(Services.ApplicationBackgroundOperations.ExitToken));
    private MaterialLinksWindow? _materialLinksWindow;

    private void OpenMaterialLinks()
    {
        if (_materialLinksWindow is null)
        {
            _materialLinksWindow = new MaterialLinksWindow(this, L, _materialLinks.Value, OpenInVideoEditorAsync);
            _materialLinksWindow.Closed += (_, _) => _materialLinksWindow = null;
            _materialLinksWindow.Show();
        }
        _materialLinksWindow.WindowState = WindowState.Normal;
        _materialLinksWindow.Activate();
    }

    private object HandleMaterialLinkAgent(AgentEnvironmentRequest request) => MaterialLinkAgent.Handle(_materialLinks.Value, request);

    private async Task OpenInVideoEditorAsync(string path)
    {
        OpenVideoEditorUtility();
        if (_videoEditor is not null) await _videoEditor.ImportGeneratedAsync(path);
    }
}
