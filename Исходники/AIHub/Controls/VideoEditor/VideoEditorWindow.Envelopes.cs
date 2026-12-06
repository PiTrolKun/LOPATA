using AIHub.Services.VideoEditor;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private VideoClipEnvelope[]? _pendingEnvelopePreview;
    private bool _refreshingEnvelopePreview;

    private void PreviewEnvelopes(VideoClipEnvelope[] values)
    {
        if (_closed) return;
        _pendingEnvelopePreview = values;
        if (!_refreshingEnvelopePreview) Safe(FlushEnvelopePreviewAsync);
    }

    private async Task FlushEnvelopePreviewAsync()
    {
        _refreshingEnvelopePreview = true;
        try
        {
            while (!_closed && _pendingEnvelopePreview is { } values)
            {
                _pendingEnvelopePreview = null;
                await _preview.SetEnvelopesAsync(values);
            }
        }
        finally { _refreshingEnvelopePreview = false; }
    }
}
