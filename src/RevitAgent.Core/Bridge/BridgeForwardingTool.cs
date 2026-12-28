using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Composition;
using RevitAgent.Core.Install;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Bridge;

/// <summary>
/// Gateway tool generated from a <see cref="BridgeToolDefinition"/>: validates <c>pid</c>, runs the
/// optional Host-side Prepare hook (e.g. sandbox check for doc_open), checks that the target document of a
/// model-changing tool is a sandbox copy (<see cref="BridgeToolDefinition.SandboxDocument"/>) and forwards the remaining arguments
/// to the Bridge in that Revit. Not auto-discovered (it is registered per catalog entry by <see cref="BridgeModule"/>).
/// </summary>
internal sealed class BridgeForwardingTool : IGatewayTool
{
    private readonly BridgeToolDefinition _definition;
    private readonly BridgeClient _client;
    private readonly BridgeToolServices _services;
    private readonly IRevitReadiness? _readiness;
    private readonly Families.FamilyFiles? _families;

    /// <param name="families">Makes .rfa files of the families that model_create_elements asks for by model file and name.</param>
    public BridgeForwardingTool(
        BridgeToolDefinition definition, BridgeClient client, BridgeToolServices services, IRevitReadiness? readiness = null, Families.FamilyFiles? families = null)
    {
        _definition = definition;
        _client = client;
        _services = services;
        _readiness = readiness;
        _families = families;
        InputSchema = definition.Arguments(
            Schema.Object().Integer("pid", "Revit pid (revit_list_instances).", required: true, minimum: 1)).Build();
    }

    public string Name => _definition.Name;

    public string Description => _definition.Description;

    public ToolPermission Permission => _definition.Permission;

    public JsonElement InputSchema { get; }

    /// <summary>With the time that the Bridge may wait for Revit's own calculation before the tool begins.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(_definition.TimeoutSeconds + QuietRules.ExtraSeconds(Name));

