using System.Globalization;

namespace Poc.Application.Authorization.Schema;

/// <summary>One arrow in a permission: <c>parent->admin</c>, <c>parent.any(admin)</c> or <c>parent.all(admin)</c>.</summary>
public sealed record SchemaArrow(string Relation, string Target);

public sealed record PermissionRule(string Name, IReadOnlyList<SchemaArrow> Arrows);

public sealed record DefinitionRules(string Name, IReadOnlyList<ReflectedRelation> Relations, IReadOnlyList<PermissionRule> Permissions);

/// <summary>
/// Reads the SpiceDB schema language as far as the rules between teams need: what each file declares, and which arrows each
/// permission follows. The engine's reflection API has no arrows, and its dependency API follows them all the way down, so
/// neither can tell which permission of another team's type a rule names. An integration test proves that the definitions
/// read here equal the ones the engine reflects. Text this reader does not understand is an error, never skipped.
/// </summary>
public sealed class SchemaText
{
    private SchemaText(IReadOnlyList<DefinitionRules> definitions, IReadOnlyList<string> caveats)
    {
        Definitions = definitions;
        Caveats = caveats;
    }

    public IReadOnlyList<DefinitionRules> Definitions { get; }

    public IReadOnlyList<string> Caveats { get; }

    /// <summary>Reads a compiled schema, which holds no imports and no partials.</summary>
    /// <exception cref="FormatException">The text is not a compiled schema this reader understands.</exception>
    public static SchemaText Parse(string compiled)
    {
        var reader = new Reader(compiled);
        var definitions = new List<DefinitionRules>();
        var caveats = new List<string>();
        while (!reader.AtEnd)
        {
            switch (reader.Next())
            {
                case "use":
                    reader.Name();
                    break;
                case "caveat":
                    caveats.Add(reader.Name());
                    reader.SkipBlock("(", ")");
                    reader.SkipBlock("{", "}");
                    break;
                case "definition":
                    definitions.Add(Definition(reader));
                    break;
                default:
                    throw reader.Unexpected();
            }
        }

        return new SchemaText(definitions, caveats);
    }

    /// <summary>The definitions and caveats a source file declares itself, in order. Partials and imports are not types.</summary>
    /// <exception cref="FormatException">The text is not a schema source file this reader understands.</exception>
    public static IReadOnlyList<string> DeclaredNames(string source)
    {
        var reader = new Reader(source);
        var names = new List<string>();
        while (!reader.AtEnd)
        {
            switch (reader.Next())
            {
                case "use":
                    reader.Name();
                    break;
                case "import":
                    reader.Next();
                    break;
                case "partial":
                    reader.Name();
                    reader.SkipBlock("{", "}");
                    break;
                case "caveat":
                    names.Add(reader.Name());
                    reader.SkipBlock("(", ")");
                    reader.SkipBlock("{", "}");
                    break;
                case "definition":
                    names.Add(reader.Name());
                    reader.SkipBlock("{", "}");
                    break;
                default:
                    throw reader.Unexpected();
            }
        }

        return names;
    }

    private static DefinitionRules Definition(Reader reader)
    {
        var name = reader.Name();
        var relations = new List<ReflectedRelation>();
        var permissions = new List<PermissionRule>();
        reader.Expect("{");
        while (true)
        {
            switch (reader.Next())
            {
                case "}":
                    return new DefinitionRules(name, relations, permissions);
                case "relation":
                    var relation = reader.Name();
                    reader.Expect(":");
                    relations.Add(new ReflectedRelation(relation, Subjects(reader)));
                    break;
                case "permission":
                    var permission = reader.Name();
                    reader.Expect("=");
                    permissions.Add(new PermissionRule(permission, Arrows(reader)));
                    break;
                default:
                    throw reader.Unexpected();
            }
        }
    }

