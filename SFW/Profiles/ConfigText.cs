using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace SFW.Profiles;

internal sealed partial class ConfigText(RichEditBox editor)
{
    private readonly record struct Edit(int Start, string Removed, string Inserted);

    private readonly ref struct WriteScope
    {
        private readonly RichEditBox? _readOnlyEditor;

        public WriteScope(RichEditBox editor)
        {
            if (!editor.IsReadOnly) return;
            _readOnlyEditor = editor;
            editor.IsReadOnly = false;
        }

        public void Dispose()
        {
            if (_readOnlyEditor != null) _readOnlyEditor.IsReadOnly = true;
        }
    }

    private readonly AccessibilitySettings _accessibility = new();
    private ImmutableStack<Edit> _undo = ImmutableStack<Edit>.Empty;
    private ImmutableStack<Edit> _redo = ImmutableStack<Edit>.Empty;
    private RichEditTextDocument Document => editor.TextDocument;
    private string _committed = "";
    private bool _typing;
    private bool _painting;
    private string _previous = "";
    private ElementTheme _theme;

    public string Text
    {
        get
        {
            Document.GetText(TextGetOptions.NoHidden | TextGetOptions.AllowFinalEop, out var text);
            return text.EndsWith('\r') ? text[..^1] : text;
        }
        set
        {
            var text = value.ReplaceLineEndings("\r");
            _theme = editor.ActualTheme;
            using (new WriteScope(editor))
            {
                Document.UndoLimit = 0;
                if (_accessibility.HighContrast) Document.SetText(TextSetOptions.None, text);
                else Document.SetText(TextSetOptions.FormatRtf, Format(text, 0, text.Length));
            }
            _committed = _previous = Text;
            _undo = _redo = ImmutableStack<Edit>.Empty;
            _typing = false;
        }
    }

    public string SelectedText => Document.Selection.Text;
    public int SelectionStart => Document.Selection.StartPosition;
    public int SelectionLength => Document.Selection.EndPosition - SelectionStart;
    public bool CanUndo => !_undo.IsEmpty;
    public bool CanRedo => !_redo.IsEmpty;
    public bool Painting => _painting;

    public void Select(int start, int length)
    {
        var selection = Document.Selection;
        selection.SetRange(start, start + length);
        selection.ScrollIntoView(PointOptions.None);
    }

    public void SelectAll() => Select(0, Text.Length);

    public Rect GetRectFromCharacterIndex(int position, bool trailing)
    {
        var index = trailing ? position + 1 : position;
        Document.GetRange(index, index).GetRect(PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var rect, out _);
        return rect;
    }

    public Action? Commit(string text, int typedAt = -1, int selectionLength = 0)
    {
        var previous = _committed;
        if (text == previous) return null;
        var start = text.AsSpan().CommonPrefixLength(previous);
        var end = text.Length;
        var previousEnd = previous.Length;
        while (end > start && previousEnd > start && text[end - 1] == previous[previousEnd - 1])
        {
            end--;
            previousEnd--;
        }
        var edit = new Edit(start, previous[start..previousEnd], text[start..end]);
        var undo = _undo;
        var redo = _redo;
        var typed = edit is { Removed.Length: 0, Inserted.Length: 1 } && !char.IsWhiteSpace(edit.Inserted[0]);
        if (typed && _typing && undo.Peek() is var last && last.Start + last.Inserted.Length == start)
            _undo = undo.Pop().Push(last with { Inserted = last.Inserted + edit.Inserted });
        else _undo = undo.Push(edit);
        _typing = typed;
        _redo = ImmutableStack<Edit>.Empty;
        _committed = text;

        if (typedAt < 0 || typedAt > previous.Length || typedAt >= text.Length) return null;
        var replaced = Math.Min(selectionLength, previous.Length - typedAt);
        if (text.Length != previous.Length - replaced + 1) return null;
        return ApplyAssist;

        void ApplyAssist()
        {
            if (SelectionLength != 0 || SelectionStart != typedAt + 1 || _committed != text ||
                !text.AsSpan(0, typedAt).SequenceEqual(previous.AsSpan(0, typedAt)) ||
                !text.AsSpan(typedAt + 1).SequenceEqual(previous.AsSpan(typedAt + replaced))) return;
            var before = replaced == 0 ? previous : previous.Remove(typedAt, replaced);
            var input = text[typedAt];
            if (ConfigCompletion.Assist(before, typedAt, input.ToString()) is not { } assist) return;

            _undo = undo;
            _redo = redo;
            _committed = previous;
            RecordReplacement(assist.Start, assist.Length + replaced, assist.Text);
            if (assist.Start == typedAt && assist.Text.StartsWith(input))
                Document.GetRange(typedAt + 1, typedAt + 1).SetText(TextSetOptions.None, assist.Text[1..]);
            else
                Document.GetRange(assist.Start, typedAt + 1).SetText(TextSetOptions.None, assist.Text);
            Select(assist.Caret, 0);
        }
    }

