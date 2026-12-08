using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using ModelContextProtocol.Server;
using ModelContextProtocol.Protocol;

namespace WindowsMcpNet.Tools;

[McpServerToolType]
public static class SystemTools
{
    [McpServerTool(Name = "PowerShell", Destructive = true, OpenWorld = true, ReadOnly = false)]
    [Description("Execute a PowerShell command (Windows PowerShell 5.1) on the remote machine. Progress output is suppressed; " +
                 "errors and warnings written to stderr come back as plain text after a [stderr] line. " +
                 "A non-zero exit code ends the result with [ExitCode=n]; a command stopped by the timeout starts it with [TIMEOUT after Ns].")]
    public static async Task<string> PowerShell(
        [Description("PowerShell command or script to execute")] string command,
        [Description("Timeout in seconds (default 30, max 600). When it expires the process tree is killed and the output so far is returned " +
                     "after [TIMEOUT after Ns]")] int timeout = 30,
        [Description("Maximum characters of output returned (default 30,000, min 1,000, max 1,000,000). Longer output keeps its beginning and its end " +
                     "with a line '[… n characters omitted …]' between them; stderr keeps up to half of the budget")] int max_output = DefaultMaxOutput,
        CancellationToken ct = default)
    {
        try
        {
            timeout = Math.Clamp(timeout, 1, MaxTimeoutSeconds);
            max_output = Math.Clamp(max_output, 1_000, ToolHelpers.MaxOutputChars);

            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(PowerShellOutput.PrepareCommand(command)));
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var proc = new System.Diagnostics.Process { StartInfo = psi };
            // Bounded buffers keep beginning and end, so a chatty command cannot exhaust memory and the end
            // of a long log survives. stderr gets the full limit: its CLIXML shrinks a lot once cleaned.
            var stdout = new HeadTailBuffer(max_output);
            var stderr = new HeadTailBuffer(ToolHelpers.MaxOutputChars);
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            // Linked so both the tool timeout and a client-side cancel tear the process down.
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                proc.Kill(entireProcessTree: true);
                if (ct.IsCancellationRequested)
                    throw;
                proc.WaitForExit(2000); // let the output handlers drain before the buffers are read
                var partial = FormatPowerShellOutput(stdout, stderr, max_output, exitCode: null);
                return $"[TIMEOUT after {timeout}s]" + (partial.Length > 0 ? "\n" + partial : "");
            }

