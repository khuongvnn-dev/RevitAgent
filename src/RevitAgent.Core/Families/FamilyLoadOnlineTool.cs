using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Core.Ui.Native;
using RevitAgent.Core.Ui.Tools;

namespace RevitAgent.Core.Families;

/// <summary>
/// family_load_online: one search, or one family, in Revit's own dialog "Load Autodesk Family". Each call opens the dialog
/// and closes it again, because an open one blocks Revit. Off until the owner allows it, because it uses their Autodesk sign-in; one
/// family per call, and only on request.
/// </summary>
public sealed class FamilyLoadOnlineTool : UiToolBase
{
    private const string CommandId = "ID_FAMILY_LOAD_CLOUD"; // what the journal calls the command
    private const int TypeGrid = 2374; // control ids of the dialog "Specify Types", the same in every language
    private const int FirstRowX = 22;
    private const int FirstRowY = 43;
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(300);

    private readonly FamilyFiles _files;
    private readonly BridgeClient _bridge;
    private readonly GatewayPolicy _policy;

    public FamilyLoadOnlineTool(UiAutomationService ui, FamilyFiles files, BridgeClient bridge, GatewayPolicy policy)
        : base(ui)
    {
        _files = files;
        _bridge = bridge;
        _policy = policy;
    }

    public override string Name => "family_load_online";

    public override string Description =>
        "Autodesk's online family library, if the owner allows it: without pick a numbered picture of what the search finds, with pick that family is loaded into the active sandbox copy. " +
        "Only after family_search found nothing. About 20 s; uses the mouse.";

    public override ToolPermission Permission => ToolPermission.Write;

    public override TimeSpan Timeout => TimeSpan.FromSeconds(420);

    protected override Schema BuildSchema() => Schema.Object()
        .Pid()
        .String("text", "Search words in the language of the library (usually that of Revit), e.g. sliding door.", required: true)
        .Integer("pick", "Number in the picture of the same text.", minimum: 1);

    private sealed record Page(TopLevelWindow Window, JournalTail Journal, double Scale);

    private sealed record Found(int Total, Bitmap Picture, IReadOnlyList<Rectangle> Tiles);

    public override async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var pid = call.RequireInt("pid");
        var text = call.RequireString("text").Trim();
        var pick = call.GetInt("pick");
        if (!_policy.AllowOnlineFamilies)
        {
            throw GatewayException.Denied(
                "The owner has not allowed Autodesk's online family library (dashboard > Settings > What the AI may do). Use family_search, or ask the owner to switch it on.",
                new { needs = "online_families" });
        }

        var model = await ActiveCopyAsync(pid, cancellationToken).ConfigureAwait(false);
        CheckDesktop();
        var before = await _files.ReadOpenAsync(pid, model, cancellationToken).ConfigureAwait(false);
        var journal = before.Journal is { Length: > 0 } path && File.Exists(path)
            ? new JournalTail(path)
            : throw GatewayException.NotReady("Revit writes no journal file, so nothing would say when the search has ended.");

