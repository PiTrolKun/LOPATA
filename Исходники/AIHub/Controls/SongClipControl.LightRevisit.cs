using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private string LightMaterialKey() => LightProRevisit.MaterialKey(_project, LightRussian);

    private bool LightCanReturnToLaunch() => _lightObject == null && LightProRevisit.CanReturnToLaunch(_project);

    private async Task<bool> LightReuseMaterialsAsync(CancellationToken token)
    {
        var draft = Light;
        if (draft.SongHash.Length == 0 || string.IsNullOrWhiteSpace(draft.MaterialSummary) ||
            draft.MaterialKey != LightMaterialKey()) return false;
        var references = SongClipReferences.For(_project);
        if (draft.Materials.Cards.Any(c => c.ProposedParts != null) ||
            references.Any(r => SongClipDirectionReference.Active(r) == null)) return false;
        LightNotice(_l("LightPro.Verifying"));
        await LightVerifyInputsAsync(_project.Id, _project.Song, references, token);
        token.ThrowIfCancellationRequested();
        return ReferenceEquals(draft, _project.LightPro) && draft.MaterialKey == LightMaterialKey() &&
            SongClipReferences.Same(references, SongClipReferences.For(_project));
    }

    private async Task LightVerifyInputsAsync(string project, string song, SongClipReference[] references, CancellationToken token)
    {
        var hash = Light.SongHash;
        var steps = references.Select(item => Mat.Cards.Any(card => card.Category == "performer" &&
            card.AllFiles.Contains(item.File, StringComparer.OrdinalIgnoreCase)) ? 3 : 4).ToArray();
        static bool SourceError(Exception ex) => ex is IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or ArgumentException or NotSupportedException;
        try
        {
            if (hash.Length == 0 || hash != await MusicLyricsTimingMetadata.AudioPayloadHashAsync(_store.Resolve(project, song), token))
                throw new InvalidDataException("LightPro.Changed");
        }
        catch (Exception ex) when (SourceError(ex))
        {
            throw new InvalidDataException("LightPro.Changed", ex);
        }
        var message = _l("LightPro.MaterialChanged");
        await Task.Run(() =>
        {
            for (var index = 0; index < references.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = references[index];
                try
                {
                    if (SongClipDirectionReference.IsCurrent(item, _store.Resolve(project, item.File))) continue;
                }
                catch (Exception ex) when (SourceError(ex))
                {
                    throw new InvalidDataException(string.Format(message, index + 1, steps[index]), ex);
                }
                throw new InvalidDataException(string.Format(message, index + 1, steps[index]));
            }
        }, token);
    }
}
