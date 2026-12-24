using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal static class MusicCoverModels
{
    internal const string DefaultId = "z-image";
    internal static IEnumerable<ImageGenerationModel> Choices =>
        ImageGenerationCatalog.Manifest.Models.Where(m => m.Id is DefaultId or IdeogramSession.ModelId);

    internal static ImageGenerationModel Get(string id) =>
        Choices.SingleOrDefault(m => m.Id == id) ?? throw new InvalidDataException("Music.Cover.Invalid");

    internal static bool UsesArtifact(string modelId, string artifact) =>
        artifact == ManagedModelCatalog.CoreArtifactId
        || (IdeogramSession.Supports(modelId)
            ? IdeogramSession.UsesArtifact(artifact)
            : Get(modelId).Components.Contains(artifact) || artifact is HardwareRuntimeCatalog.SdCpuId or HardwareRuntimeCatalog.SdVulkanId);

    internal static bool UsesArtifact(BackgroundOperationState? state, string artifact)
    {
        if (state is not { Kind: MusicCoverWork.Kind, Phase: BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing
            or BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Countdown }) return false;
        // Jobs saved before model selection always used Z-Image.
        if (state.Input.ValueKind == JsonValueKind.Object)
        {
            if (!state.Input.TryGetProperty(nameof(MusicCoverInput.ImageModelId), out var id))
                return UsesArtifact(DefaultId, artifact);
            if (id.ValueKind == JsonValueKind.String && id.GetString() is { } modelId && Choices.Any(m => m.Id == modelId))
                return UsesArtifact(modelId, artifact);
        }
        return Choices.Any(m => UsesArtifact(m.Id, artifact));
    }
}
