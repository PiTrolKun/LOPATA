#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using AIHub.Models;
using Lopata.Network;

namespace AIHub.Services.Reports;

// Only an explicitly marked official package supplies the deployment.
internal static class OfficialReports
{
    internal static ReportCenter? Open(Func<ComputerPassport?>? passport,Func<string>? language)
    {
        if (!ReportCenter.IsReportSession(Environment.GetCommandLineArgs().Skip(1))) return null;
        var assembly = typeof(OfficialReports).Assembly;
        if (Assembly.GetEntryAssembly() != assembly) return null;
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        if (metadata.SingleOrDefault(a => a.Key == "LopataPackageOrigin")?.Value != "official-v2") return null;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var id = metadata.SingleOrDefault(a => a.Key == "LopataOfficialReportsV2")?.Value;
        if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id,@"\A[a-zA-Z0-9_-]{20,200}\z") ||
            !Regex.IsMatch(version,@"\A\d{1,4}\.\d{1,4}\.\d{1,5}(-beta|-stable)?\z")) return null;
        // Never send real reports to the retired acceptance deployment.
        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id))) ==
            "2E4F976506C0EDDBA161470CDF9165C087C043BFE602479CC23F749DE8C70AF6") return null;
        var uri = new Uri($"https://script.google.com/macros/s/{id}/exec");
        var env = new ReportEnvironment(version,OperatingSystem.IsWindowsVersionAtLeast(10,0,22000) ? "Windows 11" : "Windows 10",
            language?.Invoke()?.StartsWith("en",StringComparison.OrdinalIgnoreCase) == true ? "en" : "ru",
            () => Hardware(passport?.Invoke()));
        var center = new ReportCenter(Path.Combine(AppDataPaths.BaseDirectory,"VoluntaryReports"),env,
            (body,token) => ExchangeAsync(uri,body,token),NetworkInterface.GetIsNetworkAvailable);
        ReportEvents.Attach(center);
        center.RunDeliveryLoop();
        return center;
    }
    private static ReportHardware? Hardware(ComputerPassport? pc)
    {
        if (pc == null) return null;
        // Don't guess which adapter was used on a multi-GPU computer.
        var gpu = pc.Gpus is [var only] ? only : null;
        static int? GiB(double? n) => n is >0 and <=65536 ? (int)Math.Round(n.Value) : null;
        var result = new ReportHardware(ReportProtocol.Chip(pc.CpuName),ReportProtocol.Chip(gpu?.Name),
            GiB(pc.RamTotalGb), GiB(gpu?.VramGb));
        return result == new ReportHardware(null,null,null,null) ? null : result;
    }

    private static async Task<string> ExchangeAsync(Uri target,string body,CancellationToken token)
    {
        using var client = new HttpClient(NetworkHttp.CreateHandler(new SocketsHttpHandler
        {
            AllowAutoRedirect=false, UseCookies=false, Credentials=null, ActivityHeadersPropagator=null
        })) { MaxResponseContentBufferSize=4096 };
        using var content = new StringContent(body,Encoding.UTF8,"application/json");
        using var first = await client.PostAsync(target,content,token).ConfigureAwait(false);
        if (first.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther)
        {
            if (first.Headers.Location is not { IsAbsoluteUri:true, Scheme:"https", Host:"script.googleusercontent.com",
                    IsDefaultPort:true, UserInfo:"", Fragment:"" } redirect) return "";
            using var response = await client.GetAsync(redirect,token).ConfigureAwait(false);
            return await ReadAsync(response,token).ConfigureAwait(false);
        }
        return await ReadAsync(first,token).ConfigureAwait(false);
    }
    private static Task<string> ReadAsync(HttpResponseMessage response,CancellationToken token)
        => response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentType?.MediaType == "application/json"
            ? response.Content.ReadAsStringAsync(token) : Task.FromResult("");
}
#endif
