using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using AIHub.Controls.ThrowingGames;
using AIHub.Models;
using Lopata.Updates;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameExportPlayer
{
    private static string Data => Path.Combine(AppContext.BaseDirectory, ThrowingGameExportManifest.DataFolder);
    private static string Archive => Path.Combine(AppContext.BaseDirectory, ThrowingGameExportManifest.DataArchive);
    internal static bool IsPackaged => File.Exists(Archive);

    internal static int Run()
    {
        try
        {
            PrepareData();
            using var input = File.OpenRead(Path.Combine(Data, ThrowingGameExportManifest.FileName));
            var manifest = JsonSerializer.Deserialize<ThrowingGameExportManifest>(input, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (manifest is not { Schema: 1 } || !Guid.TryParseExact(manifest.ProjectId, "N", out _))
                throw new InvalidDataException();
            var language = manifest.Language == "ru" ? "ru" : "en";
            var culture = CultureInfo.GetCultureInfo(language);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            var labels = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Localization", language + ".json"))) ?? [];
            var storage = new ManagedWorkStorage(Data, () => new StorageCategorySettings());
            var store = new ThrowingGameProjects(storage)
            {
                ExportRankingDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LOPATA.Games", "Rankings")
            };
            using var scope = ManagedWorkStorage.Use(storage);
            var project = store.Load(manifest.ProjectId);
            var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var game = new ThrowingGamesProjectControl(Localize, () => { }, () => { }, project, store);
            var menu = new ThrowingGameStartWindow(Localize, store, project, async (window, muted, player) =>
            {
                using var callbackScope = ManagedWorkStorage.Use(storage);
                return await game.LaunchPackagedGameAsync(window, muted, player);
            });
            return application.Run(menu);

            string Localize(string key) => labels.GetValueOrDefault(key, key);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidOperationException)
        {
            Trace.TraceError("Lopatomet: {0}", error);
            MessageBox.Show("Не удалось открыть файлы игры. / The game files could not be opened.", "Лопатомёт / Lopatomet",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private static void PrepareData()
    {
        SafeUpdatePath.RejectLinks(Data);
        var marker = Path.Combine(Data, ThrowingGameExportManifest.FileName);
        if (File.Exists(marker)) return;
        var staging = Path.Combine(AppContext.BaseDirectory, "game-" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(Archive, staging);
            if (!File.Exists(Path.Combine(staging, ThrowingGameExportManifest.FileName))) throw new InvalidDataException();
            try { Directory.Move(staging, Data); }
            catch (IOException) when (File.Exists(marker)) { }
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }
}
