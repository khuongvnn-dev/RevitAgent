using System.Globalization;

namespace RevitAgent.Core.Notify;

/// <summary>What one button press means: an answer, new buttons to show, or neither (the page number).</summary>
public sealed record KeyboardPress(int? Chosen = null, InlineKeyboardMarkup? Show = null, string? Notice = null);

/// <summary>
/// The buttons under one question:
/// 2-6 options = one per row; 7-20 = 2-3 columns (long labels stay one per row, a phone would cut them); 21-100 = pages with Previous / Next.
/// The safe option is always alone on the last row, on every page. With <see cref="Confirm"/> any other choice is asked once more.
/// Callback data is <c>q:{question id}:{action}</c>: an option index, <c>p{n}</c> page, <c>c{i}</c> confirm, <c>b</c> back, <c>n</c> nothing.
/// Holds the page and the unconfirmed choice of ONE question; not thread-safe (its question handles presses one at a time).
/// </summary>
public sealed class HumanQuestionKeyboard
{
    public const int MinOptions = 2;

    /// <summary>Buttons per message and per row in the common bot libraries; Telegram does not document them.</summary>
    public const int MaxOptions = 100;
    public const int MaxColumns = 8;

    private const int OneColumnOptions = 6;
    private const int OnePageOptions = 20;
    private const int ButtonsPerPage = 12;

    private readonly string _prefix;
    private readonly IReadOnlyList<string> _options;
    private readonly HumanQuestionForm _form;
    private readonly int _safe;
    private readonly int[] _others;
    private readonly int _pageSize;
    private int _page;
    private int _unconfirmed = -1;

    public HumanQuestionKeyboard(string questionId, HumanQuestion q, HumanQuestionForm form)
    {
        ArgumentNullException.ThrowIfNull(q);
        _prefix = $"q:{questionId}:";
        _options = q.Options;
        _form = form ?? throw new ArgumentNullException(nameof(form));
        _safe = Enumerable.Range(0, _options.Count).Where(i => _options[i] == q.SafeOption).DefaultIfEmpty(-1).First();
        _others = Enumerable.Range(0, _options.Count).Where(i => i != _safe).ToArray();

        var paged = _options.Count > OnePageOptions;
        Columns = Math.Clamp(q.Columns ?? AutoColumns(), 1, MaxColumns);
        _pageSize = paged ? Columns * Math.Max(1, ButtonsPerPage / Columns) : Math.Max(1, _others.Length);
        PageCount = Math.Max(1, (_others.Length + _pageSize - 1) / _pageSize);
        Confirm = q.Confirm ?? paged;
    }

    public int Columns { get; }

    public int PageCount { get; }

    public bool Confirm { get; }

    /// <summary>The buttons of the current page.</summary>
    public InlineKeyboardMarkup Current()
    {
        var rows = _others.Skip(_page * _pageSize).Take(_pageSize)
            .Chunk(Columns)
            .Select(row => row.Select(i => Button(_options[i], Number(i))).ToList())
            .ToList();
        if (PageCount > 1)
        {
            var nav = new List<InlineKeyboardButton>();
            if (_page > 0)
            {
                nav.Add(Button(_form.Previous, "p" + Number(_page - 1)));
            }

            nav.Add(Button($"{Number(_page + 1)}/{Number(PageCount)}", "n"));
            if (_page < PageCount - 1)
            {
                nav.Add(Button(_form.Next, "p" + Number(_page + 1)));
            }

            rows.Add(nav);
        }

        if (_safe >= 0)
        {
            rows.Add([Button(_options[_safe], Number(_safe))]);
        }

        return new InlineKeyboardMarkup(rows);
    }

    /// <summary>Handles the action part of a pressed button's callback data; unknown or outdated actions do nothing.</summary>
    public KeyboardPress Press(string? action)
    {
        action ??= string.Empty;
        if (TryNumber(action, out var index) && index < _options.Count)
        {
            if (!Confirm || index == _safe)
            {
                return new KeyboardPress(Chosen: index);
            }

            _unconfirmed = index;
            var confirm = new InlineKeyboardMarkup(new[]
            {
                new[] { Button(_form.ConfirmYes(_options[index]), "c" + Number(index)) },
                new[] { Button(_form.Back, "b") },
            });
            return new KeyboardPress(Show: confirm, Notice: _form.ConfirmQuestion(_options[index]));
        }

        if (action.StartsWith('c') && TryNumber(action[1..], out var confirmed) && confirmed == _unconfirmed)
        {
            return new KeyboardPress(Chosen: confirmed);
        }

        if (action == "b")
        {
            _unconfirmed = -1;
            return new KeyboardPress(Show: Current());
        }

        if (action.StartsWith('p') && TryNumber(action[1..], out var page) && page < PageCount)
        {
            _unconfirmed = -1;
            _page = page;
            return new KeyboardPress(Show: Current());
        }

        return new KeyboardPress();
    }

    private int AutoColumns()
    {
        var longest = _others.Select(i => _options[i].Length).DefaultIfEmpty(0).Max();
        return _options.Count <= OneColumnOptions || longest > 24 ? 1 : longest <= 12 ? 3 : 2;
    }

    private InlineKeyboardButton Button(string text, string action) => new(text, _prefix + action);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool TryNumber(string text, out int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
