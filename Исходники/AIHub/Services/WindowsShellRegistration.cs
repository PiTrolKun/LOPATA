namespace AIHub.Services;

internal static class WindowsShellRegistration
{
    internal static string[] Apply(string phase, params (string Group, Action Register)[] registrations)
    {
        var failed = new List<string>();
        foreach (var (group, register) in registrations)
        {
            try { register(); }
            catch (Exception error)
            {
                OwnedProcessRegistry.Log("shell_registration_failed", "WindowsIntegration",
                    detail: $"{phase}/{group}: {error.GetType().Name} (0x{error.HResult:X8})");
                failed.Add(group);
            }
        }
        return [.. failed];
    }
}
