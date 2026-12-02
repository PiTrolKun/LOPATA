using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.GameSounds;
using Lopata.Updates;
using NAudio.Utils;
using NAudio.Wave;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string EffectsKey = "soundEffects";
    private const string EffectsFolder = "sound-effects";

    internal static ThrowingGameEffectSettings ReadEffect(ThrowingGameProject project, ThrowingGameEffect effect)
    {
        if (project.Scene[EffectsKey] is not { } settings) return new();
        if (settings is not JsonObject items) throw new InvalidDataException("ThrowingGames.Effect.Invalid");
        if (items[effect.ToString()] is not { } stored) return new();
        var value = stored.Deserialize<ThrowingGameEffectSettings>(Json) ?? throw new InvalidDataException("ThrowingGames.Effect.Invalid");
        value.Validate();
        return value;
    }

    internal ThrowingGameEffectSettings SaveEffect(string projectId, ThrowingGameEffect effect,
        Func<ThrowingGameEffectSettings, ThrowingGameEffectSettings> update) =>
        ChangeEffect(projectId, effect, (_, before) => update(before));

    internal async Task<ThrowingGameEffectSettings> ImportEffectAsync(string projectId, ThrowingGameEffect effect,
        string source, CancellationToken token)
    {
        var pcm = await GameSoundAudio.ImportPcmAsync(source, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var hash = Convert.ToHexStringLower(SHA256.HashData(pcm));
        var name = new string(Path.GetFileName(source).Where(c => !char.IsControl(c)).Take(MaxTitleLength).ToArray()).Trim();
        var asset = new ThrowingGameEffectFile(hash, name.Length == 0 ? "Audio" : name);
        return ChangeEffect(projectId, effect, (folder, before) =>
        {
            token.ThrowIfCancellationRequested();
            var path = EffectPath(folder, effect, asset);
            Directory.CreateDirectory(folder);
            WriteAtomic(path, stream =>
            {
                using var writer = new WaveFileWriter(new IgnoreDisposeStream(stream), GameSoundSynthesizer.Format);
                writer.Write(pcm, 0, pcm.Length);
            }, overwrite: true);
            return before with { File = asset, UseFile = true };
        });
    }

    internal async Task<byte[]> PreviewEffectAsync(string projectId, ThrowingGameEffect effect, CancellationToken token)
    {
        var project = Load(projectId);
        var value = ReadEffect(project, effect);
        return await RenderEffectAsync(projectId, effect, value, token).ConfigureAwait(false);
    }

    internal async Task<Dictionary<ThrowingGameEffect, byte[]>> PrepareEffectsAsync(string projectId, bool side, CancellationToken token)
    {
        var clips = new Dictionary<ThrowingGameEffect, byte[]>();
        ThrowingGameProject? project = null;
        try { project = Load(projectId); }
        catch (Exception error) when (IsUnreadableProject(error))
        {
            Trace.TraceWarning("Throwing game sound effects load: {0}", error);
        }
        foreach (var effect in ThrowingGameEffects.Main(side).Concat(ThrowingGameEffects.Optional))
        {
            token.ThrowIfCancellationRequested();
            var value = new ThrowingGameEffectSettings();
            try
            {
                if (project is not null) value = ReadEffect(project, effect);
                if (value.Enabled) clips.Add(effect, await RenderEffectAsync(projectId, effect, value, token).ConfigureAwait(false));
            }
            catch (Exception error) when (IsUnreadableProject(error) || error is FormatException)
            {
                Trace.TraceWarning("Throwing game sound effect {0}: {1}", effect, error);
                clips[effect] = ThrowingGameEffects.Render(effect, value.Code, token);
            }
        }
        return clips;
    }

    private Task<byte[]> RenderEffectAsync(string projectId, ThrowingGameEffect effect, ThrowingGameEffectSettings value,
        CancellationToken token)
    {
        if (!value.UseFile) return Task.Run(() => ThrowingGameEffects.Render(effect, value.Code, token), token);
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId);
        return GameSoundAudio.ReadPcmAsync(EffectPath(EffectDirectory(manifest), effect, value.File!), token);
    }

    private ThrowingGameEffectSettings ChangeEffect(string projectId, ThrowingGameEffect effect,
        Func<string, ThrowingGameEffectSettings, ThrowingGameEffectSettings> change)
    {
        if (!Enum.IsDefined(effect)) throw new ArgumentOutOfRangeException(nameof(effect));
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId);
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + projectId);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("ThrowingGames.Effect.ProjectBusy");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try
        {
            var project = ReadProject(projectId, manifest);
            var before = ReadEffect(project, effect);
            var folder = EffectDirectory(manifest);
            var value = change(folder, before);
            value.Validate();
            if (value == before) return value;
            var updated = project with { Scene = (JsonObject)project.Scene.DeepClone() };
            if (updated.Scene[EffectsKey] is not JsonObject items)
            {
                items = new();
                updated.Scene[EffectsKey] = items;
            }
            items[effect.ToString()] = JsonSerializer.SerializeToNode(value, Json);
            try { SaveManifest(manifest, updated, overwrite: true); }
            catch
            {
                if (value.File is { } stage && stage.Hash != before.File?.Hash) RemoveEffectFile(folder, effect, stage);
                throw;
            }
            if (before.File is { } old && old.Hash != value.File?.Hash) RemoveEffectFile(folder, effect, old);
            return value;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static string EffectDirectory(string manifest)
    {
        var path = Path.Combine(Path.GetDirectoryName(manifest)!, EffectsFolder);
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static string EffectPath(string directory, ThrowingGameEffect effect, ThrowingGameEffectFile file)
    {
        if (!file.IsValid) throw new InvalidDataException("ThrowingGames.Effect.Invalid");
        var path = Path.Combine(directory, $"{effect}-{file.Hash}.wav");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static void RemoveEffectFile(string folder, ThrowingGameEffect effect, ThrowingGameEffectFile file)
    {
        try { File.Delete(EffectPath(folder, effect, file)); }
        catch (Exception error) when (IsUnreadableProject(error))
        {
            Trace.TraceWarning("Throwing game sound file cleanup: {0}", error);
        }
    }
}