    private static List<AllowedSubject> Subjects(Reader reader)
    {
        var subjects = new List<AllowedSubject>();
        do
        {
            var type = reader.Name();
            string? relation = null, caveat = null;
            var wildcard = false;
            if (reader.Take("#")) relation = reader.Name();
            else if (reader.Take(":"))
            {
                reader.Expect("*");
                wildcard = true;
            }

            // An expiry is kept as a caveat of that name: the engine does not reflect it, and either way the subject is conditional.
            if (reader.Take("with"))
            {
                caveat = reader.Name();
                if (reader.Take("and")) reader.Name();
            }

            subjects.Add(new AllowedSubject(type, relation, wildcard, caveat));
        }
        while (reader.Take("|"));

        return subjects;
    }

    private static List<SchemaArrow> Arrows(Reader reader)
    {
        var arrows = new List<SchemaArrow>();
        while (reader.Peek() is not ("}" or "relation" or "permission" or null))
        {
            if (reader.Take("+") || reader.Take("&") || reader.Take("-") || reader.Take("(") || reader.Take(")")) continue;

            var name = reader.Name();
            if (reader.Take("->")) arrows.Add(new SchemaArrow(name, reader.Name()));
            else if (reader.Take("."))
            {
                if (!reader.Take("any")) reader.Expect("all");
                reader.Expect("(");
                arrows.Add(new SchemaArrow(name, reader.Name()));
                reader.Expect(")");
            }
        }

        return arrows;
    }

    /// <summary>The text as tokens: names (with their prefix), strings, <c>-></c>, and single characters. Comments are dropped.</summary>
    private sealed class Reader
    {
        private readonly List<(string Text, int Line)> _tokens = [];
        private int _next;

        public Reader(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            var line = 1;
            for (var i = 0; i < text.Length;)
            {
                var start = i;
                if (char.IsWhiteSpace(text[i])) i++;
                else if (At(text, i, "//")) i = End(text, i, "\n", line);
                else if (At(text, i, "/*")) i = End(text, i + 2, "*/", line);
                else
                {
                    if (text[i] is '"' or '\'') i = EndOfString(text, i, line);
                    else if (IsNameCharacter(text[i]))
                    {
                        while (i < text.Length && (IsNameCharacter(text[i]) || (text[i] == '/' && i + 1 < text.Length && IsNameCharacter(text[i + 1])))) i++;
                    }
                    else i += At(text, i, "->") ? 2 : 1;
                    _tokens.Add((text[start..i], line));
                }

                line += text.AsSpan(start, i - start).Count('\n');
            }
        }

        public bool AtEnd => _next == _tokens.Count;

        public string? Peek() => AtEnd ? null : _tokens[_next].Text;

        public string Next() => AtEnd ? throw new FormatException("The schema ends too early.") : _tokens[_next++].Text;

        public bool Take(string token)
        {
            if (Peek() != token) return false;
            _next++;
            return true;
        }

        public void Expect(string token)
        {
            if (Next() != token) throw Unexpected();
        }

        public string Name()
        {
            var token = Next();
            return IsNameCharacter(token[0]) ? token : throw Unexpected();
        }

        public void SkipBlock(string open, string close)
        {
            Expect(open);
            for (var depth = 1; depth > 0;)
            {
                var token = Next();
                if (token == open) depth++;
                else if (token == close) depth--;
            }
        }

        /// <summary>For the token that was just read.</summary>
        public FormatException Unexpected() =>
            new(string.Create(CultureInfo.InvariantCulture, $"Line {_tokens[_next - 1].Line} of the schema has an unexpected '{_tokens[_next - 1].Text}'."));

        private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

        private static bool At(string text, int index, string value) => string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

        private static int End(string text, int from, string mark, int line)
        {
            var end = text.IndexOf(mark, from, StringComparison.Ordinal);
            if (end >= 0) return end + mark.Length;
            return mark == "\n" ? text.Length : throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Line {line} of the schema opens something that is never closed."));
        }

        private static int EndOfString(string text, int from, int line)
        {
            var quote = text[from];
            var triple = new string(quote, 3);
            if (At(text, from, triple)) return End(text, from + 3, triple, line);
            for (var i = from + 1; i < text.Length && text[i] != '\n'; i++)
            {
                if (text[i] == '\\') i++;
                else if (text[i] == quote) return i + 1;
            }

            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Line {line} of the schema opens a string that is never closed."));
        }
    }
}
