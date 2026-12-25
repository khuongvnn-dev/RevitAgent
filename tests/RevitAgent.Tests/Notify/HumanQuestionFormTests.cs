using System.Text;
using RevitAgent.Core.Notify;
using Xunit;

namespace RevitAgent.Tests.Notify;

/// <summary>The uniform question form: the text, and the layout and behaviour of its buttons.</summary>
public class HumanQuestionFormTests
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 24, 15, 15, 0, DateTimeKind.Local));

    private static HumanQuestion Question(IReadOnlyList<string> options, string safe) => new("T", "text", null, options, safe);

    private static HumanQuestionKeyboard Keyboard(HumanQuestion q, string? culture = null) => new("1a2b3c4d", q, new HumanQuestionForm(culture));

    private static string[] Numbered(string prefix, int count) => Enumerable.Range(1, count).Select(i => prefix + i).ToArray();

    /// <summary>The texts of the buttons, row by row.</summary>
    private static string[][] Rows(InlineKeyboardMarkup m) => m.InlineKeyboard.Select(r => r.Select(b => b.Text).ToArray()).ToArray();

    private static string Action(InlineKeyboardMarkup m, string text) =>
        m.InlineKeyboard.SelectMany(r => r).Single(b => b.Text == text).CallbackData!.Split(':')[2];

    // ---- text ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Message_Vietnamese_IsTheAgreedForm()
    {
        var q = new HumanQuestion("Thiếu view template", "Sẽ để None. Chạy tiếp?", null, ["Đồng ý", "Hủy"], "Hủy") { From = "Dự án A" };

        var m = new HumanQuestionForm("vi-VN").Compose(q, Now.AddMinutes(30), Now);

        Assert.Equal(
            "❓ <b>Thiếu view template</b>\nTừ: Dự án A\nSẽ để None. Chạy tiếp?\nHạn: 15:45. Không trả lời thì chọn: Hủy", m.Html);
        Assert.Equal(m.Html.Replace("<b>", "").Replace("</b>", "").Length, m.Length);
    }

    [Fact]
    public void Message_English_LeavesOutWhatIsNotKnown_AndDatesADeadlineOnAnotherDay()
    {
        var m = new HumanQuestionForm("en-US").Compose(new HumanQuestion("", "Go on?", null, ["Yes", "No"], ""), Now.AddHours(10), Now);

        Assert.Equal("❓ <b>The agent needs your decision</b>\nGo on?\nDue: 01:15 25/12.", m.Html);
    }

    [Fact]
    public void Message_EscapesHtml_AndCountsWhatTheOwnerSees()
    {
        var m = new HumanQuestionForm().Compose(new HumanQuestion("a<b", "x & y > z", null, ["Yes", "No"], "No"), Now.AddMinutes(1), Now);

        Assert.Contains("<b>a&lt;b</b>\nx &amp; y &gt; z\n", m.Html);
        Assert.Equal("❓ a<b\nx & y > z\nDue: 15:16. Without an answer: No".Length, m.Length);
    }

    [Theory]
    [InlineData("vi-VN")]
    [InlineData("en-US")]
    public void Message_NeverExceedsTelegramsLimit(string culture)
    {
        var x = new string('x', 5_000);
        var m = new HumanQuestionForm(culture).Compose(new HumanQuestion(x, x, null, [x, "No"], x) { From = x }, Now.AddDays(1), Now);

        Assert.InRange(m.Length, HumanQuestionForm.MaxTextChars, 4_096);
    }

    // ---- layout ----------------------------------------------------------------------------------------------------

    [Fact]
    public void SixOptions_AreOnePerRow_WithTheSafeOneLast()
    {
        Assert.Equal(new[] { new[] { "B" }, new[] { "C" }, new[] { "A" } }, Rows(Keyboard(Question(["A", "B", "C"], "A")).Current()));
        Assert.All(Rows(Keyboard(Question(Numbered("O", 6), "O3")).Current()), r => Assert.Single(r));
    }

    [Theory]
    [InlineData("Level ", 3)]                               // short
    [InlineData("Level of floor ", 2)]                      // medium
    [InlineData("Supply air duct plan of level ", 1)]       // a phone would cut these in two columns
    public void SevenToTwentyOptions_UseColumnsByLabelLength(string prefix, int columns)
    {
        foreach (var count in new[] { 7, 20 })
        {
            var options = Numbered(prefix, count);
            var keyboard = Keyboard(Question(options, options[0]));
            var rows = Rows(keyboard.Current());

            Assert.Equal(1, keyboard.PageCount);
            Assert.False(keyboard.Confirm);
            Assert.Equal(columns, rows[0].Length);
            Assert.Equal(new[] { options[0] }, rows[^1]);
            Assert.Equal(options.Skip(1), rows[..^1].SelectMany(r => r));
        }
    }

    [Theory]
    [InlineData(21, null)]
    [InlineData(100, null)]
    [InlineData(100, 1)]
    [InlineData(100, 5)]
    [InlineData(100, 8)]
    public void MoreThanTwentyOptions_ArePaged_EachOptionOnce_SafeOptionOnEveryPage(int count, int? columns)
    {
        var options = Numbered("Sheet ", count);
        var safe = options[^1];
        var keyboard = Keyboard(Question(options, safe) with { Columns = columns });
        var form = new HumanQuestionForm();
        var seen = new List<string>();
        var markup = keyboard.Current();
        for (var page = 1; ; page++)
        {
            var rows = Rows(markup);
            Assert.All(markup.InlineKeyboard, r => Assert.InRange(r.Count, 1, HumanQuestionKeyboard.MaxColumns));
            Assert.All(markup.InlineKeyboard.SelectMany(r => r), b => Assert.InRange(Encoding.UTF8.GetByteCount(b.CallbackData!), 1, 64));
            Assert.Equal(new[] { safe }, rows[^1]);
            Assert.Contains($"{page}/{keyboard.PageCount}", rows[^2]);
            var choices = rows[..^2].SelectMany(r => r).ToArray();
            Assert.InRange(choices.Length, 1, 12);
            seen.AddRange(choices);
            if (!rows[^2].Contains(form.Next))
            {
                Assert.Equal(keyboard.PageCount, page);
                break;
            }

            markup = keyboard.Press(Action(markup, form.Next)).Show!;
        }

        Assert.Equal(options[..^1], seen);
        Assert.True(keyboard.PageCount > 1);
        if (columns is { } c)
        {
            Assert.Equal(c, keyboard.Columns);
        }
    }

    [Fact]
    public void WithoutASafeOption_EveryOptionIsShown()
    {
        Assert.Equal(new[] { new[] { "Yes" }, new[] { "No" } }, Rows(Keyboard(Question(["Yes", "No"], "")).Current()));
    }

    // ---- presses ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ShortList_APressIsTheAnswer_AndUnknownActionsDoNothing()
    {
        var keyboard = Keyboard(Question(["Yes", "No"], "No"));

        Assert.Equal(0, keyboard.Press("0").Chosen);
        foreach (var action in new[] { null, "", "n", "2", "-1", "c0", "p1", "p", "c", "x" })
        {
            Assert.Equal(new KeyboardPress(), keyboard.Press(action));
        }
    }

    [Fact]
    public void LongList_AsksOnceMore_BackReturnsToTheSamePage_AndTheSafeOptionIsImmediate()
    {
        var options = Numbered("Sheet ", 40);
        var keyboard = Keyboard(Question(options, "Sheet 1"), "vi");
        var page2 = keyboard.Press("p1").Show!;
        Assert.Contains("Sheet 14", Rows(page2).SelectMany(r => r));

        var ask = keyboard.Press(Action(page2, "Sheet 14"));
        Assert.Null(ask.Chosen);
        Assert.Equal("Bạn chọn Sheet 14, đúng không?", ask.Notice);
        Assert.Equal(new[] { new[] { "✔ Đúng, chọn: Sheet 14" }, new[] { "‹ Quay lại" } }, Rows(ask.Show!));

        Assert.Equal(Rows(page2), Rows(keyboard.Press(Action(ask.Show!, "‹ Quay lại")).Show!));
        Assert.Null(keyboard.Press("c13").Chosen); // taken back: an old confirm button no longer counts

        keyboard.Press("13");
        Assert.Null(keyboard.Press("c14").Chosen); // not the choice that was asked about
        Assert.Equal(13, keyboard.Press("c13").Chosen);

        Assert.Equal(0, keyboard.Press("0").Chosen);
    }

    [Fact]
    public void Confirm_CanBeForcedOrSwitchedOff()
    {
        Assert.Null(Keyboard(Question(["Delete", "Keep"], "Keep") with { Confirm = true }).Press("0").Chosen);
        Assert.Equal(5, Keyboard(Question(Numbered("Sheet ", 40), "Sheet 1") with { Confirm = false }).Press("5").Chosen);
    }
}