    /// <summary>How often <see cref="BridgeToolDefinition.WatchDialogs"/> looks for rule-matched dialogs (tests shorten it).</summary>
    internal TimeSpan DialogWatchInterval { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary><see cref="BridgeClientOptions.DialogPatience"/></summary>
    internal TimeSpan DialogPatience { get; init; } = new BridgeClientOptions().DialogPatience;

    public async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var pid = call.RequireInt("pid");
        var args = BridgeToolCatalog.ForwardedArgs(call.Arguments);
        var stillAllowed = StillAllowed(pid, () => NeedsCopy(args), () => args[CheckVocabulary.OnCopy] is not null);
        if (_definition.Prepare is not null)
        {
            args = _definition.Prepare(call, args, _services);
        }

        var handled = new List<HandledDialog>();
        WindowInfo? inTheWay = null;
        var sent = false; // the call itself, not the question before it which document it is
        using var callCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watcher = _readiness is not null ? WatchDialogsAsync(pid, handled, GiveBack, watchCts.Token) : Task.CompletedTask;
        JsonElement result;
        try
        {
            result = await CallBridgeAsync(pid, args, () => { stillAllowed(); sent = true; }, callCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GatewayException or OperationCanceledException)
        {
            watchCts.Cancel();
            await watcher.ConfigureAwait(false);
            if (inTheWay is not null && !cancellationToken.IsCancellationRequested)
            {
                if (!sent || (ex is GatewayException back && DidNotStart(back)))
                {
                    // The window need not be what Revit waits for: the Bridge leaves one alone that does not lock Revit, and Revit can be calculating.
                    throw new GatewayException(
                        GatewayErrorCodes.ModalBlocked,
                        $"'{Name}' waited in Revit pid {pid} while the window '{inTheWay.Label}' was open, and was taken back: it did NOT run. Call it again. If the same happens, " +
                        "the window has to be closed first: by the user in Revit, or by you with revit_handle_dialog where that is allowed (revit_list_dialogs shows text and buttons).",
                        new { started = false, hwnd = inTheWay.HwndHex, dialog = inTheWay.Label, handled_dialogs = handled.ToArray() });
                }

                throw new GatewayException(
                    GatewayErrorCodes.ModalBlocked,
                    $"Revit pid {pid} shows the dialog '{inTheWay.Label}' and waits for an answer, so '{Name}' has not finished. It goes on by itself once somebody answers: " +
                    "the user in Revit, or you with revit_handle_dialog where that is allowed (revit_list_dialogs shows text and buttons). " +
                    (Name == BridgeToolNames.DocOpen
                        ? "Then call doc_open again with the same path: it returns the model that is open."
                        : $"Then look at what '{Name}' has done before you repeat it."),
                    new { started = true, hwnd = inTheWay.HwndHex, dialog = inTheWay.Label, handled_dialogs = handled.ToArray() });
            }

            if (handled.Count == 0 || ex is not GatewayException failure)
            {
                throw;
            }

            // The call failed after the gateway answered dialogs (e.g. a safe-dismissed Cancel aborted the open): say which.
            throw new GatewayException(failure.Code, failure.Message, new { error_details = failure.Details, handled_dialogs = handled.ToArray() }, failure);
        }
        finally
        {
            watchCts.Cancel();
            await watcher.ConfigureAwait(false);
        }

        if (_definition.After is not null)
        {
            result = _definition.After(pid, result);
        }

        NoteEvidence(call, pid, args, result);

        if (handled.Count > 0 && JsonNode.Parse(result.GetRawText()) is JsonObject obj)
        {
            obj["handled_dialogs"] = JsonSerializer.SerializeToNode(handled, GatewayJson.Options);
            result = JsonSerializer.SerializeToElement(obj);
        }

        var answer = ToolResult.Json(result);
        return _definition.Picture?.Invoke(result) is { } png ? answer.AddImage(png) : answer;

        void GiveBack(WindowInfo dialog)
        {
            inTheWay = dialog;
            callCts.Cancel();
        }
    }

    /// <summary>
    /// Sends the call. The Bridge gives it back when a dialog stands in its way; it has not run then. When that dialog goes away by itself
    /// (<see cref="IRevitReadiness.ClearsByItself"/>, a progress window), the call is sent again within the time of the tool.
    /// </summary>
    private async Task<JsonElement> CallBridgeAsync(int pid, JsonObject args, Action stillAllowed, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (NeedsCopy(args))
                {
                    _services.Actions?.EnsureGrant(CopyRule.What, pid); // nobody has asked yet when the tool has the permission Read
                    args = await PinSandboxDocumentAsync(pid, args, cancellationToken).ConfigureAwait(false);
                }
                else if (_definition.TellCopy?.Invoke(args) == true)
                {
                    args = await TellCopyAsync(pid, args, cancellationToken).ConfigureAwait(false);
                }

                if (_families is not null)
                {
                    await _families.ResolveAsync(pid, args, cancellationToken).ConfigureAwait(false);
                }

                var left = Timeout - clock.Elapsed;
                return await _client.CallAsync(pid, Name, JsonSerializer.SerializeToElement(args), left > TimeToRepeat ? left : TimeToRepeat, cancellationToken, stillAllowed).ConfigureAwait(false);
            }
            catch (GatewayException ex) when (_readiness is not null && WasGivenBackForADialog(ex))
            {
                if (!await Task.Run(() => _readiness.ClearsByItself(pid), CancellationToken.None).ConfigureAwait(false))
                {
                    throw;
                }

                if (Timeout - clock.Elapsed < TimeToRepeat)
                {
                    throw new GatewayException(
                        GatewayErrorCodes.Timeout,
                        $"Revit pid {pid} showed a progress window for {clock.Elapsed.TotalSeconds:0}s, so '{Name}' did NOT run. Look with revit_list_dialogs until the window is gone, then retry.",
                        new { started = false });
                }
            }
        }
    }

    /// <summary>
    /// The checks of the start of the call once more, for the moment it is sent: it may have waited for another call or a progress
    /// window, and the owner may have lowered the limits, ended level Auto or taken "Let AI act" back meanwhile.
    /// Whether the call ran is not known here: <see cref="BridgeClient"/> adds that.
    /// </summary>
    /// <param name="needsCopy">The call starts a transaction, whatever permission its tool has.</param>
    /// <param name="mayUseCopy">The Bridge was told that it may start one (<see cref="BridgeToolDefinition.TellCopy"/>).</param>
    private Action StillAllowed(int pid, Func<bool> needsCopy, Func<bool> mayUseCopy)
    {
        var policy = _services.Policy;
        var (level, copiesOnly) = (policy.Level, policy.CopiesOnly);
        return () =>
        {
            policy.EnsureAllowed(this);
            var told = mayUseCopy();
            if (Permission < ToolPermission.Interact && !told && !needsCopy())
            {
                return;
            }

            if (!told)
            {
                _services.Actions?.EnsureGrant(CopyRule.What, pid);
            }

            if (Permission == ToolPermission.Interact)
            {
                _services.Input?.EnsureSaveGuard(pid, Name);
            }

            if ((policy.CopiesOnly && !copiesOnly) || (policy.Level == SafetyLevel.Safe && level != SafetyLevel.Safe) || (told && !MayAct(pid)))
            {
                throw GatewayException.Denied($"The owner took rights back while '{Name}' waited for Revit pid {pid}. Look at gateway_get_info, then decide whether to call it again.");
            }
        };
    }

    /// <summary>A call is not sent again for less than this.</summary>
    private static readonly TimeSpan TimeToRepeat = TimeSpan.FromSeconds(8);

    private static bool WasGivenBackForADialog(GatewayException ex) =>
        ex.Code == GatewayErrorCodes.ModalBlocked && DidNotStart(ex);

    private static bool DidNotStart(GatewayException ex) =>
        ex.Details is not null && JsonSerializer.SerializeToElement(ex.Details) is { ValueKind: JsonValueKind.Object } details &&
        details.TryGetProperty("started", out var started) && started.ValueKind == JsonValueKind.False;

    private bool NeedsCopy(JsonObject args) => _definition.SandboxDocument || _definition.SandboxWhen?.Invoke(args) == true;

    private bool MayAct(int pid) => _services.Actions?.MayAct(pid) != false;

    /// <summary>What the calls that need a sandbox copy are called in an error, why they need one, and the way out.</summary>
    private (string What, string Why, string WayOut) CopyRule => Name switch
    {
        BridgeToolNames.ViewExportImage => (Name + " with ids or points", "makes a temporary view", Contracts.Bridge.Look.LookWords.WayOut),
        BridgeToolNames.DocExport => (Name + " to ifc", EditVocabulary.IfcNeeds, EditVocabulary.IfcWayOut),
        BridgeToolNames.FamilyRead => ("family_search with read_models, or kind family out of an .rvt file", "opens a file", string.Empty),
        _ => (Name, "changes the model", "Copy the model with sandbox_copy_model, open the copy with doc_open and pass it as document."),
    };

    /// <summary>
    /// Model-changing tools work on sandbox copies only, unless the owner allows originals (<see cref="GatewayPolicy.CopiesOnly"/>). A tool of
    /// permission Read that starts a transaction gets no original at all: who may only read expects none, not even one that is rolled back. The Bridge does not know the sandbox root, so the gateway asks it
    /// (doc_info) which document the <c>document</c> argument resolves to and checks that file: the document's path, or for a
    /// copy detached from central (no path until saved) the sandbox file doc_open opened it from (<c>opened_from</c>).
    /// <c>document</c> is then pinned to that full path, which the Bridge matches exactly, so the call cannot land on
    /// another document (e.g. the user's original, which has the same title as its copy).
    /// </summary>
    private async Task<JsonObject> PinSandboxDocumentAsync(int pid, JsonObject args, CancellationToken cancellationToken)
    {
        if (!_services.Policy.CopiesOnly && Permission >= ToolPermission.Interact)
        {
            return args;
        }

        var probe = new JsonObject();
        if (args["document"] is JsonNode key)
        {
            probe["document"] = key.DeepClone();
        }

        var info = await _client.CallAsync(pid, BridgeToolNames.DocInfo, JsonSerializer.SerializeToElement(probe), DocumentProbeBudget, cancellationToken).ConfigureAwait(false);
        var title = Text(info, "title") ?? "(untitled)";
        var file = Text(info, "path") ?? Text(info, "opened_from");
        var (what, why, wayOut) = CopyRule;
        var rule = $"{what} {why} and works on sandbox copies only";
        if (file is null)
        {
            throw new GatewayException(
                GatewayErrorCodes.SandboxViolation,
                $"{rule}. '{title}' has no file path (never saved, or not opened by doc_open), so it cannot be verified as a sandbox copy. {wayOut}",
                new { document = title });
        }

        if (!_services.Policy.IsInSandbox(file, _services.Paths))
        {
            throw new GatewayException(
                GatewayErrorCodes.SandboxViolation,
                $"{(Name == BridgeToolNames.CommandPost ? Name + " works on the active document, which must be a sandbox copy" : rule)}: '{file}' is outside the gateway sandbox. {wayOut}",
                new { document = title, path = file });
        }

        if (Name == BridgeToolNames.CommandPost)
        {
            _services.Models?.NoteCopy(pid);
            return args; // a posted command has no document of its own: it works on the active one, which was just checked
        }

        args["document"] = Path.GetFullPath(file);
        return args;
    }

    /// <summary>
    /// Adds <see cref="CheckVocabulary.OnCopy"/> when the Bridge may start a transaction: the document is a sandbox copy, in a Revit that the
    /// gateway launched or that the owner has released. Else the call goes on without, and <see cref="CheckVocabulary.NoPlanBecause"/> says which of both is missing.
    /// </summary>
    private async Task<JsonObject> TellCopyAsync(int pid, JsonObject args, CancellationToken cancellationToken)
    {
        args.Remove(CheckVocabulary.OnCopy); // the limits may have changed since the first try
        args.Remove(CheckVocabulary.NoPlanBecause);
        if (!MayAct(pid))
        {
            args[CheckVocabulary.NoPlanBecause] = CheckVocabulary.NoGrant;
            return args;
        }

        try
        {
            args = await PinSandboxDocumentAsync(pid, args, cancellationToken).ConfigureAwait(false);
        }
        catch (GatewayException ex) when (ex.Code == GatewayErrorCodes.SandboxViolation)
        {
            args[CheckVocabulary.NoPlanBecause] = CheckVocabulary.Original;
            return args;
        }

        args[CheckVocabulary.OnCopy] = true;
        return args;
    }

    /// <summary>
    /// After a successful call: doc_open of a model inside a run makes that run current for the session and the pid;
    /// files of view_export_image and doc_export are added to the evidence index when they landed in a run's evidence folder.
    /// </summary>
    private void NoteEvidence(ToolCall call, int pid, JsonObject args, JsonElement result)
    {
        var evidence = _services.Evidence;
        if (evidence is null)
        {
            return;
        }

        if (Name == BridgeToolNames.DocOpen && args["path"]?.GetValue<string>() is { Length: > 0 } model)
        {
            evidence.NoteModelOpened(call.SessionId, pid, model);
        }
        else if (Name == BridgeToolNames.ViewExportImage && args["save_path"]?.GetValue<string>() is { Length: > 0 } shot)
        {
            evidence.Record(shot, "screenshot", Name, call.SessionId, pid, call.CallId);
        }
        else if (Name == BridgeToolNames.DocExport && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var file in files.EnumerateArray().Select(f => Text(f, "path")).OfType<string>())
            {
                evidence.Record(file, "export", Name, call.SessionId, pid, call.CallId);
            }
        }
    }

    /// <summary>Budget of the doc_info call that resolves the target document of a <see cref="BridgeToolDefinition.SandboxDocument"/> tool.</summary>
    internal static readonly TimeSpan DocumentProbeBudget = TimeSpan.FromSeconds(30);

    private static string? Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()
            : null;

    /// <summary>
    /// While the Bridge call waits on Revit (e.g. a model opening), answers informational dialogs that match a rule — the
    /// same rules as the readiness gate — and, in a Revit this gateway launched, presses the safe-dismiss button (Close /
    /// Cancel / Later, <see cref="SafeDismissPolicy"/>) of a harmless dialog in the way. Forbidden dialogs are never touched.
    /// At most two presses per dialog window. A tool without <see cref="BridgeToolDefinition.WatchDialogs"/> only gets Revit's save
    /// reminder out of its way, which a call before it left open.
    /// What stays open for <see cref="DialogPatience"/> needs a person (always so in a Revit that the owner opened): the call is given back,
    /// or the AI would wait for minutes without knowing why.
    /// </summary>
    private async Task WatchDialogsAsync(int pid, List<HandledDialog> handled, Action<WindowInfo> giveBack, CancellationToken ct)
    {
        var attempts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stays = Stopwatch.StartNew();
        var last = IntPtr.Zero;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(DialogWatchInterval, ct).ConfigureAwait(false);
                if (!_definition.WatchDialogs)
                {
                    if (attempts.Values.Sum() < 2 && await Task.Run(() => _readiness!.DismissSaveReminder(pid, Name), ct).ConfigureAwait(false) is { } reminder)
                    {
                        attempts[reminder.Hwnd] = attempts.GetValueOrDefault(reminder.Hwnd) + 1;
                        handled.Add(reminder);
                    }

                    continue;
                }

                var skip = attempts.Where(a => a.Value >= 2).Select(a => a.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var h in await Task.Run(() => _readiness!.AnswerRuledDialogs(pid, skip), ct).ConfigureAwait(false))
                {
                    handled.RemoveAll(before => before.Hwnd == h.Hwnd && before.Method == HandledDialog.NotPressed);
                    handled.Add(h);
                    skip.Add(h.Hwnd); // a rule just answered it: not safe-dismissed in the same pass
                    if (h.Method != HandledDialog.NotPressed) // on a busy PC a dialog is there before its buttons are: that look is no try
                    {
                        attempts[h.Hwnd] = attempts.GetValueOrDefault(h.Hwnd) + 1;
                    }
                }

                foreach (var h in await Task.Run(() => _readiness!.SafeDismissDialogs(pid, Name, skip), ct).ConfigureAwait(false))
                {
                    attempts[h.Hwnd] = attempts.GetValueOrDefault(h.Hwnd) + 1;
                    handled.Add(h);
                }

                var open = (await Task.Run(() => _readiness!.Detect(pid), ct).ConfigureAwait(false))
                    .Blockers.FirstOrDefault(b => b.Kind is BlockerKinds.Dialog or BlockerKinds.ModalWindow)?.Window;
                if (open is null || open.Hwnd != last)
                {
                    last = open?.Hwnd ?? IntPtr.Zero;
                    stays.Restart();
                }
                else if (stays.Elapsed >= DialogPatience)
                {
                    if (!await Task.Run(() => _readiness!.ClearsByItself(pid), ct).ConfigureAwait(false))
                    {
                        giveBack(open);
                        return;
                    }

                    stays.Restart(); // a progress window
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best effort: a failed look never fails the Bridge call; try again on the next tick.
            }
        }
    }
}

