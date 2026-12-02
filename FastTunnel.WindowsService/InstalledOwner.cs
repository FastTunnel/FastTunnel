using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using static FastTunnel.Desktop.MeshServiceProtocol;

namespace FastTunnel.WindowsService;

internal static class InstalledOwner
{
    internal static async Task<SecurityIdentifier> ResolveAsync(RegistryKey registry, SecurityIdentifier system,
        CancellationToken token)
    {
        if (registry.GetValue(OwnerValue) is string { Length: > 0 } configured
            && new SecurityIdentifier(configured) is { } owner && owner != system)
            return owner;

        // A Store/managed install can run as SYSTEM. Only the local console user
        // discovered by Windows can claim that installation, never a pipe caller.
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var session = WTSGetActiveConsoleSessionId();
            if (session != uint.MaxValue && WTSQueryUserToken(session, out var userToken))
            {
                using (userToken)
                using (var identity = new WindowsIdentity(userToken.DangerousGetHandle()))
                {
                    if (identity.User is { } consoleUser && consoleUser != system)
                    {
                        registry.SetValue(OwnerValue, consoleUser.Value, RegistryValueKind.String);
                        return consoleUser;
                    }
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out SafeAccessTokenHandle token);
}
