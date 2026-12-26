using System.Collections.Concurrent;

namespace MyDesk;

internal enum CodeTokenKind
{
    Plain,
    Keyword,
    Type,
    String,
    Number,
    Comment,
    Function,
    Operator,
    Property
}

internal readonly record struct CodeToken(CodeTokenKind Kind, string Text);

internal static class CodeSyntaxHighlighter
{
    private const int MaxCacheEntries = 384;
    private static readonly BoundedLruCache<(string Lang, string Code), CodeToken[][]> Cache = new(MaxCacheEntries);

    private static readonly Dictionary<string, (string Id, string Display)> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c"] = ("c", "C"),
        ["h"] = ("c", "C"),
        ["cpp"] = ("cpp", "C++"),
        ["c++"] = ("cpp", "C++"),
        ["cc"] = ("cpp", "C++"),
        ["cxx"] = ("cpp", "C++"),
        ["hpp"] = ("cpp", "C++"),
        ["cs"] = ("csharp", "C#"),
        ["c#"] = ("csharp", "C#"),
        ["csharp"] = ("csharp", "C#"),
        ["py"] = ("python", "Python"),
        ["py3"] = ("python", "Python"),
        ["python"] = ("python", "Python"),
        ["java"] = ("java", "Java"),
        ["js"] = ("javascript", "JavaScript"),
        ["jsx"] = ("javascript", "JavaScript"),
        ["mjs"] = ("javascript", "JavaScript"),
        ["javascript"] = ("javascript", "JavaScript"),
        ["ts"] = ("typescript", "TypeScript"),
        ["tsx"] = ("typescript", "TypeScript"),
        ["typescript"] = ("typescript", "TypeScript"),
        ["sql"] = ("sql", "SQL"),
        ["mysql"] = ("sql", "SQL"),
        ["postgresql"] = ("sql", "SQL"),
        ["sqlite"] = ("sql", "SQL"),
        ["html"] = ("html", "HTML"),
        ["htm"] = ("html", "HTML"),
        ["css"] = ("css", "CSS"),
        ["scss"] = ("css", "CSS"),
        ["xml"] = ("xml", "XML"),
        ["xaml"] = ("xml", "XML"),
        ["svg"] = ("xml", "XML"),
        ["json"] = ("json", "JSON"),
        ["jsonc"] = ("jsonc", "JSONC"),
        ["yaml"] = ("yaml", "YAML"),
        ["yml"] = ("yaml", "YAML"),
        ["bash"] = ("bash", "Bash"),
        ["sh"] = ("bash", "Bash"),
        ["shell"] = ("bash", "Bash"),
        ["zsh"] = ("bash", "Bash"),
        ["powershell"] = ("powershell", "PowerShell"),
        ["ps"] = ("powershell", "PowerShell"),
        ["ps1"] = ("powershell", "PowerShell"),
        ["pwsh"] = ("powershell", "PowerShell"),
        ["matlab"] = ("matlab", "MATLAB"),
        ["m"] = ("matlab", "MATLAB"),
        ["r"] = ("r", "R"),
        ["txt"] = ("text", ""),
        ["text"] = ("text", ""),
        ["plaintext"] = ("text", ""),
        ["plain"] = ("text", "")
    };

    private static readonly Dictionary<string, HashSet<string>> Keywords = new(StringComparer.Ordinal)
    {
        ["c"] = new(["auto", "break", "case", "const", "continue", "default", "do", "else", "enum", "extern", "for", "goto", "if", "inline", "register", "restrict", "return", "sizeof", "static", "struct", "switch", "typedef", "union", "volatile", "while", "#include", "#define", "#ifdef", "#ifndef", "#endif", "#if", "#else", "#pragma"], StringComparer.Ordinal),
        ["cpp"] = new(["alignas", "alignof", "and", "auto", "break", "case", "catch", "class", "const", "constexpr", "consteval", "continue", "co_await", "co_return", "co_yield", "decltype", "default", "delete", "do", "else", "enum", "explicit", "export", "extern", "false", "final", "for", "friend", "goto", "if", "inline", "mutable", "namespace", "new", "noexcept", "nullptr", "operator", "override", "private", "protected", "public", "return", "sizeof", "static", "static_assert", "static_cast", "dynamic_cast", "reinterpret_cast", "const_cast", "struct", "switch", "template", "this", "throw", "true", "try", "typedef", "typename", "union", "using", "virtual", "volatile", "while", "#include", "#define", "#ifdef", "#ifndef", "#endif", "#if", "#else", "#pragma"], StringComparer.Ordinal),
        ["csharp"] = new(["abstract", "as", "async", "await", "base", "break", "case", "catch", "checked", "class", "const", "continue", "default", "delegate", "do", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "for", "foreach", "get", "goto", "if", "implicit", "in", "init", "interface", "internal", "is", "lock", "namespace", "new", "not", "null", "operator", "or", "out", "override", "params", "partial", "private", "protected", "public", "readonly", "record", "ref", "required", "return", "sealed", "set", "sizeof", "stackalloc", "static", "struct", "switch", "this", "throw", "true", "try", "typeof", "unchecked", "unsafe", "using", "var", "virtual", "volatile", "when", "where", "while", "with", "yield"], StringComparer.Ordinal),
        ["python"] = new(["False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "match", "case", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield"], StringComparer.Ordinal),
        ["java"] = new(["abstract", "assert", "break", "case", "catch", "class", "const", "continue", "default", "do", "else", "enum", "extends", "false", "final", "finally", "for", "goto", "if", "implements", "import", "instanceof", "interface", "native", "new", "null", "package", "private", "protected", "public", "record", "return", "sealed", "static", "strictfp", "super", "switch", "synchronized", "this", "throw", "throws", "transient", "true", "try", "var", "volatile", "while", "yield"], StringComparer.Ordinal),
        ["javascript"] = new(["async", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "export", "extends", "false", "finally", "for", "from", "function", "get", "if", "import", "in", "instanceof", "let", "new", "null", "of", "return", "set", "static", "super", "switch", "this", "throw", "true", "try", "typeof", "undefined", "var", "void", "while", "with", "yield"], StringComparer.Ordinal),
        ["typescript"] = new(["abstract", "any", "as", "asserts", "async", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "declare", "default", "delete", "do", "else", "enum", "export", "extends", "false", "finally", "for", "from", "function", "get", "if", "implements", "import", "in", "infer", "instanceof", "interface", "is", "keyof", "let", "module", "namespace", "never", "new", "null", "of", "override", "private", "protected", "public", "readonly", "return", "satisfies", "set", "static", "super", "switch", "this", "throw", "true", "try", "type", "typeof", "undefined", "unknown", "var", "void", "while", "yield"], StringComparer.Ordinal),
        ["sql"] = new(["SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "ALTER", "DROP", "TABLE", "INDEX", "VIEW", "DATABASE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "AS", "DISTINCT", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC", "LIMIT", "OFFSET", "UNION", "ALL", "AND", "OR", "NOT", "IN", "IS", "NULL", "LIKE", "BETWEEN", "EXISTS", "CASE", "WHEN", "THEN", "ELSE", "END", "PRIMARY", "FOREIGN", "KEY", "REFERENCES", "CONSTRAINT", "DEFAULT", "CHECK", "UNIQUE", "BEGIN", "COMMIT", "ROLLBACK", "TRANSACTION", "WITH", "OVER", "PARTITION"], StringComparer.OrdinalIgnoreCase),
        ["bash"] = new(["if", "then", "else", "elif", "fi", "for", "while", "until", "do", "done", "case", "esac", "in", "function", "return", "exit", "break", "continue", "export", "local", "readonly", "unset", "shift", "source", "echo", "printf", "cd", "pwd", "ls", "grep", "sed", "awk", "find", "chmod", "chown", "mkdir", "rm", "cp", "mv", "cat", "true", "false"], StringComparer.Ordinal),
        ["powershell"] = new(["if", "elseif", "else", "switch", "for", "foreach", "while", "do", "until", "break", "continue", "return", "function", "filter", "param", "begin", "process", "end", "try", "catch", "finally", "throw", "trap", "class", "enum", "using", "in", "and", "or", "not", "$true", "$false", "$null"], StringComparer.OrdinalIgnoreCase),
        ["matlab"] = new(["break", "case", "catch", "classdef", "continue", "else", "elseif", "end", "for", "function", "global", "if", "otherwise", "parfor", "persistent", "return", "spmd", "switch", "try", "while", "true", "false"], StringComparer.Ordinal),
        ["r"] = new(["if", "else", "repeat", "while", "function", "for", "in", "next", "break", "TRUE", "FALSE", "NULL", "Inf", "NaN", "NA", "library", "require", "return"], StringComparer.Ordinal)
    };

    private static readonly Dictionary<string, HashSet<string>> Types = new(StringComparer.Ordinal)
    {
        ["c"] = new(["void", "char", "short", "int", "long", "float", "double", "signed", "unsigned", "bool", "size_t", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t", "uint32_t", "uint64_t", "FILE", "NULL"], StringComparer.Ordinal),
        ["cpp"] = new(["void", "bool", "char", "wchar_t", "char8_t", "char16_t", "char32_t", "short", "int", "long", "float", "double", "signed", "unsigned", "size_t", "string", "vector", "map", "unordered_map", "set", "pair", "tuple", "optional", "shared_ptr", "unique_ptr", "std"], StringComparer.Ordinal),
        ["csharp"] = new(["void", "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "long", "ulong", "short", "ushort", "nint", "nuint", "object", "string", "dynamic", "Task", "List", "Dictionary", "HashSet", "Console", "Math", "Guid", "DateTime", "TimeSpan", "Exception"], StringComparer.Ordinal),
        ["python"] = new(["int", "float", "str", "bool", "list", "dict", "set", "tuple", "bytes", "object", "type", "print", "len", "range", "enumerate", "zip", "map", "filter", "sum", "min", "max", "abs", "open", "isinstance", "super", "self"], StringComparer.Ordinal),
        ["java"] = new(["void", "boolean", "byte", "char", "short", "int", "long", "float", "double", "String", "Object", "Integer", "Long", "Double", "Boolean", "List", "ArrayList", "Map", "HashMap", "Set", "System", "Math", "Exception"], StringComparer.Ordinal),
        ["javascript"] = new(["Array", "Object", "String", "Number", "Boolean", "Symbol", "BigInt", "Map", "Set", "Promise", "Date", "RegExp", "Error", "JSON", "Math", "console", "window", "document"], StringComparer.Ordinal),
        ["typescript"] = new(["string", "number", "boolean", "symbol", "bigint", "object", "Array", "Object", "String", "Number", "Boolean", "Map", "Set", "Promise", "Record", "Partial", "Required", "Readonly", "Pick", "Omit", "Date", "RegExp", "Error", "JSON", "Math", "console"], StringComparer.Ordinal),
        ["sql"] = new(["INT", "INTEGER", "BIGINT", "SMALLINT", "TINYINT", "DECIMAL", "NUMERIC", "FLOAT", "REAL", "DOUBLE", "VARCHAR", "NVARCHAR", "CHAR", "TEXT", "BLOB", "DATE", "TIME", "DATETIME", "TIMESTAMP", "BOOLEAN", "BOOL", "JSON", "COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE"], StringComparer.OrdinalIgnoreCase),
        ["matlab"] = new(["zeros", "ones", "eye", "linspace", "plot", "figure", "disp", "fprintf", "size", "length", "sum", "mean", "std", "abs", "sqrt", "sin", "cos", "exp", "log", "inv", "det", "eig", "pi", "inf", "nan"], StringComparer.Ordinal),
        ["r"] = new(["c", "list", "matrix", "data.frame", "factor", "vector", "numeric", "character", "logical", "integer", "print", "cat", "summary", "mean", "sd", "sum", "length", "nrow", "ncol", "seq", "rep", "plot", "ggplot"], StringComparer.Ordinal)
    };

    internal static (string Id, string DisplayName) NormalizeLanguage(string? rawInfo)
    {
        if (string.IsNullOrWhiteSpace(rawInfo))
        {
            return ("text", Loc.Get("Str_Common_PlainText"));
        }

        string token = rawInfo.Trim();
        int space = token.IndexOfAny([' ', '\t', '{', ',']);
        if (space > 0)
        {
            token = token[..space];
        }

        if (LanguageAliases.TryGetValue(token, out var info))
        {
            return info.Id == "text"
                ? ("text", Loc.Get("Str_Common_PlainText"))
                : info;
        }

        return ("text", Loc.Get("Str_Common_PlainText"));
    }

    internal static CodeToken[][] HighlightLines(string? rawLanguage, string code)
    {
        var (lang, _) = NormalizeLanguage(rawLanguage);
        string normalized = code.Replace("\r\n", "\n").Replace('\r', '\n');
        var key = (lang, normalized);
        if (Cache.TryGet(key, out var cached))
        {
            return cached;
        }

        CodeToken[][] result;
        try
        {
            string[] lines = normalized.Split('\n');
            result = lang switch
            {
                "text" => lines.Select(l => l.Length == 0 ? Array.Empty<CodeToken>() : [new CodeToken(CodeTokenKind.Plain, l)]).ToArray(),
                "json" => TokenizeJson(lines, allowComments: false),
                "jsonc" => TokenizeJson(lines, allowComments: true),
                "yaml" => TokenizeYaml(lines),
                "html" or "xml" => TokenizeMarkup(lines),
                "css" => TokenizeCss(lines),
                _ => TokenizeGeneral(lang, lines)
            };
        }
        catch
        {
            string[] lines = normalized.Split('\n');
            result = lines.Select(l => l.Length == 0 ? Array.Empty<CodeToken>() : [new CodeToken(CodeTokenKind.Plain, l)]).ToArray();
        }

        Cache.Set(key, result);
        return result;
    }

    private static CodeToken[][] TokenizeGeneral(string lang, string[] lines)
    {
        var kw = Keywords.GetValueOrDefault(lang);
        var ty = Types.GetValueOrDefault(lang);
        bool hashComment = lang is "python" or "bash" or "powershell" or "r";
        bool slashComment = lang is "c" or "cpp" or "csharp" or "java" or "javascript" or "typescript";
        bool dashComment = lang is "sql";
        bool percentComment = lang is "matlab";
        bool blockSlashComment = slashComment || lang is "sql";
        bool blockPsComment = lang is "powershell";
        bool blockMatlabComment = lang is "matlab";
        bool tripleQuote = lang is "python";
        bool backtickString = lang is "javascript" or "typescript" or "bash";
        bool multilineTemplateString = lang is "javascript" or "typescript";
        bool csharpVerbatim = lang is "csharp";
        bool cPreprocessor = lang is "c" or "cpp";
        bool dollarVar = lang is "bash" or "powershell";

        bool inBlockComment = false;
        char inTripleQuote = '\0';
        bool inTemplateString = false;
        bool inVerbatimString = false;
        var result = new CodeToken[lines.Length][];

        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string line = lines[lineIdx];
            if (line.Length == 0)
            {
                result[lineIdx] = [];
                continue;
            }

            var tokens = new List<CodeToken>();
            int i = 0;
            int n = line.Length;

            while (i < n)
            {
                if (inBlockComment)
                {
                    string endMarker = blockPsComment ? "#>" : blockMatlabComment ? "%}" : "*/";
                    int endIdx = line.IndexOf(endMarker, i, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..(endIdx + endMarker.Length)]);
                        i = endIdx + endMarker.Length;
                        inBlockComment = false;
                    }
                    continue;
                }

                if (inTripleQuote != '\0')
                {
                    string q3 = new string(inTripleQuote, 3);
                    int endIdx = line.IndexOf(q3, i, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.String, line[i..]);
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.String, line[i..(endIdx + 3)]);
                        i = endIdx + 3;
                        inTripleQuote = '\0';
                    }
                    continue;
                }

                if (inTemplateString)
                {
                    int start = i;
                    while (i < n)
                    {
                        if (line[i] == '\\' && i + 1 < n)
                        {
                            i += 2;
                            continue;
                        }
                        if (line[i] == '`')
                        {
                            i++;
                            inTemplateString = false;
                            break;
                        }
                        i++;
                    }
                    AddToken(tokens, CodeTokenKind.String, line[start..i]);
                    continue;
                }

                if (inVerbatimString)
                {
                    int start = i;
                    while (i < n)
                    {
                        if (line[i] == '"')
                        {
                            if (i + 1 < n && line[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            inVerbatimString = false;
                            break;
                        }
                        i++;
                    }
                    AddToken(tokens, CodeTokenKind.String, line[start..i]);
                    continue;
                }

                char c = line[i];

                // Block comment starts
                if (blockSlashComment && c == '/' && i + 1 < n && line[i + 1] == '*')
                {
                    int endIdx = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                        inBlockComment = true;
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..(endIdx + 2)]);
                        i = endIdx + 2;
                    }
                    continue;
                }
                if (blockPsComment && c == '<' && i + 1 < n && line[i + 1] == '#')
                {
                    int endIdx = line.IndexOf("#>", i + 2, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                        inBlockComment = true;
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..(endIdx + 2)]);
                        i = endIdx + 2;
                    }
                    continue;
                }
                if (blockMatlabComment && c == '%' && i + 1 < n && line[i + 1] == '{' &&
                    line.AsSpan().Trim().SequenceEqual("%{".AsSpan()))
                {
                    AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                    inBlockComment = true;
                    i = n;
                    continue;
                }

                // Single-line comments
                if ((slashComment && c == '/' && i + 1 < n && line[i + 1] == '/') ||
                    (dashComment && c == '-' && i + 1 < n && line[i + 1] == '-') ||
                    (hashComment && c == '#') ||
                    (percentComment && c == '%'))
                {
                    AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                    break;
                }

                // C/C++ preprocessor directives
                if (cPreprocessor && c == '#')
                {
                    int start = i++;
                    while (i < n && char.IsAsciiLetter(line[i])) i++;
                    AddToken(tokens, CodeTokenKind.Keyword, line[start..i]);
                    continue;
                }

                // Python triple quotes
                if (tripleQuote && (c == '"' || c == '\'') && i + 2 < n && line[i + 1] == c && line[i + 2] == c)
                {
                    string q3 = new string(c, 3);
                    int endIdx = line.IndexOf(q3, i + 3, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.String, line[i..]);
                        inTripleQuote = c;
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.String, line[i..(endIdx + 3)]);
                        i = endIdx + 3;
                    }
                    continue;
                }

                // C# verbatim strings (@"...", $@"...", @$"...")
                if (csharpVerbatim &&
                    ((c == '@' && i + 1 < n && line[i + 1] == '"') ||
                     (c == '$' && i + 2 < n && line[i + 1] == '@' && line[i + 2] == '"') ||
                     (c == '@' && i + 2 < n && line[i + 1] == '$' && line[i + 2] == '"')))
                {
                    int start = i;
                    i += c == '@' && line[i + 1] == '"' ? 2 : 3;
                    bool closed = false;
                    while (i < n)
                    {
                        if (line[i] == '"')
                        {
                            if (i + 1 < n && line[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    if (!closed)
                    {
                        inVerbatimString = true;
                    }
                    AddToken(tokens, CodeTokenKind.String, line[start..i]);
                    continue;
                }

                // Strings
                if (c == '"' || c == '\'' || (backtickString && c == '`'))
                {
                    // In MATLAB, single quote after identifier/number/closing bracket is transpose, not string
                    if (lang == "matlab" && c == '\'' && i > 0 && (char.IsAsciiLetterOrDigit(line[i - 1]) || line[i - 1] is ')' or ']'))
                    {
                        AddToken(tokens, CodeTokenKind.Operator, "'");
                        i++;
                        continue;
                    }

                    int start = i++;
                    bool closed = false;
                    char escapeChar = lang switch
                    {
                        "powershell" => c == '"' ? '`' : '\0',
                        "sql" => '\0',
                        _ => '\\'
                    };
                    bool doubledQuoteEscape = (lang == "powershell" && c == '\'') || lang == "sql";
                    while (i < n)
                    {
                        if (escapeChar != '\0' && line[i] == escapeChar && i + 1 < n)
                        {
                            i += 2;
                            continue;
                        }
                        if (line[i] == c)
                        {
                            if (doubledQuoteEscape && i + 1 < n && line[i + 1] == c)
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    if (!closed && multilineTemplateString && c == '`')
                    {
                        inTemplateString = true;
                    }
                    AddToken(tokens, CodeTokenKind.String, line[start..i]);
                    continue;
                }

                // Bash / PowerShell variables ($var, ${var})
                if (dollarVar && c == '$' && i + 1 < n && (char.IsAsciiLetter(line[i + 1]) || line[i + 1] is '_' or '{'))
                {
                    int start = i++;
                    if (line[i] == '{')
                    {
                        while (i < n && line[i] != '}') i++;
                        if (i < n) i++;
                    }
                    else
                    {
                        while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_')) i++;
                    }
                    string word = line[start..i];
                    var kind = kw is not null && kw.Contains(word) ? CodeTokenKind.Keyword : CodeTokenKind.Property;
                    AddToken(tokens, kind, word);
                    continue;
                }

                // Numbers
                if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < n && char.IsAsciiDigit(line[i + 1])))
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '_' or 'x' or 'X'))
                    {
                        i++;
                    }
                    AddToken(tokens, CodeTokenKind.Number, line[start..i]);
                    continue;
                }

                // Identifiers, keywords, types, function calls
                if (char.IsAsciiLetter(c) || c == '_')
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_' || (lang == "powershell" && line[i] == '-')))
                    {
                        i++;
                    }
                    string word = line[start..i];
                    if (kw is not null && kw.Contains(word))
                    {
                        AddToken(tokens, CodeTokenKind.Keyword, word);
                    }
                    else if (ty is not null && ty.Contains(word))
                    {
                        AddToken(tokens, CodeTokenKind.Type, word);
                    }
                    else
                    {
                        int peek = i;
                        while (peek < n && line[peek] == ' ') peek++;
                        if (peek < n && line[peek] == '(')
                        {
                            AddToken(tokens, CodeTokenKind.Function, word);
                        }
                        else
                        {
                            AddToken(tokens, CodeTokenKind.Plain, word);
                        }
                    }
                    continue;
                }

                // Operators
                if ("+-*/%=!<>&|^~?:".IndexOf(c) >= 0)
                {
                    int start = i++;
                    while (i < n && "+-*/%=!<>&|^~?:".IndexOf(line[i]) >= 0 && i - start < 3)
                    {
                        i++;
                    }
                    AddToken(tokens, CodeTokenKind.Operator, line[start..i]);
                    continue;
                }

                // Plain / whitespace / punctuation
                int plainStart = i++;
                while (i < n && char.IsWhiteSpace(line[i]) && char.IsWhiteSpace(c)) i++;
                AddToken(tokens, CodeTokenKind.Plain, line[plainStart..i]);
            }

            result[lineIdx] = tokens.ToArray();
        }

        return result;
    }

    private static CodeToken[][] TokenizeJson(string[] lines, bool allowComments)
    {
        bool inBlockComment = false;
        var result = new CodeToken[lines.Length][];
        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string line = lines[lineIdx];
            var tokens = new List<CodeToken>();
            int i = 0, n = line.Length;
            while (i < n)
            {
                if (allowComments && inBlockComment)
                {
                    int endIdx = line.IndexOf("*/", i, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..(endIdx + 2)]);
                        i = endIdx + 2;
                        inBlockComment = false;
                    }
                    continue;
                }

                char c = line[i];
                if (allowComments && c == '/' && i + 1 < n && line[i + 1] == '/')
                {
                    AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                    break;
                }
                if (allowComments && c == '/' && i + 1 < n && line[i + 1] == '*')
                {
                    int endIdx = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                        inBlockComment = true;
                        i = n;
                    }
                    else
                    {
                        AddToken(tokens, CodeTokenKind.Comment, line[i..(endIdx + 2)]);
                        i = endIdx + 2;
                    }
                    continue;
                }
                if (c == '"')
                {
                    int start = i++;
                    while (i < n)
                    {
                        if (line[i] == '\\' && i + 1 < n) { i += 2; continue; }
                        if (line[i] == '"') { i++; break; }
                        i++;
                    }
                    int peek = i;
                    while (peek < n && char.IsWhiteSpace(line[peek])) peek++;
                    var kind = peek < n && line[peek] == ':' ? CodeTokenKind.Property : CodeTokenKind.String;
                    AddToken(tokens, kind, line[start..i]);
                }
                else if (c == '-' || char.IsAsciiDigit(c))
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiDigit(line[i]) || line[i] is '.' or 'e' or 'E' or '+' or '-')) i++;
                    AddToken(tokens, CodeTokenKind.Number, line[start..i]);
                }
                else if (char.IsAsciiLetter(c))
                {
                    int start = i++;
                    while (i < n && char.IsAsciiLetter(line[i])) i++;
                    string w = line[start..i];
                    var kind = w is "true" or "false" or "null" ? CodeTokenKind.Keyword : CodeTokenKind.Plain;
                    AddToken(tokens, kind, w);
                }
                else
                {
                    AddToken(tokens, CodeTokenKind.Plain, line[i].ToString());
                    i++;
                }
            }
            result[lineIdx] = tokens.ToArray();
        }
        return result;
    }

    private static CodeToken[][] TokenizeYaml(string[] lines)
    {
        var result = new CodeToken[lines.Length][];
        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string line = lines[lineIdx];
            var tokens = new List<CodeToken>();
            int i = 0, n = line.Length;

            // Leading spaces & list dash
            while (i < n && line[i] == ' ') i++;
            if (i > 0) AddToken(tokens, CodeTokenKind.Plain, line[..i]);

            if (i < n && line[i] == '#')
            {
                AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                result[lineIdx] = tokens.ToArray();
                continue;
            }

            if (i + 1 < n && line[i] == '-' && line[i + 1] == ' ')
            {
                AddToken(tokens, CodeTokenKind.Operator, "- ");
                i += 2;
            }

            // Key: value
            int colon = line.IndexOf(':', i);
            if (colon > i && (colon + 1 == n || line[colon + 1] == ' '))
            {
                AddToken(tokens, CodeTokenKind.Property, line[i..colon]);
                AddToken(tokens, CodeTokenKind.Operator, ":");
                i = colon + 1;
            }

            while (i < n)
            {
                char c = line[i];
                if (c == '#' && (i == 0 || line[i - 1] == ' '))
                {
                    AddToken(tokens, CodeTokenKind.Comment, line[i..]);
                    break;
                }
                if (c is '"' or '\'')
                {
                    int start = i++;
                    while (i < n && line[i] != c)
                    {
                        if (line[i] == '\\' && i + 1 < n) i += 2;
                        else i++;
                    }
                    if (i < n) i++;
                    AddToken(tokens, CodeTokenKind.String, line[start..i]);
                }
                else if (char.IsAsciiDigit(c))
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiDigit(line[i]) || line[i] == '.')) i++;
                    AddToken(tokens, CodeTokenKind.Number, line[start..i]);
                }
                else if (char.IsAsciiLetter(c))
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '_' or '-')) i++;
                    string w = line[start..i];
                    var kind = w is "true" or "false" or "null" or "yes" or "no" ? CodeTokenKind.Keyword : CodeTokenKind.Plain;
                    AddToken(tokens, kind, w);
                }
                else
                {
                    AddToken(tokens, CodeTokenKind.Plain, line[i].ToString());
                    i++;
                }
            }
            result[lineIdx] = tokens.ToArray();
        }
        return result;
    }

    private static CodeToken[][] TokenizeMarkup(string[] lines)
    {
        bool inComment = false;
        var result = new CodeToken[lines.Length][];
        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string line = lines[lineIdx];
            var tokens = new List<CodeToken>();
            int i = 0, n = line.Length;
            while (i < n)
            {
                if (inComment)
                {
                    int end = line.IndexOf("-->", i, StringComparison.Ordinal);
                    if (end < 0) { AddToken(tokens, CodeTokenKind.Comment, line[i..]); break; }
                    AddToken(tokens, CodeTokenKind.Comment, line[i..(end + 3)]);
                    i = end + 3;
                    inComment = false;
                    continue;
                }
                if (line.AsSpan(i).StartsWith("<!--".AsSpan()))
                {
                    int end = line.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (end < 0) { AddToken(tokens, CodeTokenKind.Comment, line[i..]); inComment = true; break; }
                    AddToken(tokens, CodeTokenKind.Comment, line[i..(end + 3)]);
                    i = end + 3;
                    continue;
                }
                if (line[i] == '<')
                {
                    int start = i++;
                    if (i < n && line[i] is '/' or '!' or '?') i++;
                    AddToken(tokens, CodeTokenKind.Operator, line[start..i]);
                    int tagStart = i;
                    while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '-' or '_' or ':')) i++;
                    if (i > tagStart) AddToken(tokens, CodeTokenKind.Keyword, line[tagStart..i]);

                    // Attributes until '>'
                    while (i < n && line[i] != '>')
                    {
                        if (line[i] is '"' or '\'')
                        {
                            char q = line[i];
                            int sStart = i++;
                            while (i < n && line[i] != q) i++;
                            if (i < n) i++;
                            AddToken(tokens, CodeTokenKind.String, line[sStart..i]);
                        }
                        else if (char.IsAsciiLetter(line[i]))
                        {
                            int aStart = i++;
                            while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '-' or '_' or ':')) i++;
                            AddToken(tokens, CodeTokenKind.Property, line[aStart..i]);
                        }
                        else
                        {
                            AddToken(tokens, CodeTokenKind.Operator, line[i].ToString());
                            i++;
                        }
                    }
                    if (i < n && line[i] == '>')
                    {
                        AddToken(tokens, CodeTokenKind.Operator, ">");
                        i++;
                    }
                }
                else
                {
                    int start = i++;
                    while (i < n && line[i] != '<') i++;
                    AddToken(tokens, CodeTokenKind.Plain, line[start..i]);
                }
            }
            result[lineIdx] = tokens.ToArray();
        }
        return result;
    }

    private static CodeToken[][] TokenizeCss(string[] lines)
    {
        bool inComment = false;
        var result = new CodeToken[lines.Length][];
        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string line = lines[lineIdx];
            var tokens = new List<CodeToken>();
            int i = 0, n = line.Length;
            while (i < n)
            {
                if (inComment)
                {
                    int end = line.IndexOf("*/", i, StringComparison.Ordinal);
                    if (end < 0) { AddToken(tokens, CodeTokenKind.Comment, line[i..]); break; }
                    AddToken(tokens, CodeTokenKind.Comment, line[i..(end + 2)]);
                    i = end + 2;
                    inComment = false;
                    continue;
                }
                if (line[i] == '/' && i + 1 < n && line[i + 1] == '*')
                {
                    int end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0) { AddToken(tokens, CodeTokenKind.Comment, line[i..]); inComment = true; break; }
                    AddToken(tokens, CodeTokenKind.Comment, line[i..(end + 2)]);
                    i = end + 2;
                    continue;
                }
                if (line[i] is '"' or '\'')
                {
                    char q = line[i];
                    int start = i++;
                    while (i < n && line[i] != q) i++;
                    if (i < n) i++;
                    AddToken(tokens, CodeTokenKind.String, line[start..i]);
                }
                else if (line[i] == '#' && i + 1 < n && char.IsAsciiHexDigit(line[i + 1]))
                {
                    int start = i++;
                    while (i < n && char.IsAsciiHexDigit(line[i])) i++;
                    AddToken(tokens, CodeTokenKind.Number, line[start..i]);
                }
                else if (char.IsAsciiDigit(line[i]))
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '%')) i++;
                    AddToken(tokens, CodeTokenKind.Number, line[start..i]);
                }
                else if (char.IsAsciiLetter(line[i]) || line[i] is '@' or '.' or '-')
                {
                    int start = i++;
                    while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '-' or '_')) i++;
                    string w = line[start..i];
                    int peek = i;
                    while (peek < n && line[peek] == ' ') peek++;
                    var kind = w.StartsWith('@') ? CodeTokenKind.Keyword
                        : peek < n && line[peek] == ':' ? CodeTokenKind.Property
                        : w.StartsWith('.') ? CodeTokenKind.Type
                        : CodeTokenKind.Plain;
                    AddToken(tokens, kind, w);
                }
                else
                {
                    AddToken(tokens, CodeTokenKind.Plain, line[i].ToString());
                    i++;
                }
            }
            result[lineIdx] = tokens.ToArray();
        }
        return result;
    }

    private static void AddToken(List<CodeToken> tokens, CodeTokenKind kind, string text)
    {
        if (text.Length == 0) return;
        if (tokens.Count > 0 && tokens[^1].Kind == kind)
        {
            tokens[^1] = new CodeToken(kind, tokens[^1].Text + text);
        }
        else
        {
            tokens.Add(new CodeToken(kind, text));
        }
    }
}
