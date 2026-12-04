using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using Lopata.Updates;
using Microsoft.NET.HostModel.AppHost;
using Microsoft.NET.HostModel.Bundle;
using Trace = System.Diagnostics.Trace;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameExportBundle
{
    internal static async Task CreateAsync(ThrowingGameProjects store, string projectId, ThrowingGameExportOptions options,
        string language, string attribution, bool overwrite, CancellationToken token)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new InvalidDataException("ThrowingGames.Export.UnsupportedArchitecture");
        var destination = options.Destination();
        SafeUpdatePath.RejectLinks(destination);
        using var work = ManagedTemporaryWorkspace.Create("ThrowingGameExport", EstimateBytes(store, projectId));
        var workspace = work.Path;
        var temporaryOutput = Path.Combine(options.Folder, ".lopata-game-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var data = Path.Combine(workspace, ThrowingGameExportManifest.DataFolder);
            await store.WriteExportSnapshotAsync(projectId, data, options, language, token).ConfigureAwait(false);
            var output = await Task.Run(() => Bundle(workspace, data, Path.GetFileName(destination), options, attribution, token), token)
                .ConfigureAwait(false);
            if (options.Certificate is { Length: > 0 } certificate)
                await SignAsync(output, certificate, token).ConfigureAwait(false);
            await using (var input = File.OpenRead(output))
            await using (var copy = new FileStream(temporaryOutput, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await input.CopyToAsync(copy, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(destination);
            File.Move(temporaryOutput, destination, overwrite);
        }
        finally
        {
            try { File.Delete(temporaryOutput); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Game export cleanup: {0}", error.GetType().Name);
            }
        }
    }

    private static long EstimateBytes(ThrowingGameProjects store, string projectId)
    {
        var application = Path.GetDirectoryName(typeof(ThrowingGameExportBundle).Assembly.Location)!;
        var runtimeFolders = new[] { application, Path.Combine(application, "runtimes", "win-x64", "native"),
            Path.GetDirectoryName(typeof(object).Assembly.Location)!, Path.GetDirectoryName(typeof(Window).Assembly.Location)! };
        var libraries = runtimeFolders.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists)
            .SelectMany(folder => new DirectoryInfo(folder).EnumerateFiles("*.dll")).Sum(file => file.Length);
        // Project snapshot, compressed project payload, executable and image transformation scratch.
        return checked(4L * store.EstimateExportSourceBytes(projectId) + libraries + 64L * 1024 * 1024);
    }

    private static string Bundle(string workspace, string data, string name, ThrowingGameExportOptions options,
        string attribution, CancellationToken token)
    {
        const string assemblyName = "AIHub";
        const string deps = "AIHub.deps.json";
        const string config = "AIHub.runtimeconfig.json";
        var application = Path.GetDirectoryName(typeof(ThrowingGameExportBundle).Assembly.Location)!;
        using var embedded = typeof(ThrowingGameExportBundle).Assembly.GetManifestResourceStream("AIHub.ThrowingGames.SingleFileHost")
            ?? throw new InvalidDataException("ThrowingGames.Export.RuntimeUnavailable");
        var template = Path.Combine(workspace, "singlefilehost.template");
        using (var file = File.Create(template)) embedded.CopyTo(file);
        var host = Path.Combine(workspace, name);
        HostWriter.CreateAppHost(template, host, assemblyName + ".dll", windowsGraphicalUserInterface: true);
        ThrowingGameExportResources.Write(host, options, name, attribution + " " + ApplicationBuildVersion.Value);

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var runtime = ReadObject(Path.Combine(application, config));
        if (runtime["runtimeOptions"] is not JsonObject runtimeOptions)
            throw new InvalidDataException("ThrowingGames.Export.RuntimeUnavailable");
        if (runtimeOptions["frameworks"] is not null)
        {
            var sources = new (string Name, string Directory)[]
            {
                ("Microsoft.NETCore.App", Path.GetDirectoryName(typeof(object).Assembly.Location)!),
                ("Microsoft.WindowsDesktop.App", Path.GetDirectoryName(typeof(Window).Assembly.Location)!)
            };
            var dependencies = ReadObject(Path.Combine(application, deps));
            var extra = new JsonArray();
            var target = dependencies["runtimeTarget"]!["name"]!.GetValue<string>();
            var appTarget = dependencies["targets"]![target]!.AsObject();
            foreach (var (framework, directory) in sources)
            {
                var frameworkDeps = ReadObject(Path.Combine(directory, framework + ".deps.json"));
                var frameworkTarget = frameworkDeps["runtimeTarget"]!["name"]!.GetValue<string>();
                foreach (var (key, value) in frameworkDeps["targets"]![frameworkTarget]!.AsObject())
                    appTarget[key] ??= value?.DeepClone();
                foreach (var (key, value) in frameworkDeps["libraries"]!.AsObject())
                    dependencies["libraries"]![key] ??= value?.DeepClone();
                extra.Add(new JsonObject { ["name"] = framework, ["version"] = Path.GetFileName(directory) });
                AddDlls(directory);
            }
            dependencies["targets"]![target + "/win-x64"] = appTarget.DeepClone();
            dependencies["targets"]!.AsObject().Remove(target);
            dependencies["runtimeTarget"]!["name"] = target + "/win-x64";
            runtimeOptions.Remove("frameworks");
            runtimeOptions["includedFrameworks"] = extra;
            files[deps] = Path.Combine(workspace, deps);
            files[config] = Path.Combine(workspace, config);
            File.WriteAllText(files[deps], dependencies.ToJsonString());
            File.WriteAllText(files[config], runtime.ToJsonString());
        }
        else
        {
            files[deps] = Path.Combine(application, deps);
            files[config] = Path.Combine(application, config);
        }
        AddDlls(application);
        var native = Path.Combine(application, "runtimes", "win-x64", "native");
        if (Directory.Exists(native))
        {
            foreach (var file in Directory.EnumerateFiles(native, "*.dll"))
                files["runtimes/win-x64/native/" + Path.GetFileName(file)] = file;
        }
        foreach (var locale in new[] { "ru", "en" })
            files[$"Localization/{locale}.json"] = Path.Combine(application, "Localization", locale + ".json");
        var notices = Path.Combine(application, "Licenses", "texts");
        foreach (var notice in new[] { "builtin.dotnet_LICENSE.TXT", "builtin.dotnet_THIRD-PARTY-NOTICES.TXT",
            "builtin.wpf-images_LICENSE", "ThrowingGame-MT19937-LICENSE.txt" })
        {
            var path = Path.Combine(notices, notice);
            if (File.Exists(path)) files["Licenses/" + notice] = path;
        }
        // The native .NET host extracts short paths. The managed player expands the scene's deeper tree.
        var archive = Path.Combine(workspace, ThrowingGameExportManifest.DataArchive);
        ZipFile.CreateFromDirectory(data, archive, CompressionLevel.NoCompression, includeBaseDirectory: false);
        files[ThrowingGameExportManifest.DataArchive] = archive;
        var outputDir = Path.Combine(workspace, "output");
        token.ThrowIfCancellationRequested();
        var bundler = new Bundler(name, outputDir, BundleOptions.BundleAllContent | BundleOptions.EnableCompression,
            OSPlatform.Windows, Architecture.X64, new Version(10, 0), diagnosticOutput: false, appAssemblyName: assemblyName, macosCodesign: false);
        var output = bundler.GenerateBundle([new FileSpec(host, name), .. files.Select(pair => new FileSpec(pair.Value, pair.Key))]);
        var metadata = FileVersionInfo.GetVersionInfo(output);
        if (metadata.ProductName != options.Title || metadata.OriginalFilename != name || metadata.FileVersion != options.FileVersion.ToString())
            throw new InvalidDataException("ThrowingGames.Export.MetadataFailed");
        return output;

        void AddDlls(string directory)
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.dll"))
                files[Path.GetFileName(path)] = path;
        }
    }

    private static JsonObject ReadObject(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    private static async Task SignAsync(string file, string thumbprint, CancellationToken token)
    {
        if (thumbprint.Length is not (40 or 64) || !thumbprint.All(Uri.IsHexDigit))
            throw new InvalidDataException("ThrowingGames.Export.SignFailed");
        const string command = """
            $ErrorActionPreference = 'Stop'
            $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
                Where-Object { $_.Thumbprint -eq $env:LOPATA_GAME_CERT -and $_.HasPrivateKey } | Select-Object -First 1
            if ($null -eq $cert) { exit 1 }
            $result = Set-AuthenticodeSignature -LiteralPath $env:LOPATA_GAME_OUTPUT -Certificate $cert -HashAlgorithm SHA256
            if ($result.Status -ne 'Valid' -or $result.SignerCertificate.Thumbprint -ne $cert.Thumbprint) { exit 2 }
            """;
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) })
            start.ArgumentList.Add(argument);
        start.Environment["LOPATA_GAME_CERT"] = thumbprint;
        start.Environment["LOPATA_GAME_OUTPUT"] = file;
        using var process = Process.Start(start) ?? throw new InvalidDataException("ThrowingGames.Export.SignFailed");
        try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        if (process.ExitCode != 0) throw new InvalidDataException("ThrowingGames.Export.SignFailed");
    }
}
