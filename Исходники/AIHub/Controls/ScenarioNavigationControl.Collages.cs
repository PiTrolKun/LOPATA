using AIHub.Controls.Collages;

namespace AIHub.Controls;

public sealed partial class ScenarioNavigationControl
{
    private CollageWorkspace? _collage;
    internal bool IsCollage => _collage is not null;
    internal Func<string?> CollageAuthor { get; set; } = () => null;

    private void LeaveCollage()
    {
        _collage?.Dispose();
        _collage = null;
    }
}
