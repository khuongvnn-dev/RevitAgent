using System.Threading.Channels;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Notify;

/// <summary>
/// Manages human escalation over Telegram:
/// - Sends the uniform question form (<see cref="HumanQuestionForm"/>) with its buttons (<see cref="HumanQuestionKeyboard"/>), and the
///   photo first when the text is too long for a caption. Page and confirm presses replace the buttons in the same message.
/// - Polls updates via long polling (ONE shared poller; callbacks are routed to the question whose random id they carry),
///   accepting callbacks ONLY from the configured chat ID (and, for a private chat, only from that user).
/// - Answers callback, removes buttons, sends confirmation.
/// - Tells an owner who types an answer, once, that only the buttons count; the question stays open.
/// - Falls back to safe option on timeout (or after repeated polling failures) and sends notification.
/// - One human_ask question at a time (queues others). Owner approvals (<see cref="HumanQuestion.BypassQueue"/>) do not
///   wait behind a pending human_ask: both can be open at once.
/// - Returns safe option immediately when Telegram is not configured or disabled.
/// - Audits every ask, answer, and timeout without exposing the token.
/// </summary>
public sealed class TelegramHumanEscalation : IHumanEscalation
{
    /// <summary>Consecutive getUpdates failures after which the open questions fall back to their safe option.</summary>
    private const int MaxConsecutivePollFailures = 5;

    private readonly TelegramConfigStore _configStore;
    private readonly TelegramClient _client;
    private readonly AuditLog _auditLog;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly TimeSpan _backoffUnit;
    private readonly OwnerLanguage? _language;

    // Shared poller state (guarded by _pollGate). Telegram allows one getUpdates consumer per bot, and an offset
    // confirms every earlier update, so two questions must never poll independently.
    private readonly object _pollGate = new();
    private readonly Dictionary<string, ActiveQuestion> _active = new(StringComparer.Ordinal);
    private CancellationTokenSource? _pollerCts;
    private Task? _poller;
    private long? _offset;

    public TelegramHumanEscalation(TelegramConfigStore configStore, TelegramClient client, AuditLog auditLog, TimeSpan? pollBackoffUnit = null, OwnerLanguage? language = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _backoffUnit = pollBackoffUnit ?? TimeSpan.FromSeconds(1);
        _language = language;
    }

    public bool IsAvailable => _configStore.Load() is { Enabled: true, IsConfigured: true };

    public TimeSpan? DefaultTimeout
    {
        get
        {
            var o = _configStore.Load();
            return TimeSpan.FromMinutes(o.AskTimeoutMinutes > 0 ? o.AskTimeoutMinutes : 30);
        }
    }

    public async Task<HumanAnswer> AskAsync(HumanQuestion q, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(q);

        var askedAt = DateTimeOffset.UtcNow;
        var options = _configStore.Load();

        // 1. If Telegram is not configured or disabled, return safe_option immediately
        if (!options.Enabled || !options.IsConfigured)
        {
            var answer = new HumanAnswer(
                Choice: q.SafeOption,
                AnsweredBy: "system",
                TimedOut: true,
                AskedAt: askedAt,
                AnsweredAt: DateTimeOffset.UtcNow,
                Reason: "Telegram channel is disabled or unconfigured");

            RecordAudit("human_ask", answer, q, 0);
            return answer;
        }

        // 2. Queue human_ask questions: only one at a time. An owner approval never waits behind one (a human_ask can
        //    stay open for hours and would otherwise starve the approval until it auto-denied).
        if (q.BypassQueue)
        {
            return await AskInternalAsync(options, q, askedAt, ct);
        }

        await _queue.WaitAsync(ct);
        try
        {
            return await AskInternalAsync(options, q, askedAt, ct);
        }
        finally
        {
            _queue.Release();
        }
    }