        for (var attempt = 1; ; attempt++)
        {
            var page = await OpenAsync(pid, model, journal, cancellationToken).ConfigureAwait(false);
            try
            {
                var found = await SearchAsync(call, page, text, cancellationToken).ConfigureAwait(false);
                using var picture = found.Picture;
                if (pick is null)
                {
                    return Listing(call, pid, text, page, found);
                }

                if (pick > found.Tiles.Count)
                {
                    throw GatewayException.NotFound($"The search for '{text}' shows {found.Tiles.Count} results; pick {pick} is none of them. Call without pick to see them.");
                }

                var name = await ChooseAsync(call, page, found.Tiles[pick.Value - 1], cancellationToken).ConfigureAwait(false);
                if (before.Families.FirstOrDefault(f => Same(f.Name.Replace(' ', '_'), name.Replace(' ', '_'))) is { } there)
                {
                    return ToolResult.Json(new { loaded = false, already_in_model = true, family = there.Name, category = there.Category, types = there.Types });
                }

                if (await LoadAsync(call, page, cancellationToken).ConfigureAwait(false))
                {
                    return await CheckAsync(call, pid, model, page, before, name, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                Close(page.Window);
            }

            if (attempt == 2)
            {
                throw GatewayException.Dependency("Autodesk's library did not deliver the family, twice. Try once more later, or take another one.");
            }

            await WaitAsync(() => !NativeMethods.IsWindow(page.Window.Handle), TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The active model, which gets the family; it must be a copy. Its file is what later calls name, so that they cannot mean another model.</summary>
    private async Task<string?> ActiveCopyAsync(int pid, CancellationToken cancellationToken)
    {
        var info = await _bridge.CallAsync(pid, BridgeToolNames.DocInfo, null, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        var file = Text(info, "path") ?? Text(info, "opened_from");
        _policy.EnsureInSandbox(file, Ui.Paths, "The dialog loads into the active model, and");
        return file ?? Text(info, "title");
    }

    /// <summary>Opens the dialog and waits until its page is there. The first page of a Revit can stay empty; the second one then comes.</summary>
    private async Task<Page> OpenAsync(int pid, string? model, JournalTail journal, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (!Same(await ActiveCopyAsync(pid, cancellationToken).ConfigureAwait(false), model))
            {
                throw new GatewayException(GatewayErrorCodes.Conflict, $"Another model became active meanwhile. Nothing was loaded; activate '{model}' and try again.");
            }

            var known = TopLevelWindows.List(pid).Select(w => w.Hwnd).ToHashSet();
            TopLevelWindow? Opened() => TopLevelWindows.List(pid).FirstOrDefault(
                w => !known.Contains(w.Hwnd) && w.ClassName.StartsWith(Win32Windows.WpfClassPrefix, StringComparison.Ordinal) && w.Width > 600);
            journal.Skip();
            TopLevelWindow? window = null;
            var ready = false;
            try
            {
                await _bridge.CallAsync(pid, BridgeToolNames.CommandPost, JsonSerializer.SerializeToElement(new { command = "LoadAutodeskFamily" }), TimeSpan.FromSeconds(30), cancellationToken, () =>
                {
                    _policy.EnsureAllowed(this);
                    Ui.EnsureInputTarget(pid, Name);
                }).ConfigureAwait(false);
                BridgeToolCatalog.StartPostedCommand(pid);
                if (!await WaitAsync(() => (window = Opened()) is not null, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false))
                {
                    throw GatewayException.NotReady("Revit did not open its dialog 'Load Autodesk Family' within 30 s. Look with revit_list_dialogs.");
                }

                ready = await WaitAsync(() => JournalTail.Value(journal.Read(), "FCS.Startup.Time") is not null, TimeSpan.FromSeconds(45), cancellationToken).ConfigureAwait(false);
                if (ready)
                {
                    return new Page(window!, journal, NativeMethods.GetDpiForWindow(window!.Handle) / 96.0);
                }
            }
            finally
            {
                if (!ready)
                {
                    _ = CloseLateAsync(window, Opened, journal); // also after a cancel: an open dialog blocks Revit
                }
            }

            if (attempt == 2)
            {
                throw GatewayException.Dependency("Autodesk's library did not answer: no network, or nobody is signed in to Autodesk in this Revit. Tell the owner.");
            }

            await WaitAsync(() => !NativeMethods.IsWindow(window!.Handle), TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Closes the dialog; when it is not there yet, waits a minute for it, as long as the journal says that Revit has begun to open it.</summary>
    private static async Task CloseLateAsync(TopLevelWindow? window, Func<TopLevelWindow?> opened, JournalTail journal)
    {
        try
        {
            if (window is null)
            {
                await WaitAsync(() => journal.Read().Contains(CommandId, StringComparison.Ordinal) && (window = opened()) is not null, TimeSpan.FromSeconds(60), CancellationToken.None).ConfigureAwait(false);
            }

            if (window is not null)
            {
                Close(window);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The journal is gone, so this Revit is too.
        }
    }

    private async Task<Found> SearchAsync(ToolCall call, Page page, string text, CancellationToken cancellationToken)
    {
        // A page that was just opened searches the words of the last time by itself: only an answer to these words counts.
        string? count = null;
        bool Answered()
        {
            var log = page.Journal.Read();
            count = JournalTail.Value(log, "FCS.Search.Count");
            return count is not null && JournalTail.SameWords(text, JournalTail.Value(log, "FCS.Search.Query"));
        }

        // Someone at the keyboard can garble the words: type them once more before giving up.
        await TypeAsync(call, page, text, cancellationToken).ConfigureAwait(false);
        if (!await WaitAsync(Answered, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false))
        {
            await TypeAsync(call, page, text, cancellationToken).ConfigureAwait(false);
            if (!await WaitAsync(Answered, TimeSpan.FromSeconds(40), cancellationToken).ConfigureAwait(false))
            {
                throw GatewayException.Dependency($"Autodesk's library did not answer the search for '{text}'. Try again; nobody may use the keyboard meanwhile.");
            }
        }

        var total = int.TryParse(count, out var n) ? n : 0;
        var clock = Stopwatch.StartNew();
        Bitmap? last = null;
        while (true)
        {
            await Task.Delay(700, cancellationToken).ConfigureAwait(false);
            var now = WindowCapture.CaptureWindow(page.Window.Handle) ?? throw GatewayException.NotReady("The dialog 'Load Autodesk Family' cannot be read (closed or minimized).");
            var tiles = total > 0 ? OnlineFamilyPage.Tiles(now, page.Scale) : [];
            var settled = last is not null && OnlineFamilyPage.SameResults(last, now, page.Scale) && tiles.Count > 0 == total > 0;
            last?.Dispose();
            if (settled || clock.Elapsed > TimeSpan.FromSeconds(20))
            {
                return new Found(total, now, tiles);
            }

            last = now;
        }
    }

    private Task TypeAsync(ToolCall call, Page page, string text, CancellationToken cancellationToken) =>
        InputAsync(call, page, cancellationToken, op =>
        {
            Click(op, page, OnlineFamilyPage.SearchBox(page.Scale));
            op.Sleep(300);
            InputSender.SendStrokes(InputSender.ParseSendKeys("^a"), page.Window.ProcessId, op.Token, requireRoot: page.Window.Handle); // the box remembers the last search
            InputSender.TypeText(text, page.Window.ProcessId, op.Token, requireRoot: page.Window.Handle);
            op.Sleep(300);
            page.Journal.Skip();
            InputSender.TypeText("\n", page.Window.ProcessId, op.Token, requireRoot: page.Window.Handle);
        });

    private ToolResult Listing(ToolCall call, int pid, string text, Page page, Found found)
    {
        var png = Array.Empty<byte>();
        if (found.Tiles.Count > 0)
        {
            using var numbered = OnlineFamilyPage.Numbered(found.Picture, found.Tiles, page.Scale);
            png = WindowCapture.EncodePng(numbered);
        }

        var path = png.Length > 0 ? Ui.Evidence.DefaultPath(call.SessionId, pid, Name, text, ".png", Ui.Paths.CapturesDir) : null;
        if (path is not null)
        {
            UiPaths.WriteNew(path, png);
            Ui.Evidence.Record(path, "screenshot", Name, call.SessionId, pid, call.CallId);
        }

        var result = ToolResult.Json(new
        {
            text,
            found = found.Total,
            shown = found.Tiles.Count,
            path,
            next = found.Tiles.Count == 0 ? "Nothing found: other words, or fewer."
                : "Look at the picture. Call again with the same text and pick = the number of the family that fits; none fits: other words."
                    + (found.Total > found.Tiles.Count ? " Only the first results are shown: more words narrow the search." : string.Empty),
        });
        return png.Length > 0 ? result.AddImage(png) : result;
    }

    /// <summary>Marks a result and returns its name, which the journal tells and the picture may cut off.</summary>
    private async Task<string> ChooseAsync(ToolCall call, Page page, Rectangle tile, CancellationToken cancellationToken)
    {
        page.Journal.Skip();
        await InputAsync(call, page, cancellationToken, op => Click(op, page, new Point(tile.X + (tile.Width / 2), tile.Y + (tile.Height / 2)))).ConfigureAwait(false);
        string? clicked = null;
        await WaitAsync(() => (clicked = JournalTail.ClickedFamily(page.Journal.Read())) is not null, TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
        return clicked?.Split('/')[^1] ?? throw GatewayException.NotReady("The click did not reach a result of the page. Nothing was loaded; try again.");
    }

    /// <summary>Presses Load. False when the download failed.</summary>
    private async Task<bool> LoadAsync(ToolCall call, Page page, CancellationToken cancellationToken)
    {
        page.Journal.Skip();
        await InputAsync(call, page, cancellationToken, op => Click(op, page, OnlineFamilyPage.LoadButton(new Size(page.Window.Width, page.Window.Height), page.Scale))).ConfigureAwait(false);
        string? success = null;
        await WaitAsync(() => (success = JournalTail.Value(page.Journal.Read(), "FCS.Family.Download.Success")) is not null, TimeSpan.FromSeconds(90), cancellationToken).ConfigureAwait(false);
        return Same(success, "True");
    }

    /// <summary>Waits until Revit has taken the file in, chooses the first type when it asks for one, and reads the family back.</summary>
    private async Task<ToolResult> CheckAsync(ToolCall call, int pid, string? model, Page page, OpenModelFamilies before, string name, CancellationToken cancellationToken)
    {
        var asked = false;
        TimeSpan? gone = null;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
            var dialog = TopLevelWindows.List(pid).FirstOrDefault(w => w.IsDialogClass && w.Enabled);
            var grid = dialog is null ? null : Win32Windows.Children(dialog.Handle).FirstOrDefault(c => c.ControlId == TypeGrid);
            if (grid is not null && !asked)
            {
                asked = true;
                await ChooseFirstTypeAsync(call, dialog!, grid.Hwnd, cancellationToken).ConfigureAwait(false);
            }
            else if (dialog is null && !NativeMethods.IsWindow(page.Window.Handle))
            {
                // The list of types comes up to a second after the page has gone: only the journal knows that the command is over.
                gone ??= clock.Elapsed;
                if (JournalTail.CommandEnded(page.Journal.Read()) || clock.Elapsed - gone > TimeSpan.FromSeconds(10))
                {
                    break;
                }
            }
            else if (clock.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new GatewayException(
                    GatewayErrorCodes.ModalBlocked,
                    $"Revit has the file of '{name}' but shows " + (dialog is null ? "its dialog 'Load Autodesk Family'" : $"the dialog '{dialog.Title}'") + ". Look with revit_list_dialogs.");
            }
        }

        var after = await _files.ReadOpenAsync(pid, model, cancellationToken).ConfigureAwait(false);
        var loaded = after.Families.Where(f => !before.Families.Any(b => Same(b.Name, f.Name))).ToList();
        if (loaded.Count == 0)
        {
            throw new GatewayException(GatewayErrorCodes.Conflict, $"Revit downloaded '{name}' but the model has no new family. Look for it with family_search: it may have been there under this name.");
        }

        return ToolResult.Json(new
        {
            loaded = true,
            families = loaded.Select(f => new { name = f.Name, category = f.Category, types = f.Types }).ToList(),
            next = (asked ? "The family has a list of types; only its first one was loaded. " : string.Empty)
                + "Place it with model_create_elements kind family_instance; make other sizes with kind family_type.",
        });
    }

    /// <summary>The rows of the list are painted, not controls: a click on the first one, then OK.</summary>
    private Task ChooseFirstTypeAsync(ToolCall call, TopLevelWindow dialog, IntPtr grid, CancellationToken cancellationToken)
    {
        var scale = NativeMethods.GetDpiForWindow(dialog.Handle) / 96.0;
        return InputAsync(call, new Page(dialog, null!, scale), cancellationToken, op =>
        {
            if (!NativeMethods.GetWindowRect(grid, out var area))
            {
                return;
            }

            UiActions.ClickAt(op, dialog, area.Left - dialog.Left + (int)(FirstRowX * scale), area.Top - dialog.Top + (int)(FirstRowY * scale), "left", false);
            op.Sleep(300);
            var ok = op.Service.ResolveActionable(op, new WindowSpec { Pid = dialog.ProcessId, Hwnd = dialog.Hwnd }, null, "id=1 type=Button", needEnabled: true, TimeSpan.FromSeconds(5));
            UiActions.Click(op, ok, "left", false, false);
        });
    }

    private static void Click(UiOp op, Page page, Point at) => UiActions.ClickAt(op, Uncovered(op, page.Window, at), at.X, at.Y, "left", false);

    /// <summary>A window that always stays on top (a floating video) can cover the point: the dialog then moves to a corner of its screen where nothing does.</summary>
    private static TopLevelWindow Uncovered(UiOp op, TopLevelWindow dialog, Point at)
    {
        var window = TopLevelWindows.Describe(dialog.Handle) ?? dialog;
        UiSafety.EnsureActionAllowed(op, window);
        InputSender.EnsureForeground(window.Handle, window.ProcessId, "a mouse click", op.Token);
        bool Free() => NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(new NativeMethods.Point { X = window.Left + at.X, Y = window.Top + at.Y }), NativeMethods.GaRoot) == window.Handle;
        if (Free() || !NativeMethods.GetWorkArea(window.Handle, out var work))
        {
            return window;
        }

        int right = Math.Max(work.Left, work.Right - window.Width), bottom = Math.Max(work.Top, work.Bottom - window.Height);
        foreach (var (x, y) in new[] { (work.Left, work.Top), (right, work.Top), (work.Left, bottom), (right, bottom) })
        {
            NativeMethods.MoveTo(window.Handle, x, y);
            op.Sleep(300);
            window = TopLevelWindows.Describe(dialog.Handle) ?? window;
            if (Free())
            {
                break;
            }
        }

        return window; // still covered: the click says by what
    }

    private async Task InputAsync(ToolCall call, Page page, CancellationToken cancellationToken, Action<UiOp> work)
    {
        CheckTarget(page.Window);
        await Ui.RunAsync(
            call.SessionId,
            TimeSpan.FromSeconds(40),
            input: true,
            cancellationToken,
            op =>
            {
                work(op);
                return true;
            },
            op => op.WaitUntil = DateTime.UtcNow + TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }

    private static void Close(TopLevelWindow window)
    {
        if (NativeMethods.IsWindow(window.Handle))
        {
            Win32Windows.PostClose(window.Handle);
        }
    }

    private static async Task<bool> WaitAsync(Func<bool> done, TimeSpan time, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed > time)
            {
                return false;
            }

            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
