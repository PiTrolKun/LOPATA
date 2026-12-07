using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace AIHub.Services;

internal static class NetworkWebViewTracking
{
    private static readonly ConcurrentDictionary<int, KeyValuePair<int, DateTime>[]> Groups = new();
    private static int _nextGroup;

    internal static async Task<CoreWebView2Environment> CreateAsync(string? browserExecutableFolder, string userDataFolder,
        CoreWebView2EnvironmentOptions? options = null)
    {
        var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder, userDataFolder, options);
        int group = Interlocked.Increment(ref _nextGroup);
        environment.ProcessInfosChanged += (_, _) => Capture(environment, group);
        environment.BrowserProcessExited += (_, _) => Groups.TryRemove(group, out _);
        Capture(environment, group);
        return environment;
    }

    private static void Capture(CoreWebView2Environment environment, int group)
    {
        try
        {
            var members = new List<KeyValuePair<int, DateTime>>();
            foreach (var member in environment.GetProcessInfos())
            {
                try
                {
                    using var process = Process.GetProcessById(member.ProcessId);
                    members.Add(new(process.Id, process.StartTime.ToUniversalTime()));
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or Win32Exception) { }
            }
            if (members.Count > 0) Groups[group] = members.ToArray();
            else Groups.TryRemove(group, out _);
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Groups.TryRemove(group, out _);
        }
    }

    internal static void AddProcesses(Dictionary<int, DateTime> destination)
    {
        foreach (var group in Groups.Values)
            foreach (var member in group)
                destination.TryAdd(member.Key, member.Value);
    }
}