    private async Task<HumanAnswer> AskInternalAsync(
        TelegramOptions options,
        HumanQuestion q,
        DateTimeOffset askedAt,
        CancellationToken ct)
    {
        var questionId = Guid.NewGuid().ToString("N")[..8];
        var token = options.BotToken!;
        var chatId = options.ChatId;

        var form = new HumanQuestionForm(_language?.Culture);
        var keyboard = new HumanQuestionKeyboard(questionId, q, form);
        var timeout = q.Timeout ?? TimeSpan.FromMinutes(options.AskTimeoutMinutes > 0 ? options.AskTimeoutMinutes : 30);

        // Register before sending so no callback of this question can arrive unrouted (polling starts after the send).
        var active = new ActiveQuestion(chatId, token);
        RegisterQuestion(questionId, active);
        try
        {
            return await AskRegisteredAsync(q, askedAt, timeout, ct, questionId, token, chatId, form, keyboard, active);
        }
        finally
        {
            UnregisterQuestion(questionId);
        }
    }

    private async Task<HumanAnswer> AskRegisteredAsync(
        HumanQuestion q,
        DateTimeOffset askedAt,
        TimeSpan timeout,
        CancellationToken ct,
        string questionId,
        string token,
        long chatId,
        HumanQuestionForm form,
        HumanQuestionKeyboard keyboard,
        ActiveQuestion active)
    {
        int sentMessageId = 0;
        try
        {
            var message = form.Compose(q, DateTimeOffset.UtcNow + timeout);
            var hasPhoto = !string.IsNullOrEmpty(q.ScreenshotPath) && File.Exists(q.ScreenshotPath);
            var inCaption = hasPhoto && message.Length <= HumanQuestionForm.MaxCaptionChars;
            if (hasPhoto)
            {
                var bytes = await File.ReadAllBytesAsync(q.ScreenshotPath!, ct);
                var sendRes = await _client.SendPhotoAsync(
                    token,
                    chatId,
                    bytes,
                    Path.GetFileName(q.ScreenshotPath)!,
                    caption: inCaption ? message.Html : null,
                    replyMarkup: inCaption ? keyboard.Current() : null,
                    parseMode: "HTML",
                    ct: ct);
                sentMessageId = sendRes.Result?.MessageId ?? 0;
            }

            if (!inCaption)
            {
                var sendRes = await _client.SendMessageAsync(
                    token,
                    chatId,
                    message.Html,
                    replyMarkup: keyboard.Current(),
                    parseMode: "HTML",
                    ct: ct);
                sentMessageId = sendRes.Result?.MessageId ?? 0;
            }

            lock (_pollGate)
            {
                active.MessageId = sentMessageId;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var redacted = TelegramClient.Redact(ex.Message, token);
            _auditLog.Diagnostic($"Failed to send Telegram question '{questionId}': {redacted}", ex);

            var fallback = new HumanAnswer(
                Choice: q.SafeOption,
                AnsweredBy: "system",
                TimedOut: true,
                AskedAt: askedAt,
                AnsweredAt: DateTimeOffset.UtcNow,
                Reason: $"Telegram send failed: {redacted}");

            RecordAudit("human_ask", fallback, q, 0);
            return fallback;
        }

        EnsurePoller(token);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        string? failureReason = null;
        try
        {
            while (true)
            {
                TelegramCallbackQuery? cb;
                try
                {
                    cb = await active.Callbacks.Reader.ReadAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Timed out via timeoutCts
                    break;
                }
                catch (ChannelClosedException ex)
                {
                    failureReason = ex.InnerException?.Message ?? "Telegram polling failed";
                    break;
                }

                if (cb is null)
                {
                    try
                    {
                        await _client.SendMessageAsync(token, chatId, form.UseTheButtons, replyMarkup: null, parseMode: null, timeoutCts.Token);
                    }
                    catch { }

                    continue;
                }

                // The poller routed this callback by question id: q:{id}:{action}.
                var press = keyboard.Press((cb.Data ?? string.Empty).Split(':').Last());
                if (press.Chosen is not { } idx)
                {
                    // Another page, "is that right?", or nothing: always answer, or the pressed button keeps spinning.
                    try
                    {
                        await _client.AnswerCallbackQueryAsync(cb.Id, press.Notice, botToken: token, ct: timeoutCts.Token);
                    }
                    catch { }

                    if (press.Show is { } next && sentMessageId != 0)
                    {
                        try
                        {
                            await _client.EditMessageReplyMarkupAsync(token, chatId, sentMessageId, next, timeoutCts.Token);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // The old buttons stay and still work. Pressing the same page twice also lands here ("not modified").
                            _auditLog.Diagnostic($"Telegram refused new buttons for question '{questionId}': {TelegramClient.Redact(ex.Message, token)}");
                        }
                        catch (OperationCanceledException)
                        {
                            // Timed out or cancelled: the next read ends the question.
                        }
                    }
                }
                else
                {
                    var choice = q.Options[idx];
                    var answeredBy = cb.From?.Username ?? cb.From?.FirstName ?? cb.From?.Id.ToString() ?? "owner";

                    // 1. Answer callback query
                    try
                    {
                        await _client.AnswerCallbackQueryAsync(cb.Id, form.SelectedNotice(choice), botToken: token, ct: CancellationToken.None);
                    }
                    catch { }

                    // 2. Remove buttons
                    if (sentMessageId != 0)
                    {
                        try
                        {
                            await _client.EditMessageReplyMarkupAsync(token, chatId, sentMessageId, replyMarkup: null, CancellationToken.None);
                        }
                        catch { }
                    }

                    // 3. Send confirmation message
                    try
                    {
                        await _client.SendMessageAsync(token, chatId, form.Selected(choice), replyMarkup: null, parseMode: null, CancellationToken.None);
                    }
                    catch { }

                    var answer = new HumanAnswer(
                        Choice: choice,
                        AnsweredBy: answeredBy,
                        TimedOut: false,
                        AskedAt: askedAt,
                        AnsweredAt: DateTimeOffset.UtcNow);

                    RecordAudit("human_ask", answer, q, (long)(DateTimeOffset.UtcNow - askedAt).TotalMilliseconds);
                    return answer;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled externally: take the buttons away and tell the owner why, then propagate.
            if (sentMessageId != 0)
            {
                try
                {
                    await _client.EditMessageReplyMarkupAsync(token, chatId, sentMessageId, replyMarkup: null, CancellationToken.None);
                    await _client.SendMessageAsync(token, chatId, q.CancelNote?.Invoke() ?? form.Cancelled, replyMarkup: null, parseMode: null, CancellationToken.None);
                }
                catch { }
            }

            throw;
        }

        // Timeout reached (or polling kept failing) -> Fall back to safe_option
        // 1. Remove buttons
        if (sentMessageId != 0)
        {
            try
            {
                await _client.EditMessageReplyMarkupAsync(token, chatId, sentMessageId, replyMarkup: null, CancellationToken.None);
            }
            catch { }
        }

        // 2. Send timeout notification
        try
        {
            await _client.SendMessageAsync(token, chatId, form.NotAnswered(q.SafeOption, unreadable: failureReason is not null), replyMarkup: null, parseMode: null, CancellationToken.None);
        }
        catch { }

        var timeoutAnswer = new HumanAnswer(
            Choice: q.SafeOption,
            AnsweredBy: "system",
            TimedOut: true,
            AskedAt: askedAt,
            AnsweredAt: DateTimeOffset.UtcNow,
            Reason: failureReason is null ? HumanAnswerReasons.Timeout : "Telegram polling failed: " + failureReason);

        RecordAudit("human_ask", timeoutAnswer, q, (long)(DateTimeOffset.UtcNow - askedAt).TotalMilliseconds);
        return timeoutAnswer;
    }

    // ---- shared poller ------------------------------------------------------------------------------------------

    private sealed class ActiveQuestion
    {
        public ActiveQuestion(long chatId, string token)
        {
            ChatId = chatId;
            Token = token;
        }

        public long ChatId { get; }

        public string Token { get; }

        /// <summary>The message with the buttons; 0 until it was sent.</summary>
        public int MessageId { get; set; }

        /// <summary>The owner was told that a typed reply does not count.</summary>
        public bool Hinted { get; set; }

        /// <summary>The presses of its buttons; null: the owner typed a reply instead.</summary>
        public Channel<TelegramCallbackQuery?> Callbacks { get; } = Channel.CreateUnbounded<TelegramCallbackQuery?>();
    }

    private void RegisterQuestion(string questionId, ActiveQuestion question)
    {
        lock (_pollGate)
        {
            _active[questionId] = question;
        }
    }

    private void EnsurePoller(string token)
    {
        lock (_pollGate)
        {
            if (_poller is null && _active.Count > 0)
            {
                _pollerCts = new CancellationTokenSource();
                var pollerToken = _pollerCts.Token;
                _poller = Task.Run(() => PollLoopAsync(token, pollerToken));
            }
        }
    }

    private void UnregisterQuestion(string questionId)
    {
        lock (_pollGate)
        {
            _active.Remove(questionId);
            if (_active.Count == 0)
            {
                _pollerCts?.Cancel(); // the loop ends and clears _poller
            }
        }
    }

    private async Task PollLoopAsync(string token, CancellationToken pollerToken)
    {
        var failures = 0;
        try
        {
            while (!pollerToken.IsCancellationRequested)
            {
                IReadOnlyList<TelegramUpdate> updates;
                try
                {
                    updates = await _client.GetUpdatesAsync(token, _offset, timeoutSec: 1, pollerToken);
                    failures = 0;
                }
                catch (OperationCanceledException) when (pollerToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Transient (network error, HTTP timeout, Telegram error result): back off 1 s, 2 s, 4 s ... capped at 8 s.
                    failures++;
                    _auditLog.Diagnostic($"Telegram getUpdates failed ({failures}/{MaxConsecutivePollFailures}): {TelegramClient.Redact(ex.Message, token)}");
                    if (failures >= MaxConsecutivePollFailures)
                    {
                        FailAllQuestions(ex);
                        break;
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromTicks(_backoffUnit.Ticks * Math.Min(1 << (failures - 1), 8)), pollerToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    continue;
                }

                foreach (var update in updates)
                {
                    _offset = update.UpdateId + 1;
                    Dispatch(update);
                }
            }
        }
        finally
        {
            lock (_pollGate)
            {
                _pollerCts?.Dispose();
                _pollerCts = null;
                _poller = null;
                // A question may have registered while the loop was ending: start a fresh poller for it.
                if (_active.Count > 0)
                {
                    _pollerCts = new CancellationTokenSource();
                    var next = _pollerCts.Token;
                    var nextToken = _active.Values.First().Token;
                    _poller = Task.Run(() => PollLoopAsync(nextToken, next));
                }
            }
        }
    }

    private void FailAllQuestions(Exception ex)
    {
        List<ActiveQuestion> all;
        lock (_pollGate)
        {
            all = _active.Values.ToList();
        }

        foreach (var q in all)
        {
            q.Callbacks.Writer.TryComplete(new InvalidOperationException(TelegramClient.Redact(ex.Message, q.Token)));
        }
    }

    /// <summary>Authorizes one update and routes a callback to the question it belongs to.</summary>
    private void Dispatch(TelegramUpdate update)
    {
        if (update.CallbackQuery is { } cb)
        {
            var data = cb.Data ?? string.Empty;
            var parts = data.Split(':');
            if (parts.Length != 3 || parts[0] != "q")
            {
                return;
            }

            ActiveQuestion? target;
            lock (_pollGate)
            {
                _active.TryGetValue(parts[1], out target);
            }

            if (target is null)
            {
                return; // stale or foreign callback
            }

            // Security: ONLY accept callbacks from the configured chat. In a private chat (positive id) the sender must
            // also be that user. A group (negative id) cannot be narrowed further: any member of the group can answer.
            var chatId = target.ChatId;
            var fromChatId = cb.Message?.Chat?.Id ?? cb.From?.Id ?? 0;
            var authorized = fromChatId == chatId && (chatId < 0 || cb.From?.Id == chatId);
            if (!authorized)
            {
                var rejectedId = fromChatId == chatId ? cb.From?.Id ?? 0 : fromChatId;
                _auditLog.Diagnostic($"Unauthorized callback query rejected from chat {rejectedId} (expected {chatId})");
                _auditLog.Record(new AuditEntry(
                    At: DateTimeOffset.UtcNow,
                    CallId: Guid.NewGuid().ToString("N")[..12],
                    SessionId: "telegram",
                    Tool: "telegram_callback_rejected",
                    Permission: ToolPermission.Interact.ToString(),
                    Args: AuditLog.SummarizeArgs(GatewayJson.ToElement(new { rejected_chat_id = rejectedId, user = cb.From?.Username })),
                    Ok: false,
                    ErrorCode: "UNAUTHORIZED_CHAT",
                    DurationMs: 0,
                    Note: "Update chat_id/user != configured chat_id"
                ));
                return;
            }

            target.Callbacks.Writer.TryWrite(cb);
        }
        else if (update.Message is { } msg)
        {
            long expected;
            lock (_pollGate)
            {
                expected = _active.Values.FirstOrDefault()?.ChatId ?? 0;
            }

            if (expected != 0 && msg.Chat?.Id != expected)
            {
                _auditLog.Diagnostic($"Unauthorized message rejected from chat {msg.Chat?.Id} (expected {expected})");
                return;
            }

            FindTypedReply(msg)?.Callbacks.Writer.TryWrite(null);
        }
    }

    /// <summary>The open question that a typed message tries to answer, or null (also when the owner already got the hint).</summary>
    private ActiveQuestion? FindTypedReply(TelegramMessage msg)
    {
        if (string.IsNullOrWhiteSpace(msg.Text ?? msg.Caption))
        {
            return null; // a service message, a sticker
        }

        lock (_pollGate)
        {
            // Message ids grow within a chat: a smaller one waited in Telegram since before the question. In a group people also talk
            // to each other, so there only a reply to the question itself counts.
            var open = _active.Values.Where(q => !q.Hinted && q.MessageId != 0 && q.ChatId == msg.Chat?.Id &&
                (q.ChatId > 0 ? msg.MessageId > q.MessageId : msg.ReplyToMessage?.MessageId == q.MessageId)).ToList();
            open.ForEach(q => q.Hinted = true); // one hint for all of them
            return open.MaxBy(q => q.MessageId);
        }
    }

    private void RecordAudit(string tool, HumanAnswer answer, HumanQuestion q, long durationMs)
    {
        _auditLog.Record(new AuditEntry(
            At: answer.AnsweredAt,
            CallId: Guid.NewGuid().ToString("N")[..12],
            SessionId: "telegram",
            Tool: tool,
            Permission: ToolPermission.Interact.ToString(),
            Args: AuditLog.SummarizeArgs(GatewayJson.ToElement(new
            {
                title = q.Title,
                from = q.From,
                options = q.Options,
                safe_option = q.SafeOption,
                timed_out = answer.TimedOut,
                choice = answer.Choice,
                answered_by = answer.AnsweredBy,
                reason = answer.Reason
            })),
            Ok: true,
            ErrorCode: answer.TimedOut ? "TIMED_OUT" : null,
            DurationMs: durationMs,
            Note: answer.TimedOut ? $"Safe option '{answer.Choice}' selected" : $"User answered '{answer.Choice}'"
        ));
    }
}