    private void RecordReplacement(int start, int length, string text)
    {
        _typing = false;
        if (_committed.AsSpan(start, length).SequenceEqual(text)) return;
        _undo = _undo.Push(new Edit(start, _committed.Substring(start, length), text));
        _redo = ImmutableStack<Edit>.Empty;
        _committed = string.Concat(_committed.AsSpan(0, start), text, _committed.AsSpan(start + length));
    }

    public void Replace(int start, int length, string text, int caret)
    {
        text = text.ReplaceLineEndings("\r");
        RecordReplacement(start, length, text);
        if (length > 0 || text.Length > 0)
            Document.GetRange(start, start + length).SetText(TextSetOptions.None, text);
        Select(caret, 0);
    }

    public void MoveHistory(bool redo)
    {
        Commit(Text);
        ref var source = ref (redo ? ref _redo : ref _undo);
        ref var target = ref (redo ? ref _undo : ref _redo);
        if (source.IsEmpty) return;
        source = source.Pop(out var edit);
        target = target.Push(edit);
        _typing = false;
        var (current, replacement) = redo ? (edit.Removed, edit.Inserted) : (edit.Inserted, edit.Removed);
        _committed = string.Concat(_committed.AsSpan(0, edit.Start), replacement, _committed.AsSpan(edit.Start + current.Length));
        Document.GetRange(edit.Start, edit.Start + current.Length).SetText(TextSetOptions.None, replacement);
        Select(edit.Start + replacement.Length, 0);
    }

    [GeneratedRegex("""//[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)|"(?:\\.|[^"\\\r\n])*"?|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|\b(?:true|false|null)\b""", RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();

    public void Highlight(string text)
    {
        var previous = _previous;
        _previous = text;
        if (_accessibility.HighContrast || text.Length == 0) return;
        int begin = 0, end = text.Length;
        if (_theme == editor.ActualTheme)
        {
            if (text == previous) return;
            begin = text.AsSpan().CommonPrefixLength(previous);
            var previousEnd = previous.Length;
            while (end > begin && previousEnd > begin && previous[previousEnd - 1] == text[end - 1])
            {
                end--;
                previousEnd--;
            }
            var around = Math.Max(begin - 1, 0);
            var commented = previous.AsSpan(begin, previousEnd - begin).ContainsAny('*', '/') ||
                text.AsSpan(around, Math.Min(end + 1, text.Length) - around).ContainsAny('*', '/');
            begin = text.AsSpan(0, begin).LastIndexOf('\r') + 1;
            end = !commented && text.IndexOf('\r', end) is var next and >= 0 ? next + 1 : text.Length;
        }
        _theme = editor.ActualTheme;
        var selection = Document.Selection;
        var selectionStart = selection.StartPosition;
        var selectionEnd = selection.EndPosition;
        var rtf = Format(text, begin, end);
        _painting = true;
        Document.BatchDisplayUpdates();
        try
        {
            using var write = new WriteScope(editor);
            Document.GetRange(begin, end).SetText(TextSetOptions.FormatRtf, rtf);
            selection.SetRange(selectionStart, selectionEnd);
        }
        finally
        {
            Document.ApplyDisplayUpdates();
            _painting = false;
        }
    }

    private enum Style { Plain = 1, Key, Value, Number, Keyword, Comment }

    private string Format(string text, int begin, int end)
    {
        var output = new StringBuilder(@"{\rtf1\ansi\uc1{\colortbl;");
        ReadOnlySpan<int> colors = _theme == ElementTheme.Dark
            ? [0xECECEC, 0x9CDCFE, 0xEEAA8F, 0xB5CEA8, 0xC997E8, 0x7EB56C]
            : [0x202020, 0x0451A5, 0xA31515, 0x09753E, 0x782A96, 0x2C732A];
        foreach (var rgb in colors) output.Append($@"\red{rgb >> 16}\green{(rgb >> 8) & 255}\blue{rgb & 255};");
        output.Append('}');

        var position = begin;
        foreach (var token in Tokens().EnumerateMatches(text))
        {
            if (token.Index >= end) break;
            var tokenEnd = token.Index + token.Length;
            if (tokenEnd <= begin) continue;
            Run(token.Index, Style.Plain);
            Run(Math.Min(tokenEnd, end), text[token.Index] switch
            {
                '/' => Style.Comment,
                '"' => text.AsSpan(tokenEnd).TrimStart().StartsWith(":") ? Style.Key : Style.Value,
                '-' or >= '0' and <= '9' => Style.Number,
                _ => Style.Keyword,
            });
        }
        Run(end, Style.Plain);
        return output.Append('}').ToString();

        void Run(int limit, Style style)
        {
            if (position >= limit) return;
            output.Append(@"\cf").Append((int)style).Append(' ');
            for (; position < limit; position++)
            {
                var c = text[position];
                switch (c)
                {
                    case '\\' or '{' or '}': output.Append('\\').Append(c); break;
                    case '\r': output.Append(@"\par "); break;
                    case '\t': output.Append(@"\tab "); break;
                    case < ' ' or > '~': output.Append(CultureInfo.InvariantCulture, $@"\u{(short)c}?"); break;
                    default: output.Append(c); break;
                }
            }
        }
    }
}
