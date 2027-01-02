using System.Diagnostics;

namespace WindowsMcpNet.Setup;

/// <summary>
/// Autostart tasks created before this class existed have priority 7, which starts the server below normal.
/// While another program uses all cores such a server hardly runs: measured on a 16-core machine, an
/// <c>Observe</c> of 30 ms took more than 3 s. Raising it at start also helps where the task is already there.
/// </summary>
internal static class ServerPriority
{
    /// <summary>Not for stdio: there the priority comes from the client, which may have been slowed down on purpose.
    /// <see cref="ProcessPriorityClass.Idle"/> is never our task's doing and stays as well.</summary>
    internal static bool MustRaise(string transport, ProcessPriorityClass current) =>
        transport == "http" && current == ProcessPriorityClass.BelowNormal;

    /// <summary>Best effort: a server that cannot be raised still works, only slower under load.</summary>
    internal static void EnsureNormal(string transport, ILogger logger)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            if (!MustRaise(transport, process.PriorityClass))
                return;

            process.PriorityClass = ProcessPriorityClass.Normal;
            logger.LogInformation("Process priority raised from below normal to normal");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Process priority could not be raised: {ExceptionType}: {Message}", ex.GetType().Name, ex.Message);
        }
    }
}
