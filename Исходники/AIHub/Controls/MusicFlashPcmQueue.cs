using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace AIHub.Controls;

/// <summary>One continuous 48 kHz stereo stream, including buffers already sent to WaveOut.</summary>
internal sealed class MusicFlashPcmQueue : IWaveProvider
{
    private readonly Queue<byte[]> _chunks = new();
    private int _offset, _buffered;
    private long _received;
    private WaveStream? _file;
    private byte[]? _fade;
    private int _fadeOffset;
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    internal double BufferedSeconds { get { lock (_chunks) return _buffered / (double)WaveFormat.AverageBytesPerSecond; } }
    internal long Written { get { lock (_chunks) return _received; } }
    internal long NextByte { get { lock (_chunks) return _received - _buffered; } }

    internal bool Append(byte[] pcm, bool muted = false)
    {
        lock (_chunks) {
            if (_file is not null || pcm.Length == 0 || pcm.Length % WaveFormat.BlockAlign != 0 ||
                pcm.Length > 128 * 1024 * 1024 - _buffered) return false;
            _received += pcm.Length;
            if (muted) return true;
            _chunks.Enqueue(pcm);
            _buffered += pcm.Length;
            return true;
        }
    }

    // Take ownership only after the new source is readable. There may be several
    // buffers between the audible position and the next sample WaveOut will ask for.
    internal bool TrySwitch(WaveStream file, long start, long end)
    {
        var format = file.WaveFormat;
        if (format.Encoding != WaveFormatEncoding.Pcm || format.SampleRate != WaveFormat.SampleRate ||
            format.BitsPerSample != 16 || format.Channels != 2) return false;
        lock (_chunks) {
            var position = _received - _buffered - start;
            if (_file is not null || start < 0 || end > _received || position < 0 ||
                Math.Abs(file.Length - (end - start)) > WaveFormat.AverageBytesPerSecond / 5) return false;
            var remaining = Math.Min(file.Length, end - start) - position;
            var count = (int)Math.Min(WaveFormat.AverageBytesPerSecond / 50, remaining); // 20 ms
            if (count < 2 * WaveFormat.BlockAlign || count % WaveFormat.BlockAlign != 0) return false;
            file.Position = position;
            var next = new byte[count];
            file.ReadExactly(next, 0, count);
            var old = new byte[count];
            ReadChunks(old, 0, count);
            var source = MemoryMarshal.Cast<byte, short>(old);
            var target = MemoryMarshal.Cast<byte, short>(next.AsSpan());
            int last = count / WaveFormat.BlockAlign - 1;
            for (int i = 0; i < target.Length; i++) {
                int frame = i / 2;
                target[i] = (short)((source[i] * (last - frame) + target[i] * frame) / last);
            }
            // Discard only the replaced part of this take. Keep later takes for
            // the next device session if this song reaches its natural end.
            var discard = (int)(end - (_received - _buffered));
            while (discard > 0) {
                var chunk = _chunks.Peek();
                var skip = Math.Min(discard, chunk.Length - _offset);
                discard -= skip;
                _buffered -= skip;
                _offset += skip;
                if (_offset == chunk.Length) { _chunks.Dequeue(); _offset = 0; }
            }
            _fade = next;
            _fadeOffset = 0;
            _file = file;
            return true;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        lock (_chunks) {
            count -= count % WaveFormat.BlockAlign;
            if (_file is null) return ReadChunks(buffer, offset, count);
            var copied = 0;
            if (_fade is { } fade) {
                copied = Math.Min(count, fade.Length - _fadeOffset);
                Buffer.BlockCopy(fade, _fadeOffset, buffer, offset, copied);
                _fadeOffset += copied;
                if (_fadeOffset == fade.Length) _fade = null;
            }
            return copied == count ? copied : copied + _file.Read(buffer, offset + copied, count - copied);
        }
    }

    private int ReadChunks(byte[] buffer, int offset, int count)
    {
        var copied = 0;
        while (copied < count && _chunks.TryPeek(out var chunk)) {
            var size = Math.Min(count - copied, chunk.Length - _offset);
            Buffer.BlockCopy(chunk, _offset, buffer, offset + copied, size);
            copied += size;
            _offset += size;
            _buffered -= size;
            if (_offset == chunk.Length) { _chunks.Dequeue(); _offset = 0; }
        }
        return copied;
    }

    internal void CloseFile()
    {
        lock (_chunks) {
            _file?.Dispose();
            _file = null;
            _fade = null;
        }
    }

    internal void Clear()
    {
        lock (_chunks) {
            _chunks.Clear();
            _buffered = _offset = 0;
            CloseFile();
        }
    }
}
