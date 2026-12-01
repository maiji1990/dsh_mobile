namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>One coloured run over a logical input line; offsets are character indices into the scanned text.</summary>
public readonly record struct HighlightSpan(int Start, int Length, int ColorIndex, int Effects);

/// <summary>
/// The command-line lexer behind the input overlay: a single O(n) pass with quote/escape state, a position-sensitive
/// command slot and per-command Chroma dispatch (the fast-syntax-highlighting model), producing ANSI 0-15 indices only.
/// </summary>
/// <remarks>
/// The lexer never executes anything and never guesses at command existence: a command is painted red only when a
/// <c>$PATH</c> index was supplied and the name is neither a builtin nor present in it.
/// </remarks>
public static class ShellInputHighlighter
{
    // ANSI 0-15 palette indices; the renderer resolves them against the active theme.
    public const int ColorReserved = 5;
    public const int ColorModifier = 6;
    public const int ColorCommand = 2;
    public const int ColorUnknownCommand = 1;
    public const int ColorSubcommand = 6;
    public const int ColorDanger = 1;
    public const int ColorShortOption = 6;
    public const int ColorLongOption = 14;
    public const int ColorString = 3;
    public const int ColorUnclosedString = 1;
    public const int ColorVariable = 13;
    public const int ColorOperator = 11;
    public const int ColorPath = 4;
    public const int ColorWildcard = 5;
    public const int ColorAssignment = 12;
    public const int ColorComment = 8;

    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "alias", "bg", "bind", "break", "builtin", "caller", "cd", "command", "compgen", "complete", "compopt",
        "continue", "declare", "dirs", "disown", "echo", "enable", "eval", "exec", "exit", "export", "false", "fc",
        "fg", "getopts", "hash", "help", "history", "jobs", "kill", "let", "local", "logout", "mapfile", "popd",
        "printf", "pushd", "pwd", "read", "readarray", "readonly", "return", "set", "shift", "shopt", "source",
        "suspend", "test", "times", "trap", "true", "type", "typeset", "ulimit", "umask", "unalias", "unset", "wait",
        ":", ".", "[", "{", "}",
    };

    private static readonly HashSet<string> ReservedWords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "for", "in", "do", "done", "while", "until", "case", "esac", "function",
        "select", "coproc", "{", "}", "!", "[[", "]]",
    };

    /// <summary>Reserved words after which the next word is still a command (not a loop variable or a case subject).</summary>
    private static readonly HashSet<string> ReservedKeepsCommandSlot = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "do", "while", "until", "{", "!", "select", "function", "[[",
    };

    /// <summary>
    /// Lexes one logical input line (soft-wrapped rows already joined). Spans are ordered and non-overlapping; the caller
    /// maps them back to terminal cells.
    /// </summary>
    /// <param name="text">Input text without the prompt; trailing padding already trimmed.</param>
    /// <param name="knownCommands">Executables of the guest <c>$PATH</c>, or <c>null</c> when unknown (never red).</param>
    public static IReadOnlyList<HighlightSpan> Highlight(string text, IReadOnlySet<string>? knownCommands)
    {
        var spans = new List<HighlightSpan>();
        if (string.IsNullOrEmpty(text))
        {
            return spans;
        }

        new Lexer(text, knownCommands, spans).Run();
        return spans;
    }

    private sealed class Lexer
    {
        private readonly string _text;
        private readonly int _length;
        private readonly IReadOnlySet<string>? _knownCommands;
        private readonly List<HighlightSpan> _spans;
        private readonly Stack<bool> _parens = new();
        private int _index;
        private bool _expectCommand = true;
        private string? _activeCommand;
        private bool _subcommandSeen;
        private ModifierSpec? _modifier;
        private int _modifierPositionals;
        private bool _skipNextValue;

        public Lexer(string text, IReadOnlySet<string>? knownCommands, List<HighlightSpan> spans)
        {
            _text = text;
            _length = text.Length;
            _knownCommands = knownCommands;
            _spans = spans;
        }

        public void Run()
        {
            while (_index < _length)
            {
                var c = _text[_index];
                switch (c)
                {
                    case ' ':
                    case '\t':
                        _index++;
                        break;
                    case '#':
                        Emit(_index, _length - _index, ColorComment, 0);
                        _index = _length;
                        break;
                    case '\'':
                        ScanSingleQuote();
                        break;
                    case '"':
                        ScanDoubleQuote();
                        break;
                    case '`':
                        ScanBacktick();
                        break;
                    case '$':
                        ScanDollar();
                        break;
                    case '\\':
                        ScanEscape();
                        break;
                    case '|':
                    case '&':
                    case ';':
                    case '<':
                    case '>':
                    case '(':
                    case ')':
                        ScanOperator();
                        break;
                    default:
                        ScanWord();
                        break;
                }
            }
        }

        private void ScanWord()
        {
            var start = _index;
            while (_index < _length)
            {
                var c = _text[_index];
                if (c is ' ' or '\t' or '|' or '&' or ';' or '<' or '>' or '(' or ')' or '\'' or '"' or '`' or '$')
                {
                    break;
                }

                if (c == '\\' && _index + 1 < _length)
                {
                    _index += 2;
                    continue;
                }

                _index++;
            }

            if (_index == start)
            {
                _index++;
                return;
            }

            ClassifyWord(start, _index - start);
        }

        private void ScanSingleQuote()
        {
            var start = _index;
            _index++;
            while (_index < _length && _text[_index] != '\'')
            {
                _index++;
            }

            if (_index < _length)
            {
                _index++;
                Emit(start, _index - start, ColorString, 0);
                return;
            }

            Emit(start, _index - start, ColorUnclosedString, TextStyle.Bold);
        }

        private void ScanDoubleQuote()
        {
            var start = _index;
            _index++;
            var segmentStart = start;
            while (_index < _length)
            {
                var c = _text[_index];
                if (c == '\\' && _index + 1 < _length)
                {
                    _index += 2;
                    continue;
                }

                if (c == '"')
                {
                    _index++;
                    Emit(segmentStart, _index - segmentStart, ColorString, 0);
                    return;
                }

                if (c == '$')
                {
                    if (_index > segmentStart)
                    {
                        Emit(segmentStart, _index - segmentStart, ColorString, 0);
                    }

                    ScanDollar();
                    segmentStart = _index;
                    continue;
                }

                _index++;
            }

            Emit(segmentStart, _length - segmentStart, ColorUnclosedString, TextStyle.Bold);
        }

        private void ScanAnsiCQuote()
        {
            var start = _index;
            _index += 2; // $'
            while (_index < _length)
            {
                var c = _text[_index];
                if (c == '\\' && _index + 1 < _length)
                {
                    _index += 2;
                    continue;
                }

                if (c == '\'')
                {
                    _index++;
                    Emit(start, _index - start, ColorString, 0);
                    return;
                }

                _index++;
            }

            Emit(start, _length - start, ColorUnclosedString, TextStyle.Bold);
        }

        private void ScanBacktick()
        {
            var start = _index;
            _index++;
            while (_index < _length && _text[_index] != '`')
            {
                if (_text[_index] == '\\' && _index + 1 < _length)
                {
                    _index += 2;
                    continue;
                }

                _index++;
            }

            if (_index < _length)
            {
                _index++;
                Emit(start, _index - start, ColorVariable, 0);
                return;
            }

            Emit(start, _length - start, ColorUnclosedString, TextStyle.Bold);
        }

        private void ScanEscape() => _index += _index + 1 < _length ? 2 : 1;

        private void ScanDollar()
        {
            var start = _index;
            if (_index + 1 >= _length)
            {
                _index++;
                Emit(start, 1, ColorVariable, 0);
                return;
            }

            var next = _text[_index + 1];
            switch (next)
            {
                case '(':
                    _index += 2;
                    Emit(start, 2, ColorVariable, 0);
                    _parens.Push(_expectCommand);
                    _expectCommand = true;
                    _activeCommand = null;
                    _subcommandSeen = false;
                    return;
                case '{':
                    ScanBraceVariable(start);
                    return;
                case '\'':
                    ScanAnsiCQuote();
                    return;
                case '"':
                    _index++;
                    ScanDoubleQuote();
                    return;
            }

            if (char.IsAsciiLetterOrDigit(next) || next is '_' or '?' or '@' or '*' or '#' or '!' or '$' or '-')
            {
                _index += 2;
                while (_index < _length && (char.IsAsciiLetterOrDigit(_text[_index]) || _text[_index] == '_'))
                {
                    _index++;
                }

                Emit(start, _index - start, ColorVariable, 0);
                return;
            }

            _index++;
            Emit(start, 1, ColorVariable, 0);
        }

        private void ScanBraceVariable(int start)
        {
            _index += 2; // skip the opening brace of the parameter expansion
            var depth = 0;
            while (_index < _length)
            {
                var c = _text[_index];
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    if (depth == 0)
                    {
                        _index++;
                        break;
                    }

                    depth--;
                }

                _index++;
            }

            Emit(start, _index - start, ColorVariable, 0);
        }

        private void ScanOperator()
        {
            var start = _index;
            var first = _text[_index];
            var twoChars = false;
            if (_index + 1 < _length)
            {
                twoChars = (first, _text[_index + 1]) switch
                {
                    ('&', '&') or ('|', '|') or ('|', '&') or (';', ';') or ('>', '>') or ('<', '<') or ('>', '&')
                        or ('&', '>') or ('<', '&') => true,
                    _ => false,
                };
            }

            _index += twoChars ? 2 : 1;
            Emit(start, _index - start, ColorOperator, 0);

            switch (first)
            {
                case '(':
                    _parens.Push(_expectCommand);
                    _expectCommand = true;
                    _activeCommand = null;
                    _subcommandSeen = false;
                    _modifier = null;
                    _skipNextValue = false;
                    break;
                case ')':
                    _expectCommand = _parens.Count > 0 && _parens.Pop();
                    _activeCommand = null;
                    _subcommandSeen = false;
                    _modifier = null;
                    _skipNextValue = false;
                    break;
                case '|':
                case '&':
                case ';':
                    _expectCommand = true;
                    _activeCommand = null;
                    _subcommandSeen = false;
                    _modifier = null;
                    _skipNextValue = false;
                    break;
                case '<':
                case '>':
                    // The next word is a redirection target, not a command.
                    _expectCommand = false;
                    break;
            }
        }

        private void ClassifyWord(int start, int length)
        {
            var word = _text.AsSpan(start, length);
            if (!_expectCommand)
            {
                ClassifyArgument(start, length, word);
                return;
            }

            if (TrySplitAssignment(word, out var keyLength))
            {
                // FOO=bar keeps the command slot open, exactly like fast-syntax-highlighting.
                Emit(start, keyLength, ColorAssignment, 0);
                return;
            }

            if (_modifier is { } spec)
            {
                if (_skipNextValue)
                {
                    _skipNextValue = false;
                    EmitPlain(start, length, word);
                    return;
                }

                if (word[0] == '-')
                {
                    Emit(start, length, IsLongOption(word) ? ColorLongOption : ColorShortOption, 0);
                    _skipNextValue = spec.TakesValue(word.ToString());
                    return;
                }

                if (_modifierPositionals > 0)
                {
                    _modifierPositionals--;
                    EmitPlain(start, length, word);
                    return;
                }

                _modifier = null;
            }

            var text = word.ToString();
            if (ReservedWords.Contains(text))
            {
                Emit(start, length, ColorReserved, TextStyle.Bold);
                _expectCommand = ReservedKeepsCommandSlot.Contains(text);
                if (!_expectCommand)
                {
                    _activeCommand = null;
                }

                return;
            }

            if (ModifierSpec.TryGet(text, out var modifier))
            {
                Emit(start, length, ColorModifier, TextStyle.Bold);
                _modifier = modifier;
                _modifierPositionals = modifier.PositionalArguments;
                _skipNextValue = false;
                return;
            }

            EmitCommand(start, length, word);
        }

        private void EmitCommand(int start, int length, ReadOnlySpan<char> word)
        {
            var unknown = false;
            if (_knownCommands is { Count: > 0 } known && word.IndexOf('/') < 0)
            {
                var text = word.ToString();
                unknown = !Builtins.Contains(text) && !known.Contains(text);
            }

            Emit(start, length, unknown ? ColorUnknownCommand : ColorCommand, TextStyle.Bold);
            _activeCommand = BaseName(word);
            _subcommandSeen = false;
            _expectCommand = false;
        }

        private void ClassifyArgument(int start, int length, ReadOnlySpan<char> word)
        {
            var text = word.ToString();
            if (_activeCommand is { } command && CommandChroma.TryGet(command, out var chroma))
            {
                if (chroma.IsDangerFlag(text))
                {
                    Emit(start, length, ColorDanger, TextStyle.Bold);
                    return;
                }

                if (!_subcommandSeen && chroma.IsSubcommand(text))
                {
                    Emit(start, length, ColorSubcommand, TextStyle.Bold);
                    _subcommandSeen = true;
                    return;
                }
            }

            if (text.Length > 1 && text[0] == '-')
            {
                Emit(start, length, IsLongOption(word) ? ColorLongOption : ColorShortOption, 0);
                return;
            }

            EmitPlain(start, length, word);
        }

        private void EmitPlain(int start, int length, ReadOnlySpan<char> word)
        {
            if (LooksLikePath(word))
            {
                Emit(start, length, ColorPath, TextStyle.Underline);
                return;
            }

            if (word.IndexOfAny('*', '?', '[') >= 0)
            {
                Emit(start, length, ColorWildcard, 0);
            }
        }

        private void Emit(int start, int length, int color, int effects)
        {
            if (length <= 0)
            {
                return;
            }

            _spans.Add(new HighlightSpan(start, length, color, effects));
        }

        private static bool TrySplitAssignment(ReadOnlySpan<char> word, out int keyLength)
        {
            keyLength = 0;
            var equals = word.IndexOf('=');
            if (equals <= 0)
            {
                return false;
            }

            if (!char.IsAsciiLetter(word[0]) && word[0] != '_')
            {
                return false;
            }

            for (var i = 1; i < equals; i++)
            {
                if (!char.IsAsciiLetterOrDigit(word[i]) && word[i] != '_')
                {
                    return false;
                }
            }

            keyLength = equals;
            return true;
        }

        private static bool LooksLikePath(ReadOnlySpan<char> word) =>
            word.Length > 0 && (word[0] is '/' or '~' or '.' || word.IndexOf('/') >= 0);

        private static bool IsLongOption(ReadOnlySpan<char> word) => word.Length > 1 && word[0] == '-' && word[1] == '-';

        private static string BaseName(ReadOnlySpan<char> word)
        {
            var slash = word.LastIndexOf('/');
            return (slash >= 0 ? word[(slash + 1)..] : word).ToString();
        }
    }
}