/// <summary>Registers the Bridge client, the installer and one forwarding tool per <see cref="BridgeToolCatalog"/> entry.</summary>
public sealed class BridgeModule : IGatewayModule
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton<IRevitProcessProbe, SystemRevitProcessProbe>();
        services.TryAddSingleton(new BridgeClientOptions());
        services.TryAddSingleton<BridgeClient>();
        services.TryAddSingleton(sp => new ActiveModelGuard(sp.GetRequiredService<GatewayPolicy>(), sp.GetRequiredService<AgentPaths>(), sp.GetRequiredService<ActionGuard>(), sp.GetRequiredService<BridgeClient>()));
        services.TryAddSingleton<Sandbox.EvidenceService>();
        services.TryAddSingleton(sp => new BridgeToolServices(sp.GetRequiredService<GatewayPolicy>(), sp.GetRequiredService<AgentPaths>(), sp.GetRequiredService<Sandbox.EvidenceService>(),
            sp.GetRequiredService<InputTargetGuard>(), sp.GetRequiredService<ActionGuard>(), sp.GetRequiredService<ActiveModelGuard>()));
        services.TryAddSingleton(sp => BridgeInstallEnvironment.ForCurrentUser(sp.GetRequiredService<AgentPaths>(), sp.GetRequiredService<IRevitProcessProbe>()));
        services.TryAddSingleton<BridgeInstaller>();

        foreach (var definition in BridgeToolCatalog.All)
        {
            services.AddSingleton<IGatewayTool>(sp => new BridgeForwardingTool(
                definition,
                sp.GetRequiredService<BridgeClient>(),
                sp.GetRequiredService<BridgeToolServices>(),
                sp.GetService<IRevitReadiness>(),
                definition.Name == BridgeToolNames.ModelCreateElements ? sp.GetRequiredService<Families.FamilyFiles>() : null)
            {
                DialogPatience = sp.GetRequiredService<BridgeClientOptions>().DialogPatience,
            });
        }
    }
}
