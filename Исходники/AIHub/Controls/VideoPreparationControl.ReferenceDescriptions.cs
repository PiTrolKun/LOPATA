using AIHub.Services.VideoPreparation;

namespace AIHub.Controls;

public sealed partial class VideoPreparationControl
{
    private bool ResolveWorkshopReferenceDescriptions()
    {
        if (Session.Project.References is not { Bindings.Count: > 0 } library) return true;
        var images = library.Images.ToDictionary(image => image.Id);
        var descriptions = library.Bindings.Select(binding => new VideoReferenceDescription(
            binding.ImageId, images[binding.ImageId].Name, binding.Notes)).ToArray();
        var resolved = VideoReferenceDescriptionsWindow.Resolve(this, _localize, descriptions, maximumLength: 10000);
        if (resolved is null) return false;
        if (resolved != descriptions)
        {
            for (var index = 0; index < resolved.Length; index++)
                library.Bindings[index].Notes = resolved[index].Text;
            Session.Changed();
        }
        return true;
    }
}