            var output = FormatPowerShellOutput(stdout, stderr, max_output, proc.ExitCode);
            return output.Length > 0 ? output : "(no output)";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // client cancelled the request; the SDK reports it as cancelled, not as a tool error
        }
        catch (Exception ex)
        {
            return $"[ERROR] {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal const int DefaultMaxOutput = 30_000;
    internal const int MaxTimeoutSeconds = 600;

    /// <summary>stdout, then the cleaned stderr after a <c>[stderr]</c> line, then <c>[ExitCode=n]</c> when it is not 0 —
    /// together within <paramref name="maxChars"/> (see <see cref="PowerShellOutput.SplitBudget"/>).</summary>
    internal static string FormatPowerShellOutput(HeadTailBuffer stdout, HeadTailBuffer stderr, int maxChars, int? exitCode)
    {
        var cleanStderr = PowerShellOutput.CleanStderr(stderr.ToString());
        var (stdoutBudget, stderrBudget) = PowerShellOutput.SplitBudget(stdout.TotalChars, cleanStderr.Length, maxChars);

        var result = new StringBuilder(stdout.ToString(stdoutBudget).TrimEnd());
        if (cleanStderr.Length > 0)
        {
            if (result.Length > 0) result.Append('\n');
            result.Append("[stderr]\n").Append(ToolHelpers.KeepHeadAndTail(cleanStderr, stderrBudget));
        }
        if (exitCode is { } code and not 0)
        {
            if (result.Length > 0) result.Append('\n');
            result.Append(CultureInfo.InvariantCulture, $"[ExitCode={code}]");
        }
        return result.ToString();
    }

    [McpServerTool(Name = "Process", Destructive = true, OpenWorld = true, ReadOnly = false)]
    [Description("List running processes (mode=list) or kill a process by PID (mode=kill).")]
    public static CallToolResult ProcessTool(
        [Description("Operation: list processes or kill one by PID")] ProcessMode mode,
        [Description("Process ID to kill (required for mode=kill)")] int? pid = null,
        [Description("Filter by name substring (for mode=list)")] string? name = null,
        [Description("Sort order for mode=list")] ProcessSort sort_by = ProcessSort.Memory,
        [Description("Maximum number of processes to return (default 20)")] int limit = 20,
        [Description("Skip first N entries (for mode=list paging)")] int offset = 0,
        [Description("Force kill (SIGKILL / TerminateProcess) instead of graceful close")] bool force = false,
        [Description("Output format (json applies to mode=list). " +
                     "json shape: {items:[{pid:int, name:str, memory_bytes:long}], count, offset, limit, sort_by, name_filter, has_more, next_offset}")]
        OutputFormat format = OutputFormat.Markdown)
    {
        try
        {
            return mode switch
            {
                ProcessMode.List => ListProcesses(name, sort_by, limit, offset, format),
                ProcessMode.Kill => ToolHelpers.TextResult(KillProcess(pid, force)),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
            };
        }
        catch (Exception ex)
        {
            return ToolHelpers.ErrorResult(ex);
        }
    }

    [McpServerTool(Name = "Registry", Destructive = true, OpenWorld = true, ReadOnly = false)]
    [Description("Read, write, delete, or list Windows registry values. " +
                 "mode: get, set, delete, list. path: full key path like HKCU\\Software\\MyApp.")]
    public static CallToolResult RegistryTool(
        [Description("Operation")] RegistryMode mode,
        [Description("Registry key path, e.g. HKCU\\Software\\MyApp")] string path,
        [Description("Value name (required for get/set/delete)")] string? name = null,
        [Description("Value data to set (for mode=set)")] string? value = null,
        [Description("Value type for mode=set")] RegistryValueType type = RegistryValueType.String,
        [Description("Max subkeys/values per section (default 200, for mode=list)")] int limit = 0,
        [Description("Skip first N entries per section (for mode=list paging)")] int offset = 0,
        [Description("Output format (json applies to mode=get/list). json shapes: " +
                     "get={key, name, value, kind, exists:bool}; " +
                     "list={key, subkeys:[str], subkeys_total, subkeys_has_more, values:[{name, value, kind}], values_total, values_has_more, offset, limit, next_offset}")]
        OutputFormat format = OutputFormat.Markdown)
    {
        try
        {
            return mode switch
            {
                RegistryMode.Get    => RegistryGet(path, name, format),
                RegistryMode.Set    => ToolHelpers.TextResult(RegistrySet(path, name, value, type)),
                RegistryMode.Delete => ToolHelpers.TextResult(RegistryDelete(path, name)),
                RegistryMode.List   => RegistryList(path, ToolHelpers.ResolveLimit(limit), offset, format),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
            };
        }
        catch (Exception ex)
        {
            return ToolHelpers.ErrorResult(ex);
        }
    }

    // --- Process helpers ---

    private static CallToolResult ListProcesses(string? nameFilter, ProcessSort sortBy, int limit, int offset, OutputFormat format)
    {
        var processes = System.Diagnostics.Process.GetProcesses();
        try
        {
            var filtered = processes
                .Where(p =>
                {
                    try { return nameFilter is null || p.ProcessName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase); }
                    catch { return false; }
                });

            IOrderedEnumerable<System.Diagnostics.Process> sorted = sortBy switch
            {
                ProcessSort.Name => filtered.OrderBy(p => p.ProcessName),
                ProcessSort.Pid  => filtered.OrderBy(p => p.Id),
                ProcessSort.Cpu  => filtered.OrderByDescending(p => { try { return p.TotalProcessorTime.TotalSeconds; } catch { return 0; } }),
                _                => filtered.OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0L; } }), // memory
            };

            var (page, hasMore) = ToolHelpers.Paginate(sorted, offset, limit);

            if (format == OutputFormat.Json)
            {
                var items = page.Select(p =>
                {
                    long memBytes = -1;
                    try { memBytes = p.WorkingSet64; } catch { }
                    return new { pid = p.Id, name = p.ProcessName, memory_bytes = memBytes };
                }).ToList();

                return ToolHelpers.JsonResult(new
                {
                    items,
                    count = items.Count,
                    offset,
                    limit,
                    sort_by = sortBy,
                    name_filter = nameFilter,
                    has_more = hasMore,
                    next_offset = hasMore ? offset + items.Count : (int?)null,
                });
            }

            var sb = new StringBuilder();
            sb.AppendLine($"{"PID",-8} {"Name",-30} {"Memory (MB)",12}");
            sb.AppendLine(new string('-', 55));
            foreach (var p in page)
            {
                try
                {
                    long memMb = p.WorkingSet64 / (1024 * 1024);
                    sb.AppendLine($"{p.Id,-8} {p.ProcessName,-30} {memMb,12}");
                }
                catch
                {
                    sb.AppendLine($"{p.Id,-8} {p.ProcessName,-30} {"(access denied)",12}");
                }
            }
            sb.Append('\n').Append(ToolHelpers.FormatPaginationFooter(page.Count, offset, limit, hasMore, "process"));
            return ToolHelpers.TextResult(sb.ToString().TrimEnd());
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    private static string KillProcess(int? pid, bool force)
    {
        if (!pid.HasValue)
            throw new ArgumentException("'pid' is required for mode=kill.");
        if (ProcessGuard.IsProtected(pid.Value, null))
            throw new InvalidOperationException($"Refusing to kill protected system process (PID={pid.Value}).");

        var proc = System.Diagnostics.Process.GetProcessById(pid.Value);
        var procName = proc.ProcessName;
        if (ProcessGuard.IsProtected(pid.Value, procName))
            throw new InvalidOperationException($"Refusing to kill protected system process '{procName}' (PID={pid.Value}).");
        if (force)
        {
            proc.Kill(entireProcessTree: true);
        }
        else
        {
            proc.CloseMainWindow();
            if (!proc.WaitForExit(3000))
                proc.Kill();
        }
        return $"Killed process '{procName}' (PID={pid.Value})";
    }

    // --- Registry helpers ---

    private static (RegistryKey hive, string subKey) SplitRegistryPath(string key)
    {
        var sep = key.IndexOf('\\');
        string hiveName = sep < 0 ? key : key[..sep];
        string sub = sep < 0 ? "" : key[(sep + 1)..];

        RegistryKey hive = hiveName.ToUpperInvariant() switch
        {
            "HKCU" or "HKEY_CURRENT_USER"   => Registry.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE"  => Registry.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT"   => Registry.ClassesRoot,
            "HKU"  or "HKEY_USERS"          => Registry.Users,
            "HKCC" or "HKEY_CURRENT_CONFIG" => Registry.CurrentConfig,
            _ => throw new ArgumentException($"Unknown registry hive: '{hiveName}'")
        };
        return (hive, sub);
    }

    private static CallToolResult RegistryGet(string key, string? valueName, OutputFormat format)
    {
        var (hive, sub) = SplitRegistryPath(key);
        using var regKey = hive.OpenSubKey(sub)
            ?? throw new InvalidOperationException($"Registry key not found: {key}");

        var name = valueName ?? "";
        var val = regKey.GetValue(name);
        if (format == OutputFormat.Json)
        {
            string? kind = null;
            try { kind = val is null ? null : regKey.GetValueKind(name).ToString(); } catch { }
            return ToolHelpers.JsonResult(new
            {
                key,
                name = string.IsNullOrEmpty(name) ? "(default)" : name,
                value = val?.ToString(),
                kind,
                exists = val is not null,
            });
        }
        return ToolHelpers.TextResult(val is null ? "(null)" : val.ToString() ?? "(null)");
    }

    private static string RegistrySet(string key, string? valueName, string? data, RegistryValueType kind)
    {
        if (data is null)
            throw new ArgumentException("'value' is required for mode=set.");

        var (hive, sub) = SplitRegistryPath(key);
        using var regKey = hive.CreateSubKey(sub)
            ?? throw new InvalidOperationException($"Cannot create/open registry key: {key}");

        var vkind = kind switch
        {
            RegistryValueType.DWord        => RegistryValueKind.DWord,
            RegistryValueType.QWord        => RegistryValueKind.QWord,
            RegistryValueType.Binary       => RegistryValueKind.Binary,
            RegistryValueType.ExpandString => RegistryValueKind.ExpandString,
            _                              => RegistryValueKind.String,
        };

        object value = vkind switch
        {
            RegistryValueKind.DWord  => int.Parse(data, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord  => long.Parse(data, CultureInfo.InvariantCulture),
            RegistryValueKind.Binary => Convert.FromHexString(data),
            _ => data,
        };

        regKey.SetValue(valueName ?? "", value, vkind);
        return $"Set {key}\\{valueName ?? "(default)"} = {data} ({vkind})";
    }

    private static string RegistryDelete(string key, string? valueName)
    {
        var (hive, sub) = SplitRegistryPath(key);
        using var regKey = hive.OpenSubKey(sub, writable: true)
            ?? throw new InvalidOperationException($"Registry key not found: {key}");

        regKey.DeleteValue(valueName ?? "", throwOnMissingValue: false);
        return $"Deleted {key}\\{valueName ?? "(default)"}";
    }

    private static CallToolResult RegistryList(string key, int limit, int offset, OutputFormat format)
    {
        if (offset < 0) offset = 0;

        var (hive, sub) = SplitRegistryPath(key);
        using var regKey = hive.OpenSubKey(sub)
            ?? throw new InvalidOperationException($"Registry key not found: {key}");

        var allSubkeys = regKey.GetSubKeyNames();
        var allValueNames = regKey.GetValueNames();

        // Offset/limit applied independently to each section — registry "list" exposes two
        // sibling collections; pagination state is reported per section.
        var subkeys = allSubkeys.Skip(offset).Take(limit).ToArray();
        var valueNames = allValueNames.Skip(offset).Take(limit).ToArray();
        bool subkeysHasMore = allSubkeys.Length > offset + subkeys.Length;
        bool valuesHasMore = allValueNames.Length > offset + valueNames.Length;

        if (format == OutputFormat.Json)
        {
            var values = valueNames.Select(n =>
            {
                var v = regKey.GetValue(n);
                string? vkind = null;
                try { vkind = regKey.GetValueKind(n).ToString(); } catch { }
                return new
                {
                    name = string.IsNullOrEmpty(n) ? "(default)" : n,
                    value = v?.ToString(),
                    kind = vkind,
                };
            }).ToList();

            return ToolHelpers.JsonResult(new
            {
                key,
                subkeys,
                subkeys_total = allSubkeys.Length,
                subkeys_has_more = subkeysHasMore,
                values,
                values_total = allValueNames.Length,
                values_has_more = valuesHasMore,
                offset,
                limit,
                next_offset = (subkeysHasMore || valuesHasMore) ? offset + Math.Max(subkeys.Length, valueNames.Length) : (int?)null,
            });
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Key: {key}");
        sb.AppendLine();

        if (subkeys.Length > 0)
        {
            sb.AppendLine($"Subkeys ({offset + 1}-{offset + subkeys.Length} of {allSubkeys.Length}{(subkeysHasMore ? ", more available" : "")}):");
            foreach (var sk in subkeys)
                sb.AppendLine($"  [{sk}]");
            sb.AppendLine();
        }

        if (valueNames.Length > 0)
        {
            sb.AppendLine($"Values ({offset + 1}-{offset + valueNames.Length} of {allValueNames.Length}{(valuesHasMore ? ", more available" : "")}):");
            foreach (var vname in valueNames)
            {
                var val = regKey.GetValue(vname);
                var vkind = regKey.GetValueKind(vname);
                sb.AppendLine($"  {(vname.Length > 0 ? vname : "(default)")} ({vkind}) = {val}");
            }
        }
        else if (subkeys.Length == 0)
        {
            sb.AppendLine("(no values)");
        }

        if (subkeysHasMore || valuesHasMore)
            sb.AppendLine().Append($"Use offset={offset + Math.Max(subkeys.Length, valueNames.Length)} for more.");

        return ToolHelpers.TextResult(sb.ToString().TrimEnd());
    }
}
