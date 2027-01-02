using System.Diagnostics;
using System.IO;
using Lopata.Updates;
using SkiaSharp;

namespace AIHub.Services.Character3D;

public static class Character3DRenderer
{
    public const string CheckScene = """
        {"version":1,"width":244,"height":196,"transparent":true,"camera":{"position":[0,-4,1],"up":[0,0,1],"projection":"orthographic","orthoHeight":2.5,"target":[0,0,1]},"meshes":[{"name":"tile","positions":[-1,0,0,1,0,0,1,0,2,-1,0,2],"indices":[0,1,2,2,3,0],"materials":[{"color":"#ee3030"},{"color":"#1555ce"}],"materialIndices":[0,1]}]}
        """;

    public static async Task CheckAsync(string scratch, CancellationToken token)
    {
        var path = Path.Combine(scratch, "blender-check.png");
        await RenderAsync(CheckScene, path, token);
        using var stream = File.OpenRead(path);
        using var bitmap = SKBitmap.Decode(stream);
        if (bitmap == null || bitmap.Width != 244 || bitmap.Height != 196 ||
            bitmap.GetPixel(6, 6).Alpha != 0 ||
            bitmap.GetPixel(80, 60) is not { Blue: > 128, Red: < 160, Alpha: 255 } ||
            bitmap.GetPixel(164, 136) is not { Red: > 128, Blue: < 160, Alpha: 255 })
            throw new InvalidDataException("Character3D.BlenderOutput");
    }

    public static Task RenderAsync(string sceneJson, string destinationPng, CancellationToken token) =>
        RenderAsync(sceneJson, destinationPng, token, null);

    public static Task VerifyExistingAsync(string sceneJson, string destinationPng, CancellationToken token) =>
        Task.Run(() =>
        {
            BlenderOutput.VerifyExisting(destinationPng, BlenderFrame.Parse(sceneJson, token));
            token.ThrowIfCancellationRequested();
        }, token);

    public static async Task RenderAsync(string sceneJson, string destinationPng, CancellationToken token, IProgress<string>? progress)
    {
        using var audit = ComponentAudit.CaptureOperation();
        using var settings = ManagedWorkStorage.Current.PinSettings();
        var destination = Path.GetFullPath(destinationPng);
        SafeUpdatePath.RejectLinks(destination);
        if (!Path.GetExtension(destination).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Character3D.InvalidFrame", nameof(destinationPng));
        if (File.Exists(destination)) throw new IOException("Character3D.OutputExists");
        var frame = await Task.Run(() => BlenderFrame.Parse(sceneJson, token), token);
        token.ThrowIfCancellationRequested();
        await ComponentLicenseGate.EnsureAsync(BlenderRuntime.Id, token);
        try
        {
            await Task.Run(async () =>
            {
                var executable = await BlenderRuntime.EnsureAsync(BlenderRuntime.Archive, BlenderRuntime.Cache, progress, token);
                var scratch = ManagedWorkStorage.Current.ScratchRoot("Character3D");
                await RenderAtAsync(frame, destination, executable, scratch, progress, token);
            }, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ComponentAuditFailures.Report(ex);
            throw;
        }
    }

    internal static async Task RenderAtAsync(BlenderFrame frame, string destination, string executable, string scratch,
        IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = Guid.NewGuid().ToString("N");
        // Blender opens its Python adapter with a MAX_PATH-limited Windows API.
        // Keep the requested output path even when user-selected scratch is too deep.
        var folder = Path.GetFullPath(Path.Combine(scratch, id));
        if (folder.Length > 218)
            folder = Path.Combine(AppDataPaths.BaseDirectory, "Temp", "Character3D", id);
        SafeUpdatePath.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "scene.json"), frame.Bytes, token);
            progress?.Report("render");
            await BlenderJob.RunAsync(executable, folder, id, token);
            progress?.Report("verify");
            await BlenderOutput.PublishAsync(frame, folder, id, destination, started, watch.Elapsed, token);
        }
        finally
        {
            try
            {
                SafeUpdatePath.RejectLinks(folder);
                Directory.Delete(folder, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { OwnedProcessRegistry.Log("blender_cleanup_failed", BlenderRuntime.Id, detail: id + " " + ex.GetType().Name); }
        }
    }

    public static string DescribeError(Exception error, bool english) => error switch
    {
        OperationCanceledException => english ? "Render stopped." : "Рендер остановлен.",
        OutOfMemoryException => english ? "Blender ran out of memory. Try a smaller frame."
            : "Для Blender не хватило памяти. Попробуйте уменьшить размер кадра.",
        { Message: "Character3D.BlenderMissing" or "Character3D.BlenderDamaged" } =>
            english ? "The bundled Blender files are missing or damaged. Repair the installation."
            : "Файлы комплектного Blender отсутствуют или повреждены. Восстановите установку.",
        { Message: "Character3D.InvalidFrame" } => english ? "Check the camera, dimensions, materials and mesh."
            : "Проверьте камеру, размер кадра, материалы и сетку.",
        { Message: "Character3D.OutputExists" } => english ? "This file already exists. Save under a new name."
            : "Файл уже существует. Выберите другое имя.",
        { Message: "Character3D.BlenderOutput" } => english ? "The rendered PNG did not match the scene or could not be read."
            : "Готовый PNG не соответствует заданию или не читается.",
        IOException or UnauthorizedAccessException => english ? "Check free disk space and access to the output folder."
            : "Проверьте свободное место и доступ к папке сохранения.",
        _ => english ? "Blender could not finish this frame. The project is unchanged."
            : "Blender не завершил расчёт кадра. Проект сохранён без изменений."
    };
}
