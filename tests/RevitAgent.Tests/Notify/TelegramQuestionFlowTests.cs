using System.IO;
using System.Net.Http;
using System.Text.Json;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Notify;
using Xunit;

namespace RevitAgent.Tests.Notify;

/// <summary>Paged questions, the confirm step and long texts through the real escalation, against a scripted Telegram.</summary>
public class TelegramQuestionFlowTests : IDisposable
{
    private const long ChatId = 777888999;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "RevitAgent_TgFlow_" + Guid.NewGuid().ToString("N"));
    private readonly AuditLog _audit;
    private readonly TelegramConfigStore _store;

    public TelegramQuestionFlowTests()
    {
        Directory.CreateDirectory(_tempDir);
        var paths = new AgentPaths(_tempDir);
        _audit = new AuditLog(paths);
        _store = new TelegramConfigStore(paths, _audit);
        _store.Save(new TelegramOptions { BotToken = "555123:FLOW_TOKEN", ChatId = ChatId, Enabled = true });
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    /// <summary>A message in the chat instead of a pressed button. The question is message 10: a smaller id is from before it.</summary>
    private sealed record Typed(string? Text, int MessageId = 11, int? ReplyTo = null, long Chat = ChatId);

    /// <summary>A Telegram that shows the buttons of message 10 to a scripted owner, who does one thing per poll: a button by its label, or <see cref="Typed"/>.</summary>
    private sealed class ScriptedOwner
    {
        private readonly Queue<object> _script;
        private readonly object _gate = new();
        private JsonElement _keyboard;
        private int _update;

        public ScriptedOwner(params object[] script)
        {
            _script = new Queue<object>(script);
            Handler = new FakeHttpMessageHandler(Respond);
        }

        /// <summary>The chat of the question; a group has a negative id.</summary>
        public long Chat { get; init; } = ChatId;

        /// <summary>The sendMessage call with this number (1 = the question) fails.</summary>
        public int FailingMessage { get; init; }

        public FakeHttpMessageHandler Handler { get; }

        /// <summary>Method name and body of every request except the polls.</summary>
        public List<(string Method, string Body)> Calls { get; } = new();

        private HttpResponseMessage Respond(HttpRequestMessage req)
        {
            lock (_gate)
            {
                var method = req.RequestUri!.ToString().Split('/').Last();
                if (method == "getUpdates")
                {
                    if (_keyboard.ValueKind == JsonValueKind.Array && _script.TryPeek(out var next) && next is Typed typed)
                    {
                        _script.Dequeue();
                        _update++;
                        var reply = typed.ReplyTo is { } to ? new { message_id = to } : null;
                        return FakeHttpMessageHandler.OkJson(new
                        {
                            ok = true,
                            result = new[] { new { update_id = _update, message = new { message_id = typed.MessageId, from = new { id = ChatId }, chat = new { id = typed.Chat }, text = typed.Text, reply_to_message = reply } } },
                        });
                    }

                    // Like a person: the next button is pressed only once it is on the screen.
                    var data = _keyboard.ValueKind == JsonValueKind.Array && _script.TryPeek(out var label)
                        ? _keyboard.EnumerateArray().SelectMany(r => r.EnumerateArray())
                            .Where(b => b.GetProperty("text").GetString() == (string)label).Select(b => b.GetProperty("callback_data").GetString()).SingleOrDefault()
                        : null;
                    if (data is null)
                    {
                        return FakeHttpMessageHandler.OkJson(new { ok = true, result = Array.Empty<object>() });
                    }

                    _script.Dequeue();
                    _update++;
                    return FakeHttpMessageHandler.OkJson(new
                    {
                        ok = true,
                        result = new[]
                        {
                            new
                            {
                                update_id = _update,
                                callback_query = new
                                {
                                    id = "cb" + _update, data,
                                    from = new { id = ChatId, username = "owner" },
                                    message = new { message_id = 10, chat = new { id = Chat } },
                                },
                            },
                        },
                    });
                }

                var body = req.Content!.ReadAsStringAsync().Result;
                Calls.Add((method, body));
                if (method == "sendMessage" && Calls.Count(c => c.Method == method) == FailingMessage)
                {
                    return FakeHttpMessageHandler.Error(System.Net.HttpStatusCode.TooManyRequests, "Too Many Requests");
                }

                if (method == "answerCallbackQuery")
                {
                    return FakeHttpMessageHandler.OkJson(new { ok = true, result = true });
                }

                if (method != "sendPhoto" && JsonDocument.Parse(body).RootElement.TryGetProperty("reply_markup", out var markup))
                {
                    _keyboard = markup.GetProperty("inline_keyboard").Clone();
                }

                return FakeHttpMessageHandler.OkJson(new { ok = true, result = new { message_id = method == "sendPhoto" ? 9 : 10 } });
            }
        }
    }

    private static string Text(string body) => JsonDocument.Parse(body).RootElement.GetProperty("text").GetString()!;

    [Fact]
    public async Task HundredOptions_TurnThePage_Confirm_AndTheConfirmedChoiceIsTheAnswer()
    {
        var options = Enumerable.Range(1, 100).Select(i => $"Sheet {i}").ToArray();
        var owner = new ScriptedOwner("Sau ›", "2/9", "Sheet 14", "‹ Quay lại", "Sheet 15", "✔ Đúng, chọn: Sheet 15");
        using var client = new TelegramClient(owner.Handler);
        var escalation = new TelegramHumanEscalation(_store, client, _audit, TimeSpan.FromMilliseconds(1), new OwnerLanguage { Culture = "vi-VN" });

        var answer = await escalation.AskAsync(
            new HumanQuestion("Which sheet?", "Pick one", null, options, "Sheet 1", TimeSpan.FromSeconds(20)) { From = "Tower" });

        Assert.Equal("Sheet 15", answer.Choice);
        Assert.False(answer.TimedOut);
        Assert.Equal("owner", answer.AnsweredBy);

        // One question message; every page change and confirmation edits it. Then the buttons go and the choice is repeated.
        Assert.Equal(new[] { "sendMessage", "sendMessage" }, owner.Calls.Where(c => c.Method.StartsWith("send", StringComparison.Ordinal)).Select(c => c.Method));
        Assert.StartsWith("❓ <b>Which sheet?</b>\nTừ: Tower\nPick one\nHạn: ", Text(owner.Calls[0].Body));
        Assert.Equal("Đã chọn: Sheet 15", Text(owner.Calls[^1].Body));
        Assert.Equal(6, owner.Calls.Count(c => c.Method == "answerCallbackQuery")); // no press is left spinning, the page number included
        Assert.Equal(5, owner.Calls.Count(c => c.Method == "editMessageReplyMarkup"));
        Assert.Contains(owner.Calls, c => c.Method == "answerCallbackQuery" && c.Body.Contains("Bạn chọn Sheet 14, đúng không?"));
    }

    [Fact]
    public async Task ChosenButNotConfirmed_IsATimeout_WithTheSafeOption()
    {
        var owner = new ScriptedOwner("Delete");
        using var client = new TelegramClient(owner.Handler);
        var escalation = new TelegramHumanEscalation(_store, client, _audit);

        var answer = await escalation.AskAsync(
            new HumanQuestion("Delete?", "All views", null, ["Delete", "Keep"], "Keep", TimeSpan.FromMilliseconds(800)) { Confirm = true });

        Assert.Equal("Keep", answer.Choice);
        Assert.True(answer.TimedOut);
        Assert.Equal(HumanAnswerReasons.Timeout, answer.Reason);
        Assert.Contains(owner.Calls, c => c.Method == "editMessageReplyMarkup" && c.Body.Contains("Yes, choose: Delete"));
    }

    [Fact]
    public async Task Withdrawn_TakesTheButtonsAway_TellsTheOwner_AndFreesTheNextQuestion()
    {
        var owner = new ScriptedOwner();
        using var client = new TelegramClient(owner.Handler);
        var escalation = new TelegramHumanEscalation(_store, client, _audit, language: new OwnerLanguage { Culture = "vi-VN" });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            escalation.AskAsync(new HumanQuestion("First", "text", null, ["Yes", "No"], "No", TimeSpan.FromMinutes(30)), cts.Token));

        Assert.Equal(new[] { "sendMessage", "editMessageReplyMarkup", "sendMessage" }, owner.Calls.Select(c => c.Method));
        Assert.Contains("\"inline_keyboard\":[]", owner.Calls[1].Body);
        Assert.Equal("Câu hỏi đã được hủy.", Text(owner.Calls[2].Body));

        var second = await escalation.AskAsync(new HumanQuestion("Second", "text", null, ["Yes", "No"], "No", TimeSpan.FromMilliseconds(300)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HumanAnswerReasons.Timeout, second.Reason); // it was asked, not stuck behind the first
    }

    private static string[] Sent(ScriptedOwner owner) => owner.Calls.Where(c => c.Method == "sendMessage").Select(c => Text(c.Body)).ToArray();

    private async Task<HumanAnswer> AskYesNo(ScriptedOwner owner, string culture = "en-US")
    {
        using var client = new TelegramClient(owner.Handler);
        var escalation = new TelegramHumanEscalation(_store, client, _audit, language: new OwnerLanguage { Culture = culture });
        return await escalation.AskAsync(new HumanQuestion("Go on?", "text", null, ["Yes", "No"], "No", TimeSpan.FromSeconds(20)));
    }

    /// <summary>A typed answer was dropped without a word: the owner believed to have answered, and the safe option was taken.</summary>
    [Theory]
    [InlineData("en-US", "Please use the buttons under the question: a typed reply does not count.", "Selected: Yes")]
    [InlineData("vi-VN", "Hãy bấm nút dưới câu hỏi: trả lời bằng chữ không được tính.", "Đã chọn: Yes")]
    public async Task TypedReply_GetsOneHint_AndTheQuestionStaysOpen(string culture, string hint, string selected)
    {
        var owner = new ScriptedOwner(new Typed("yes"), new Typed("yes, please", MessageId: 13), "Yes");

        var answer = await AskYesNo(owner, culture);

        Assert.Equal("Yes", answer.Choice);
        Assert.Equal("owner", answer.AnsweredBy);
        Assert.Equal(new[] { hint, selected }, Sent(owner)[1..]);
        Assert.Equal(new[] { "sendMessage", "sendMessage", "answerCallbackQuery", "editMessageReplyMarkup", "sendMessage" }, owner.Calls.Select(c => c.Method)); // the buttons stayed until the press
        Assert.DoesNotContain("reply_markup", owner.Calls[1].Body);
    }

    public static TheoryData<object> NotAnAnswer => new()
    {
        new Typed("hello bot", MessageId: 4), // waited in Telegram since before the question
        new Typed(null), // a service message, a sticker
        new Typed("yes", Chat: 666), // a stranger
    };

    [Theory]
    [MemberData(nameof(NotAnAnswer))]
    public async Task OtherMessages_GetNoHint(object message)
    {
        var owner = new ScriptedOwner(message, "Yes");

        Assert.Equal("Yes", (await AskYesNo(owner)).Choice);

        Assert.Equal(new[] { "Selected: Yes" }, Sent(owner)[1..]);
    }

    [Fact]
    public async Task InAGroup_OnlyAReplyToTheQuestion_GetsTheHint()
    {
        const long Group = -100200300;
        _store.Save(new TelegramOptions { BotToken = "555123:FLOW_TOKEN", ChatId = Group, Enabled = true });
        var talk = new ScriptedOwner(new Typed("lunch?", Chat: Group), new Typed("sure", MessageId: 12, ReplyTo: 11, Chat: Group), "Yes") { Chat = Group };
        var reply = new ScriptedOwner(new Typed("yes", ReplyTo: 10, Chat: Group), "Yes") { Chat = Group };

        await AskYesNo(talk);
        await AskYesNo(reply);

        Assert.Equal(new[] { "Selected: Yes" }, Sent(talk)[1..]);
        Assert.StartsWith("Please use the buttons", Sent(reply)[1]);
    }

    [Fact]
    public async Task HintThatCannotBeSent_DoesNotEndTheQuestion()
    {
        var owner = new ScriptedOwner(new Typed("yes"), "Yes") { FailingMessage = 2 };

        var answer = await AskYesNo(owner);

        Assert.Equal("Yes", answer.Choice);
        Assert.False(answer.TimedOut);
    }

    /// <summary>An owner approval can be open next to a question of the agent: one typed message gets one hint, not two.</summary>
    [Fact]
    public async Task TwoOpenQuestions_ShareOneHint()
    {
        var gate = new object();
        var buttons = new List<string>(); // callback data of the "Yes" of each question
        var hints = 0;
        var updates = 0;
        using var client = new TelegramClient(new FakeHttpMessageHandler(req =>
        {
            lock (gate)
            {
                var method = req.RequestUri!.ToString().Split('/').Last();
                if (method == "getUpdates")
                {
                    // Both questions are on the screen: the owner types twice, then presses "Yes" under each.
                    object? happens = buttons.Count < 2 || updates == 4 ? null
                        : updates < 2 ? new { update_id = ++updates, message = new { message_id = 20 + updates, chat = new { id = ChatId }, text = "yes" } }
                        : new { update_id = ++updates, callback_query = new { id = "cb" + updates, data = buttons[updates - 3], from = new { id = ChatId }, message = new { message_id = 10, chat = new { id = ChatId } } } };
                    return FakeHttpMessageHandler.OkJson(new { ok = true, result = happens is null ? [] : new[] { happens } });
                }

                if (method == "sendMessage")
                {
                    var body = JsonDocument.Parse(req.Content!.ReadAsStringAsync().Result).RootElement;
                    if (body.TryGetProperty("reply_markup", out var markup))
                    {
                        buttons.Add(markup.GetProperty("inline_keyboard").EnumerateArray().SelectMany(r => r.EnumerateArray()).First().GetProperty("callback_data").GetString()!);
                    }
                    else if (body.GetProperty("text").GetString()!.StartsWith("Please use the buttons", StringComparison.Ordinal))
                    {
                        hints++;
                    }
                }

                return FakeHttpMessageHandler.OkJson(new { ok = true, result = method == "sendMessage" ? (object)new { message_id = 9 + buttons.Count } : true });
            }
        }));
        var escalation = new TelegramHumanEscalation(_store, client, _audit);
        HumanQuestion Question(bool approval) => new("Go on?", "text", null, ["Yes", "No"], "No", TimeSpan.FromSeconds(20)) { BypassQueue = approval };

        var answers = await Task.WhenAll(escalation.AskAsync(Question(false)), escalation.AskAsync(Question(true)));

        Assert.All(answers, a => Assert.Equal("Yes", a.Choice));
        Assert.Equal(1, hints);
    }

    [Theory]
    [InlineData(300, true)]
    [InlineData(2_000, false)]
    public async Task Photo_CarriesAShortQuestion_ButALongOneFollowsInItsOwnMessage(int textLength, bool inCaption)
    {
        var png = Path.Combine(_tempDir, "shot.png");
        File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47, 1]);
        var owner = new ScriptedOwner(inCaption ? [] : ["Yes"]);
        using var client = new TelegramClient(owner.Handler);
        var escalation = new TelegramHumanEscalation(_store, client, _audit);

        var answer = await escalation.AskAsync(
            new HumanQuestion("Look", new string('x', textLength), png, ["Yes", "No"], "No", inCaption ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(10)));

        Assert.Equal("sendPhoto", owner.Calls[0].Method);
        Assert.Equal(inCaption, owner.Calls[0].Body.Contains("callback_data"));
        Assert.Equal(inCaption, owner.Calls[0].Body.Contains("xxx"));
        if (!inCaption)
        {
            Assert.Equal("sendMessage", owner.Calls[1].Method);
            Assert.Contains("callback_data", owner.Calls[1].Body);
            Assert.Equal("Yes", answer.Choice);
        }
    }
}
