using RevitAgent.Core.RunStore;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Policy;

/// <summary>How far an AI may go when RevitAgent has no tool for a job. The owner chooses it on the dashboard (ADR-007).</summary>
public enum SafetyLevel
{
    /// <summary>The tools of RevitAgent only, on copies. Script tools (<see cref="ScriptDoors"/>) are refused; the AI stops and tells the user what is missing.</summary>
    Safe,

    /// <summary>The AI may find a way itself, also with Dynamo, macros and scripts. For a limited time.</summary>
    Auto,
}

/// <summary>
/// Gateway-side guard: enforced at the gateway, so it holds for every
/// MCP client, with or without client-side hooks. Mutable at runtime from the dashboard.
/// </summary>
public sealed class GatewayPolicy
{
    private readonly HashSet<string> _deniedTools = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _allowedInputProcesses = new();
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private DateTimeOffset? _autoUntil;
    private long _autoSince;
    private TimeSpan _autoFor;

    public GatewayPolicy(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>The longest time for level Auto at once, so that it never stays on unnoticed.</summary>
    public static readonly TimeSpan LongestAuto = TimeSpan.FromHours(12);

    /// <summary>
    /// Safe, unless the owner switched on level Auto and its time is not over. Held in memory only: after a restart, and in a
    /// gateway without the dashboard, it is Safe, and no file on the disk can change that.
    /// </summary>
    public SafetyLevel Level => AutoUntil is null ? SafetyLevel.Safe : SafetyLevel.Auto;

    /// <summary>When level Auto ends; null in level Safe.</summary>
    public DateTimeOffset? AutoUntil
    {
        get
        {
            lock (_gate)
            {
                // The system time can be set back, so the time that really went by counts too. Once over, it stays over.
                if (_autoUntil <= _clock.GetUtcNow() || _clock.GetElapsedTime(_autoSince) >= _autoFor)
                {
                    _autoUntil = null;
                }

                return _autoUntil;
            }
        }
    }

    /// <summary>The owner switches on level Auto (dashboard only; no tool may ever call this).</summary>
    public void AllowAuto(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || duration > LongestAuto)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, $"Level Auto needs an end, at most {LongestAuto.TotalHours:0} hours from now.");
        }

        lock (_gate)
        {
            _autoUntil = _clock.GetUtcNow() + duration;
            _autoSince = _clock.GetTimestamp();
            _autoFor = duration;
        }
    }

    public void BackToSafe()
    {
        lock (_gate)
        {
            _autoUntil = null;
        }
    }

    /// <summary>Highest permission a tool may have to run. Default: everything (the user's own tool).</summary>
    public ToolPermission MaxPermission { get; set; } = ToolPermission.Admin;

    /// <summary>The owner's switch "Edit copies only". What counts is <see cref="CopiesOnly"/>.</summary>
    public bool EnforceSandbox { get; set; } = true;

    /// <summary>When true, Write tools may only target documents/files inside the sandbox (runs folder). Always so in level Safe.</summary>
    public bool CopiesOnly => EnforceSandbox || Level == SafetyLevel.Safe;

    /// <summary>Extra folders (besides the runs folder) treated as sandbox, e.g. a team suites_dir.</summary>
    public List<string> ExtraSandboxRoots { get; } = new();

    /// <summary>The owner's folders of .rfa files and model files (.rvt) that family_search looks through first.</summary>
    public IReadOnlyList<string> FamilyPlaces { get; set; } = [];

    /// <summary>The owner lets the AI search Autodesk's online family library and load from it (family_load_online). Default: no.</summary>
    public bool AllowOnlineFamilies { get; set; }

    /// <summary>
    /// Process names (without .exe) besides Revit that ui_* input may reach, set by the owner. Default empty: input goes to
    /// Revit only. The gateway's own processes are never reachable, whatever this list holds (<see cref="InputTargetGuard"/>).
    /// </summary>
    public IReadOnlyList<string> AllowedInputProcesses
    {
        get
        {
            lock (_gate)
            {
                return _allowedInputProcesses.ToArray();
            }
        }
    }

    /// <summary>Replaces <see cref="AllowedInputProcesses"/> (dashboard settings; tests add their helper processes).</summary>
    public void SetAllowedInputProcesses(IEnumerable<string>? names)
    {
        var clean = (names ?? Array.Empty<string>()).Select(StripExe).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_gate)
        {
            _allowedInputProcesses.Clear();
            _allowedInputProcesses.AddRange(clean);
        }
    }

    /// <summary>True when <paramref name="processName"/> is on <see cref="AllowedInputProcesses"/> (".exe" and case ignored).</summary>
    public bool IsInputProcessAllowed(string? processName)
    {
        var name = StripExe(processName);
        lock (_gate)
        {
            return name.Length > 0 && _allowedInputProcesses.Contains(name, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Deny(string toolName)
    {
        lock (_gate)
        {
            _deniedTools.Add(toolName);
        }
    }

    public void Allow(string toolName)
    {
        lock (_gate)
        {
            _deniedTools.Remove(toolName);
        }
    }

    /// <summary>Throws PERMISSION_DENIED when the tool may not run under the current policy.</summary>
    public void EnsureAllowed(IGatewayTool tool)
    {
        lock (_gate)
        {
            if (_deniedTools.Contains(tool.Name))
            {
                throw GatewayException.Denied($"Tool '{tool.Name}' is disabled by the gateway policy (dashboard → Settings).");
            }
        }

        if (tool.Permission > MaxPermission)
        {
            throw GatewayException.Denied(
                $"Tool '{tool.Name}' needs permission '{tool.Permission}', but the gateway currently allows up to '{MaxPermission}'. Ask the user to raise it in the dashboard.");
        }
    }

    /// <summary>True when <paramref name="path"/> is inside the runs folder or an extra sandbox root.</summary>
    public bool IsInSandbox(string? path, AgentPaths paths)
    {
        // Not fully qualified: a cloud model ("BIM 360://...") would be read as a file below the working folder of the gateway.
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return false;
        }

        var roots = SandboxRoots(paths);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false; // UNC / device paths are never sandbox paths.
        }

        foreach (var root in roots)
        {
            var rootFull = Path.GetFullPath(root).TrimEnd('\\', '/');
            var r = rootFull + Path.DirectorySeparatorChar;
            if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase))
            {
                // Lexical containment is not enough: a junction / symlink inside the sandbox could point at an
                // original model (review 2026-11-20). Reject any existing reparse point from the root to the leaf.
                return !HasReparsePoint(rootFull, full);
            }
        }

        return false;
    }

    /// <summary>Every sandbox root (full paths): extra roots, the configured run-data root and the runs folder.</summary>
    public IReadOnlyList<string> SandboxRoots(AgentPaths paths)
    {
        lock (_gate)
        {
            var configuredRoot = RunStoreOptions.Load(paths).GetEffectiveRoot(paths);
            return ExtraSandboxRoots
                .Append(configuredRoot)
                .Append(paths.DefaultRunsDir)
                .Select(r => Path.GetFullPath(r).TrimEnd('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    private static string StripExe(string? name)
    {
        var n = (name ?? string.Empty).Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4].Trim() : n;
    }

    private static bool HasReparsePoint(string rootFull, string full)
    {
        try
        {
            for (var current = full; current is not null && current.Length >= rootFull.Length; current = Path.GetDirectoryName(current))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (Exception)
        {
            return true; // Fail closed when attributes cannot be read.
        }
    }

    /// <summary>Throws SANDBOX_VIOLATION when only copies may be edited and the path is outside.</summary>
    public void EnsureInSandbox(string? path, AgentPaths paths, string what)
    {
        if (CopiesOnly && !IsInSandbox(path, paths))
        {
            var configuredRoot = RunStoreOptions.Load(paths).GetEffectiveRoot(paths);
            throw new GatewayException(
                Contracts.Protocol.GatewayErrorCodes.SandboxViolation,
                $"{what} '{path}' is outside the gateway sandbox ({configuredRoot}). Copy the model into a run folder first (sandbox_copy_model) and use the copy.");
        }
    }
}
