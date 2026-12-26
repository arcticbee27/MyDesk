using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MyDesk;

internal static class LatexMathRenderer
{
    private static readonly FontFamily MathFont = new("Cambria Math, Segoe UI Symbol, Times New Roman, Microsoft YaHei UI");
    private static readonly FontFamily TextFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    private const int MaxAstCacheSize = 640;
    private static readonly BoundedLruCache<string, ParseResult> AstCache = new(MaxAstCacheSize, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> GreekAndSymbols = new(StringComparer.Ordinal)
    {
        // Lowercase Greek
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ",
        ["epsilon"] = "ϵ", ["varepsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η",
        ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ",
        ["omicron"] = "ο", ["pi"] = "π", ["varpi"] = "ϖ", ["rho"] = "ρ",
        ["varrho"] = "ϱ", ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ",
        ["upsilon"] = "υ", ["phi"] = "ϕ", ["varphi"] = "φ", ["chi"] = "χ",
        ["psi"] = "ψ", ["omega"] = "ω",
        // Uppercase Greek
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ",
        ["Xi"] = "Ξ", ["Pi"] = "Π", ["Sigma"] = "Σ", ["Upsilon"] = "Υ",
        ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        // Relations & comparisons
        ["le"] = "≤", ["leq"] = "≤", ["leqslant"] = "⩽",
        ["ge"] = "≥", ["geq"] = "≥", ["geqslant"] = "⩾",
        ["ne"] = "≠", ["neq"] = "≠", ["approx"] = "≈", ["equiv"] = "≡",
        ["sim"] = "∼", ["simeq"] = "≃", ["cong"] = "≅", ["propto"] = "∝",
        ["ll"] = "≪", ["gg"] = "≫", ["doteq"] = "≐", ["asymp"] = "≍",
        ["in"] = "∈", ["notin"] = "∉", ["ni"] = "∋",
        ["subset"] = "⊂", ["subseteq"] = "⊆", ["supset"] = "⊃", ["supseteq"] = "⊇",
        ["nsubseteq"] = "⊈", ["nsupseteq"] = "⊉", ["subsetneq"] = "⊊",
        ["cup"] = "∪", ["cap"] = "∩", ["setminus"] = "∖", ["emptyset"] = "∅", ["varnothing"] = "∅",
        ["prec"] = "≺", ["succ"] = "≻", ["preceq"] = "⪯", ["succeq"] = "⪰",
        ["mid"] = "∣", ["nmid"] = "∤", ["parallel"] = "∥", ["perp"] = "⊥",
        // Operators
        ["pm"] = "±", ["mp"] = "∓", ["times"] = "×", ["div"] = "÷",
        ["cdot"] = "·", ["cdots"] = "⋯", ["ldots"] = "…", ["dots"] = "…",
        ["vdots"] = "⋮", ["ddots"] = "⋱", ["ast"] = "∗", ["star"] = "⋆",
        ["circ"] = "∘", ["bullet"] = "•", ["oplus"] = "⊕", ["ominus"] = "⊖",
        ["otimes"] = "⊗", ["oslash"] = "⊘", ["odot"] = "⊙", ["dagger"] = "†", ["ddagger"] = "‡",
        ["cupdot"] = "⊍", ["uplus"] = "⊎", ["sqcap"] = "⊓", ["sqcup"] = "⊔",
        // Arrows
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["gets"] = "←",
        ["leftrightarrow"] = "↔", ["Rightarrow"] = "⇒", ["Leftarrow"] = "⇐",
        ["Leftrightarrow"] = "⇔", ["implies"] = "⟹", ["impliedby"] = "⟸", ["iff"] = "⟺",
        ["longrightarrow"] = "⟶", ["longleftarrow"] = "⟵", ["longleftrightarrow"] = "⟷",
        ["Longrightarrow"] = "⟹", ["Longleftarrow"] = "⟸", ["Longleftrightarrow"] = "⟺",
        ["mapsto"] = "↦", ["longmapsto"] = "⟼",
        ["uparrow"] = "↑", ["downarrow"] = "↓", ["updownarrow"] = "↕",
        ["Uparrow"] = "⇑", ["Downarrow"] = "⇓", ["Updownarrow"] = "⇕",
        ["nearrow"] = "↗", ["searrow"] = "↘", ["swarrow"] = "↙", ["nwarrow"] = "↖",
        ["rightharpoonup"] = "⇀", ["rightharpoondown"] = "⇁", ["leftharpoonup"] = "↼",
        ["rightleftharpoons"] = "⇌",
        // Logic
        ["forall"] = "∀", ["exists"] = "∃", ["nexists"] = "∄",
        ["neg"] = "¬", ["lnot"] = "¬", ["land"] = "∧", ["wedge"] = "∧",
        ["lor"] = "∨", ["vee"] = "∨", ["top"] = "⊤", ["bot"] = "⊥",
        ["vdash"] = "⊢", ["dashv"] = "⊣", ["models"] = "⊨",
        ["therefore"] = "∴", ["because"] = "∵", ["qed"] = "∎",
        // Misc math
        ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["hbar"] = "ℏ",
        ["ell"] = "ℓ", ["wp"] = "℘", ["Re"] = "ℜ", ["Im"] = "ℑ", ["aleph"] = "ℵ",
        ["angle"] = "∠", ["measuredangle"] = "∡", ["triangle"] = "△", ["square"] = "□",
        ["diamond"] = "◇", ["prime"] = "′", ["degree"] = "°", ["circ"] = "∘",
        ["surd"] = "√", ["flat"] = "♭", ["natural"] = "♮", ["sharp"] = "♯",
        // Delimiters
        ["langle"] = "⟨", ["rangle"] = "⟩",
        ["lfloor"] = "⌊", ["rfloor"] = "⌋",
        ["lceil"] = "⌈", ["rceil"] = "⌉",
        ["lbrace"] = "{", ["rbrace"] = "}",
        ["lvert"] = "|", ["rvert"] = "|",
        ["lVert"] = "‖", ["rVert"] = "‖", ["Vert"] = "‖", ["|"] = "‖",
        ["backslash"] = "\\",
        // Escaped chars
        ["{"] = "{", ["}"] = "}", ["%"] = "%", ["$"] = "$", ["&"] = "&", ["#"] = "#", ["_"] = "_"
    };

    private static readonly Dictionary<string, (string Symbol, bool LimitsAboveBelow)> BigOperators = new(StringComparer.Ordinal)
    {
        ["sum"] = ("∑", true),
        ["prod"] = ("∏", true),
        ["coprod"] = ("∐", true),
        ["int"] = ("∫", false),
        ["iint"] = ("∬", false),
        ["iiint"] = ("∭", false),
        ["oint"] = ("∮", false),
        ["bigcup"] = ("⋃", true),
        ["bigcap"] = ("⋂", true),
        ["bigoplus"] = ("⨁", true),
        ["bigotimes"] = ("⨂", true),
        ["bigvee"] = ("⋁", true),
        ["bigwedge"] = ("⋀", true),
        ["biguplus"] = ("⨄", true),
        ["bigsqcup"] = ("⨆", true)
    };

    private static readonly HashSet<string> NamedFunctions = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "cot", "sec", "csc",
        "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp", "arg", "deg", "det", "dim", "gcd", "hom",
        "ker", "Pr", "mod", "bmod", "pmod", "sgn", "rank", "tr", "span"
    };

    private static readonly HashSet<string> LimitFunctions = new(StringComparer.Ordinal)
    {
        "lim", "limsup", "liminf", "sup", "inf", "max", "min", "argmax", "argmin"
    };

    private static readonly Dictionary<string, string> BlackboardMap = new(StringComparer.Ordinal)
    {
        ["A"] = "𝔸", ["B"] = "𝔹", ["C"] = "ℂ", ["D"] = "𝔻", ["E"] = "𝔼", ["F"] = "𝔽",
        ["G"] = "𝔾", ["H"] = "ℍ", ["I"] = "𝕀", ["J"] = "𝕁", ["K"] = "𝕂", ["L"] = "𝕃",
        ["M"] = "𝕄", ["N"] = "ℕ", ["O"] = "𝕆", ["P"] = "ℙ", ["Q"] = "ℚ", ["R"] = "ℝ",
        ["S"] = "𝕊", ["T"] = "𝕋", ["U"] = "𝕌", ["V"] = "𝕍", ["W"] = "𝕎", ["X"] = "𝕏",
        ["Y"] = "𝕐", ["Z"] = "ℤ"
    };

    internal static FrameworkElement RenderInline(string latex, double baseFontSize = 17, Action<string>? onCopied = null)
    {
        return BuildClickableWrapper(latex, isDisplay: false, baseFontSize, onCopied);
    }

    internal static FrameworkElement RenderDisplay(string latex, double baseFontSize = 18, Action<string>? onCopied = null)
    {
        var content = BuildClickableWrapper(latex, isDisplay: true, baseFontSize, onCopied);
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Margin = new Thickness(0, 6, 0, 10),
            Content = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { content }
            }
        };
        scroller.PreviewMouseWheel += ForwardMouseWheelToParent;
        return scroller;
    }

    internal static bool TryValidate(string latex, out string? error)
    {
        var result = ParseCached(latex);
        error = result.Error;
        return result.Error is null;
    }

    private static FrameworkElement BuildClickableWrapper(
        string latex,
        bool isDisplay,
        double baseFontSize,
        Action<string>? onCopied)
    {
        string trimmed = latex.Trim();
        var parsed = ParseCached(trimmed);

        FrameworkElement visual;
        bool hasError = parsed.Error is not null || parsed.Root is null;
        if (hasError)
        {
            visual = BuildErrorVisual(trimmed, parsed.Error ?? Loc.Get("Str_Math_ParseFailed"), isDisplay);
        }
        else
        {
            try
            {
                visual = RenderNode(parsed.Root!, baseFontSize, isDisplay, TextStyle.MathItalic);
            }
            catch (Exception ex)
            {
                hasError = true;
                visual = BuildErrorVisual(trimmed, ex.Message, isDisplay);
            }
        }

        string defaultTooltip = hasError ? Loc.Get("Str_Math_ClickCopyRaw") : Loc.Get("Str_Math_ClickCopy");
        var container = new Border
        {
            Child = visual,
            CornerRadius = new CornerRadius(4),
            Padding = isDisplay ? new Thickness(10, 6, 10, 6) : new Thickness(2, 0, 2, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = defaultTooltip,
            VerticalAlignment = VerticalAlignment.Center
        };

        container.MouseEnter += (_, _) =>
        {
            if (!hasError)
            {
                container.SetResourceReference(Border.BackgroundProperty, "ControlHover");
            }
        };
        container.MouseLeave += (_, _) =>
        {
            if (!hasError)
            {
                container.Background = Brushes.Transparent;
            }
        };
        container.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try
            {
                Clipboard.SetText(trimmed);
                onCopied?.Invoke(trimmed);
                container.ToolTip = Loc.Get("Str_Math_CopiedTooltip");
                var timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1.5)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    container.ToolTip = hasError ? Loc.Get("Str_Math_ClickCopyRaw") : Loc.Get("Str_Math_ClickCopy");
                };
                timer.Start();
            }
            catch (ExternalException)
            {
            }
        };

        return container;
    }

    private static FrameworkElement BuildErrorVisual(string latex, string error, bool isDisplay)
    {
        var panel = new StackPanel
        {
            Orientation = isDisplay ? Orientation.Vertical : Orientation.Horizontal
        };

        var code = new TextBlock
        {
            Text = isDisplay ? $"$${latex}$$" : $"${latex}$",
            FontFamily = MonoFont,
            FontSize = 14,
            TextWrapping = isDisplay ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        code.SetResourceReference(TextBlock.ForegroundProperty, "Error");
        panel.Children.Add(code);

        if (isDisplay)
        {
            var errText = new TextBlock
            {
                Text = Loc.Format("Str_Math_SyntaxErrorFormat", error),
                FontFamily = TextFont,
                FontSize = 12,
                Margin = new Thickness(0, 3, 0, 0)
            };
            errText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(errText);
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = isDisplay ? new Thickness(10, 6, 10, 6) : new Thickness(4, 1, 4, 1),
            Child = panel
        };
        border.SetResourceReference(Border.BackgroundProperty, "MathErrorBg");
        border.SetResourceReference(Border.BorderBrushProperty, "MathErrorBorder");
        return border;
    }

    private static void ForwardMouseWheelToParent(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject dep)
        {
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Shift && sender is ScrollViewer sv && sv.ScrollableWidth > 0.5)
        {
            sv.ScrollToHorizontalOffset(Math.Clamp(sv.HorizontalOffset - (e.Delta / 120.0) * 64.0, 0, sv.ScrollableWidth));
            e.Handled = true;
            return;
        }

        DependencyObject? current = dep;
        UIElement? ancestor = null;
        while (current is not null)
        {
            DependencyObject? parent = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : current is ContentElement ce
                    ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce)
                    : LogicalTreeHelper.GetParent(current);
            if (parent is UIElement ui)
            {
                ancestor = ui;
                break;
            }
            current = parent;
        }

        if (ancestor is null)
        {
            return;
        }

        e.Handled = true;
        var routed = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };
        ancestor.RaiseEvent(routed);
    }

    // ==================== AST & Parser ====================

    private enum TextStyle
    {
        MathItalic,
        Upright,
        Bold,
        Text,
        Mono,
        Blackboard
    }

    private abstract record MathNode;
    private sealed record SeqNode(List<MathNode> Items) : MathNode;
    private sealed record SymbolNode(string Text, bool ForceUpright = false, bool IsOperator = false, bool IsRelation = false) : MathNode;
    private sealed record SpaceNode(double EmWidth) : MathNode;
    private sealed record BigOpNode(string Symbol, bool LimitsAboveBelow, bool IsWord = false) : MathNode;
    private sealed record SubSupNode(MathNode Base, MathNode? Sub, MathNode? Sup, bool ForceLimits = false, bool ForceNoLimits = false) : MathNode;
    private sealed record FracNode(MathNode Numerator, MathNode Denominator, bool HasLine = true, string? LeftDelim = null, string? RightDelim = null) : MathNode;
    private sealed record SqrtNode(MathNode Radicand, MathNode? Index) : MathNode;
    private sealed record AccentNode(string Kind, MathNode Body) : MathNode;
    private sealed record DelimitedNode(string Left, string Right, MathNode Body) : MathNode;
    private sealed record MatrixNode(string Environment, List<List<MathNode>> Rows) : MathNode;
    private sealed record StyleNode(TextStyle Style, MathNode Body) : MathNode;

    private sealed record ParseResult(MathNode? Root, string? Error);

    private static ParseResult ParseCached(string latex)
    {
        if (AstCache.TryGet(latex, out var cached))
        {
            return cached;
        }

        ParseResult result;
        try
        {
            var parser = new Parser(latex);
            var root = parser.ParseAll();
            result = new ParseResult(root, null);
        }
        catch (LatexSyntaxException ex)
        {
            result = new ParseResult(null, ex.Message);
        }

        if (result.Error is null)
        {
            AstCache.Set(latex, result);
        }
        return result;
    }

    private sealed class LatexSyntaxException(string message) : Exception(message);

    private sealed class Parser(string input, int initialDepth = 0)
    {
        private const int MaxDepth = 64;
        private readonly string _input = input;
        private int _pos;
        private int _depth = initialDepth;

        private void EnterDepth()
        {
            if (++_depth > MaxDepth)
            {
                throw new LatexSyntaxException(Loc.Get("Str_Math_ErrNesting"));
            }
        }

        public MathNode ParseAll()
        {
            var node = ParseSequence(stopAtBrace: false, stopAtRight: false, stopAtCellOrRow: false, endEnv: null);
            SkipWhitespace();
            if (_pos < _input.Length)
            {
                throw new LatexSyntaxException(Loc.Format("Str_Math_ErrUnexpectedCharFormat", _input[_pos]));
            }
            return node;
        }

        private MathNode ParseSequence(bool stopAtBrace, bool stopAtRight, bool stopAtCellOrRow, string? endEnv)
        {
            EnterDepth();
            try
            {
                var items = new List<MathNode>();
                while (_pos < _input.Length)
                {
                    SkipWhitespace();
                    if (_pos >= _input.Length)
                    {
                        break;
                    }

                    char c = _input[_pos];
                    if (c == '}')
                    {
                        if (stopAtBrace)
                        {
                            break;
                        }
                        throw new LatexSyntaxException(Loc.Get("Str_Math_ErrExtraClosingBrace"));
                    }

                    if (stopAtCellOrRow && c == '&')
                    {
                        break;
                    }

                    if (stopAtCellOrRow && c == '\\' && _pos + 1 < _input.Length && _input[_pos + 1] == '\\')
                    {
                        break;
                    }

                    if (stopAtRight && PeekCommand("right"))
                    {
                        break;
                    }

                    if (endEnv is not null && PeekCommand("end"))
                    {
                        break;
                    }

                    var atom = ParseAtomWithScripts();
                    if (atom is not null)
                    {
                        items.Add(atom);
                    }
                }

                return items.Count == 1 ? items[0] : new SeqNode(items);
            }
            finally
            {
                _depth--;
            }
        }

        private MathNode? ParseAtomWithScripts()
        {
            var core = ParseCoreAtom();
            if (core is null)
            {
                return null;
            }

            bool forceLimits = false;
            bool forceNoLimits = false;
            MathNode? sub = null;
            MathNode? sup = null;

            while (true)
            {
                SkipWhitespace();
                if (PeekCommand("limits"))
                {
                    ReadCommand();
                    forceLimits = true;
                    continue;
                }
                if (PeekCommand("nolimits"))
                {
                    ReadCommand();
                    forceNoLimits = true;
                    continue;
                }

                if (_pos < _input.Length && _input[_pos] == '\'')
                {
                    int primes = 0;
                    while (_pos < _input.Length && _input[_pos] == '\'')
                    {
                        primes++;
                        _pos++;
                    }
                    var primeNode = new SymbolNode(new string('′', primes), ForceUpright: true);
                    sup = sup is null ? primeNode : new SeqNode([sup, primeNode]);
                    continue;
                }

                if (_pos < _input.Length && _input[_pos] == '_')
                {
                    _pos++;
                    sub = ParseRequiredArgument(Loc.Get("Str_Math_ErrSubMissing"));
                    continue;
                }

                if (_pos < _input.Length && _input[_pos] == '^')
                {
                    _pos++;
                    var parsedSup = ParseRequiredArgument(Loc.Get("Str_Math_ErrSupMissing"));
                    sup = sup is null ? parsedSup : new SeqNode([sup, parsedSup]);
                    continue;
                }

                break;
            }

            if (sub is not null || sup is not null)
            {
                return new SubSupNode(core, sub, sup, forceLimits, forceNoLimits);
            }

            return core;
        }

        private MathNode? ParseCoreAtom()
        {
            EnterDepth();
            try
            {
                return ParseCoreAtomCore();
            }
            finally
            {
                _depth--;
            }
        }

        private MathNode? ParseCoreAtomCore()
        {
            SkipWhitespace();
            if (_pos >= _input.Length)
            {
                return null;
            }

            char c = _input[_pos];
            if (c == '{')
            {
                _pos++;
                var inner = ParseSequence(stopAtBrace: true, stopAtRight: false, stopAtCellOrRow: false, endEnv: null);
                if (_pos >= _input.Length || _input[_pos] != '}')
                {
                    throw new LatexSyntaxException(Loc.Get("Str_Math_ErrMissingClosingBrace"));
                }
                _pos++;
                return inner;
            }

            if (c == '\\')
            {
                return ParseCommand();
            }

            if (c is '^' or '_')
            {
                // Leading script with empty base (e.g. ^2 x)
                return new SymbolNode("", ForceUpright: true);
            }

            // Group consecutive digits as upright number
            if (char.IsAsciiDigit(c))
            {
                int start = _pos;
                while (_pos < _input.Length && (char.IsAsciiDigit(_input[_pos]) || (_input[_pos] == '.' && _pos + 1 < _input.Length && char.IsAsciiDigit(_input[_pos + 1]))))
                {
                    _pos++;
                }
                return new SymbolNode(_input[start.._pos], ForceUpright: true);
            }

            _pos++;
            if (c is '+' or '-' or '*' or '/')
            {
                string sym = c == '-' ? "−" : c.ToString();
                return new SymbolNode(sym, ForceUpright: true, IsOperator: true);
            }
            if (c is '=' or '<' or '>')
            {
                return new SymbolNode(c.ToString(), ForceUpright: true, IsRelation: true);
            }
            if (c is '(' or ')' or '[' or ']' or ',' or ';' or ':' or '!' or '?' or '|' or '.')
            {
                return new SymbolNode(c.ToString(), ForceUpright: true);
            }

            return new SymbolNode(c.ToString(), ForceUpright: !char.IsAsciiLetter(c));
        }

        private MathNode? ParseCommand()
        {
            string cmd = ReadCommand();
            if (cmd.Length == 0)
            {
                return null;
            }

            switch (cmd)
            {
                case ",": return new SpaceNode(0.17);
                case ":":
                case ">": return new SpaceNode(0.22);
                case ";": return new SpaceNode(0.28);
                case " ": return new SpaceNode(0.30);
                case "!": return new SpaceNode(-0.10);
                case "quad": return new SpaceNode(1.0);
                case "qquad": return new SpaceNode(2.0);
                case "displaystyle":
                case "textstyle":
                case "scriptstyle":
                case "scriptscriptstyle":
                case "nonumber":
                case "notag":
                    return new SpaceNode(0);

                case "frac":
                case "dfrac":
                case "tfrac":
                {
                    var num = ParseRequiredArgument(Loc.Format("Str_Math_ErrMissingNumeratorFormat", cmd));
                    var den = ParseRequiredArgument(Loc.Format("Str_Math_ErrMissingDenominatorFormat", cmd));
                    return new FracNode(num, den);
                }

                case "binom":
                case "dbinom":
                case "tbinom":
                {
                    var top = ParseRequiredArgument(Loc.Format("Str_Math_ErrMissingTopFormat", cmd));
                    var bot = ParseRequiredArgument(Loc.Format("Str_Math_ErrMissingBottomFormat", cmd));
                    return new FracNode(top, bot, HasLine: false, LeftDelim: "(", RightDelim: ")");
                }

                case "sqrt":
                {
                    SkipWhitespace();
                    MathNode? index = null;
                    if (_pos < _input.Length && _input[_pos] == '[')
                    {
                        _pos++;
                        int idxStart = _pos;
                        int depth = 0;
                        while (_pos < _input.Length && (_input[_pos] != ']' || depth > 0))
                        {
                            if (_input[_pos] == '\\' && _pos + 1 < _input.Length)
                            {
                                _pos += 2;
                                continue;
                            }
                            if (_input[_pos] == '{') depth++;
                            else if (_input[_pos] == '}') depth = Math.Max(0, depth - 1);
                            _pos++;
                        }
                        if (_pos >= _input.Length || _input[_pos] != ']')
                        {
                            throw new LatexSyntaxException(Loc.Get("Str_Math_ErrSqrtMissingBracket"));
                        }
                        string idxText = _input[idxStart.._pos];
                        _pos++;
                        index = new Parser(idxText, _depth + 1).ParseAll();
                    }
                    var body = ParseRequiredArgument(Loc.Get("Str_Math_ErrSqrtMissingBody"));
                    return new SqrtNode(body, index);
                }

                case "hat":
                case "widehat":
                case "bar":
                case "overline":
                case "underline":
                case "vec":
                case "tilde":
                case "widetilde":
                case "dot":
                case "ddot":
                case "overbrace":
                case "underbrace":
                {
                    var body = ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd));
                    return new AccentNode(cmd, body);
                }

                case "text":
                case "textrm":
                case "mbox":
                {
                    string raw = ReadRawBraceGroup();
                    return new StyleNode(TextStyle.Text, new SymbolNode(raw, ForceUpright: true));
                }

                case "mathrm":
                case "operatorname":
                case "mathsf":
                    return new StyleNode(TextStyle.Upright, ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd)));

                case "mathbf":
                case "boldsymbol":
                case "bm":
                case "textbf":
                    return new StyleNode(TextStyle.Bold, ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd)));

                case "mathit":
                case "textit":
                    return new StyleNode(TextStyle.MathItalic, ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd)));

                case "texttt":
                    return new StyleNode(TextStyle.Mono, ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd)));

                case "mathbb":
                    return new StyleNode(TextStyle.Blackboard, ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd)));

                case "mathcal":
                case "mathfrak":
                    return new StyleNode(TextStyle.MathItalic, ParseRequiredArgument(Loc.Format("Str_Math_ErrCmdMissingArgFormat", cmd)));

                case "left":
                {
                    string leftDelim = ReadDelimiter();
                    var body = ParseSequence(stopAtBrace: false, stopAtRight: true, stopAtCellOrRow: false, endEnv: null);
                    if (!PeekCommand("right"))
                    {
                        throw new LatexSyntaxException(Loc.Get("Str_Math_ErrLeftMissingRight"));
                    }
                    ReadCommand(); // consume "right"
                    string rightDelim = ReadDelimiter();
                    return new DelimitedNode(leftDelim, rightDelim, body);
                }

                case "right":
                    throw new LatexSyntaxException(Loc.Get("Str_Math_ErrExtraRight"));

                case "begin":
                    return ParseEnvironment();

                case "end":
                    throw new LatexSyntaxException(Loc.Get("Str_Math_ErrExtraEnd"));

                case "big":
                case "Big":
                case "bigg":
                case "Bigg":
                case "bigl":
                case "bigr":
                case "Bigl":
                case "Bigr":
                {
                    string delim = ReadDelimiter();
                    return new SymbolNode(delim == "." ? "" : delim, ForceUpright: true);
                }

                case "not":
                {
                    var next = ParseCoreAtom();
                    if (next is SymbolNode sym)
                    {
                        string negated = sym.Text switch
                        {
                            "=" => "≠",
                            "∈" => "∉",
                            "⊂" => "⊄",
                            "⊆" => "⊈",
                            "≡" => "≢",
                            "<" => "≮",
                            ">" => "≯",
                            _ => sym.Text + "\u0338"
                        };
                        return new SymbolNode(negated, ForceUpright: true, IsRelation: true);
                    }
                    return next;
                }
            }

            if (BigOperators.TryGetValue(cmd, out var bigOp))
            {
                return new BigOpNode(bigOp.Symbol, bigOp.LimitsAboveBelow);
            }

            if (LimitFunctions.Contains(cmd))
            {
                return new BigOpNode(cmd, LimitsAboveBelow: true, IsWord: true);
            }

            if (NamedFunctions.Contains(cmd))
            {
                return new SymbolNode(cmd, ForceUpright: true, IsOperator: true);
            }

            if (GreekAndSymbols.TryGetValue(cmd, out string? mapped))
            {
                bool isRel = mapped is "≤" or "≥" or "≠" or "≈" or "≡" or "∼" or "≃" or "≅" or "∝" or "∈" or "∉" or "⊂" or "⊆" or "⊃" or "⊇" or "→" or "←" or "↔" or "⇒" or "⇐" or "⇔" or "⟹" or "⟺" or "↦";
                bool isOp = mapped is "±" or "∓" or "×" or "÷" or "·" or "∪" or "∩" or "∧" or "∨" or "⊕" or "⊗";
                return new SymbolNode(mapped, ForceUpright: true, IsOperator: isOp, IsRelation: isRel);
            }

            // Unknown command: show as upright text rather than failing hard on benign macros
            return new SymbolNode("\\" + cmd, ForceUpright: true);
        }

        private MathNode ParseEnvironment()
        {
            EnterDepth();
            try
            {
                return ParseEnvironmentCore();
            }
            finally
            {
                _depth--;
            }
        }

        private MathNode ParseEnvironmentCore()
        {
            string envName = ReadRawBraceGroup().Trim();
            if (envName.Length == 0)
            {
                throw new LatexSyntaxException(Loc.Get("Str_Math_ErrBeginMissingEnv"));
            }

            // Optional column spec for array environment, e.g. \begin{array}{cc}
            if (envName is "array" or "tabular")
            {
                SkipWhitespace();
                if (_pos < _input.Length && _input[_pos] == '{')
                {
                    ReadRawBraceGroup();
                }
            }

            var rows = new List<List<MathNode>>();
            var currentRow = new List<MathNode>();

            while (_pos < _input.Length)
            {
                var cell = ParseSequence(stopAtBrace: false, stopAtRight: false, stopAtCellOrRow: true, endEnv: envName);
                currentRow.Add(cell);

                SkipWhitespace();
                if (_pos < _input.Length && _input[_pos] == '&')
                {
                    _pos++;
                    continue;
                }

                if (_pos + 1 < _input.Length && _input[_pos] == '\\' && _input[_pos + 1] == '\\')
                {
                    _pos += 2;
                    // Optional row spacing on the same line only, e.g. \\[4pt] (never swallow [0,1) on next line)
                    int afterBreaks = _pos;
                    while (_pos < _input.Length && _input[_pos] is ' ' or '\t')
                    {
                        _pos++;
                    }
                    if (_pos < _input.Length && _input[_pos] == '[')
                    {
                        int scan = _pos + 1;
                        while (scan < _input.Length && _input[scan] is not (']' or '\r' or '\n' or '\\'))
                        {
                            scan++;
                        }
                        if (scan < _input.Length && _input[scan] == ']')
                        {
                            _pos = scan + 1;
                        }
                        else
                        {
                            _pos = afterBreaks;
                        }
                    }
                    rows.Add(currentRow);
                    currentRow = [];
                    continue;
                }

                if (PeekCommand("end"))
                {
                    ReadCommand();
                    string endName = ReadRawBraceGroup().Trim();
                    if (!string.Equals(endName, envName, StringComparison.Ordinal))
                    {
                        throw new LatexSyntaxException(Loc.Format("Str_Math_ErrEnvMismatchFormat", envName, endName));
                    }

                    if (currentRow.Count > 1 || (currentRow.Count == 1 && !IsEmptyNode(currentRow[0])))
                    {
                        rows.Add(currentRow);
                    }
                    return new MatrixNode(envName, rows);
                }

                throw new LatexSyntaxException(Loc.Format("Str_Math_ErrMissingEndFormat", envName));
            }

            throw new LatexSyntaxException(Loc.Format("Str_Math_ErrMissingEndFormat", envName));
        }

        private static bool IsEmptyNode(MathNode node) =>
            node is SeqNode { Items.Count: 0 } or SymbolNode { Text.Length: 0 };

        private MathNode ParseRequiredArgument(string errorMessage)
        {
            SkipWhitespace();
            if (_pos >= _input.Length)
            {
                throw new LatexSyntaxException(errorMessage);
            }

            if (_input[_pos] == '{')
            {
                _pos++;
                var inner = ParseSequence(stopAtBrace: true, stopAtRight: false, stopAtCellOrRow: false, endEnv: null);
                if (_pos >= _input.Length || _input[_pos] != '}')
                {
                    throw new LatexSyntaxException(Loc.Get("Str_Math_ErrMissingClosingBrace"));
                }
                _pos++;
                return inner;
            }

            char next = _input[_pos];
            if (next is '}' or '&' or '^' or '_')
            {
                throw new LatexSyntaxException(errorMessage);
            }
            if (next == '\\' && _pos + 1 < _input.Length && _input[_pos + 1] == '\\')
            {
                throw new LatexSyntaxException(errorMessage);
            }
            if (char.IsAsciiDigit(next))
            {
                _pos++;
                return new SymbolNode(next.ToString(), ForceUpright: true);
            }

            var atom = ParseCoreAtom();
            return atom ?? throw new LatexSyntaxException(errorMessage);
        }

        private string ReadRawBraceGroup()
        {
            SkipWhitespace();
            if (_pos >= _input.Length || _input[_pos] != '{')
            {
                throw new LatexSyntaxException(Loc.Get("Str_Math_ErrMissingOpenBrace"));
            }
            _pos++;
            int depth = 1;
            var sb = new StringBuilder();
            while (_pos < _input.Length && depth > 0)
            {
                char c = _input[_pos++];
                if (c == '\\' && _pos < _input.Length)
                {
                    char escaped = _input[_pos++];
                    if (escaped is '{' or '}' or '\\')
                    {
                        sb.Append(escaped);
                    }
                    else
                    {
                        sb.Append(c);
                        sb.Append(escaped);
                    }
                }
                else if (c == '{')
                {
                    depth++;
                    sb.Append(c);
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth > 0) sb.Append(c);
                }
                else
                {
                    sb.Append(c);
                }
            }
            if (depth != 0)
            {
                throw new LatexSyntaxException(Loc.Get("Str_Math_ErrMissingClosingBrace"));
            }
            return sb.ToString();
        }

        private string ReadDelimiter()
        {
            SkipWhitespace();
            if (_pos >= _input.Length)
            {
                throw new LatexSyntaxException(Loc.Get("Str_Math_ErrMissingDelimiter"));
            }

            char c = _input[_pos];
            if (c == '\\')
            {
                string cmd = ReadCommand();
                return cmd switch
                {
                    "{" or "lbrace" => "{",
                    "}" or "rbrace" => "}",
                    "|" or "Vert" or "lVert" or "rVert" => "‖",
                    "langle" => "⟨",
                    "rangle" => "⟩",
                    "lfloor" => "⌊",
                    "rfloor" => "⌋",
                    "lceil" => "⌈",
                    "rceil" => "⌉",
                    "backslash" => "\\",
                    _ => cmd
                };
            }

            _pos++;
            return c.ToString();
        }

        private string ReadCommand()
        {
            if (_pos >= _input.Length || _input[_pos] != '\\')
            {
                return "";
            }
            _pos++;
            if (_pos >= _input.Length)
            {
                return "";
            }

            if (!char.IsAsciiLetter(_input[_pos]))
            {
                return _input[_pos++].ToString();
            }

            int start = _pos;
            while (_pos < _input.Length && char.IsAsciiLetter(_input[_pos]))
            {
                _pos++;
            }
            return _input[start.._pos];
        }

        private bool PeekCommand(string name)
        {
            int save = _pos;
            SkipWhitespace();
            if (_pos >= _input.Length || _input[_pos] != '\\')
            {
                _pos = save;
                return false;
            }
            int cmdStart = _pos + 1;
            int cmdEnd = cmdStart;
            while (cmdEnd < _input.Length && char.IsAsciiLetter(_input[cmdEnd]))
            {
                cmdEnd++;
            }
            bool match = _input.AsSpan(cmdStart, cmdEnd - cmdStart).Equals(name.AsSpan(), StringComparison.Ordinal);
            _pos = save;
            return match;
        }

        private void SkipWhitespace()
        {
            while (_pos < _input.Length && char.IsWhiteSpace(_input[_pos]))
            {
                _pos++;
            }
        }
    }

    // ==================== WPF Visual Renderer ====================

    private const int MaxRenderDepth = 64;

    private static FrameworkElement RenderNode(MathNode node, double fontSize, bool isDisplay, TextStyle style, int depth = 0)
    {
        if (depth > MaxRenderDepth)
        {
            var overflow = new TextBlock { Text = "…", FontFamily = MathFont, FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center };
            overflow.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return overflow;
        }

        switch (node)
        {
            case SeqNode seq:
                return RenderSequence(seq, fontSize, isDisplay, style, depth + 1);
            case SymbolNode sym:
                return RenderSymbol(sym, fontSize, style);
            case SpaceNode sp:
                return new Border { Width = Math.Max(0, sp.EmWidth * fontSize * 0.65) };
            case BigOpNode big:
                return RenderBigOp(big, fontSize, isDisplay);
            case SubSupNode ss:
                return RenderSubSup(ss, fontSize, isDisplay, style, depth + 1);
            case FracNode frac:
                return RenderFrac(frac, fontSize, isDisplay, style, depth + 1);
            case SqrtNode sqrt:
                return RenderSqrt(sqrt, fontSize, isDisplay, style, depth + 1);
            case AccentNode acc:
                return RenderAccent(acc, fontSize, isDisplay, style, depth + 1);
            case DelimitedNode delim:
                return RenderDelimited(delim, fontSize, isDisplay, style, depth + 1);
            case MatrixNode mat:
                return RenderMatrix(mat, fontSize, isDisplay, style, depth + 1);
            case StyleNode st:
                return RenderNode(st.Body, fontSize, isDisplay, st.Style, depth + 1);
            default:
                return new TextBlock();
        }
    }

    private static FrameworkElement RenderSequence(SeqNode seq, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        foreach (var item in seq.Items)
        {
            var elem = RenderNode(item, fontSize, isDisplay, style, depth);
            elem.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(elem);
        }

        return panel;
    }

    private static FrameworkElement RenderSymbol(SymbolNode sym, double fontSize, TextStyle style)
    {
        string text = sym.Text;
        if (style == TextStyle.Blackboard)
        {
            var sb = new StringBuilder(text.Length * 2);
            foreach (char c in text)
            {
                string key = c.ToString();
                sb.Append(BlackboardMap.TryGetValue(key, out string? bb) ? bb : key);
            }
            text = sb.ToString();
        }

        bool italic = style == TextStyle.MathItalic && !sym.ForceUpright && text.Length > 0 && char.IsAsciiLetter(text[0]);
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = style switch
            {
                TextStyle.Text => TextFont,
                TextStyle.Mono => MonoFont,
                _ => MathFont
            },
            FontSize = style == TextStyle.Text ? fontSize * 0.92 : fontSize,
            FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
            FontWeight = style == TextStyle.Bold ? FontWeights.Bold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = sym.IsRelation
                ? new Thickness(fontSize * 0.24, 0, fontSize * 0.24, 0)
                : sym.IsOperator
                    ? new Thickness(fontSize * 0.16, 0, fontSize * 0.16, 0)
                    : new Thickness(0)
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        return tb;
    }

    private static FrameworkElement RenderBigOp(BigOpNode big, double fontSize, bool isDisplay)
    {
        double scale = big.IsWord ? 1.0 : (isDisplay ? 1.55 : 1.18);
        var tb = new TextBlock
        {
            Text = big.Symbol,
            FontFamily = MathFont,
            FontSize = fontSize * scale,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(fontSize * 0.08, 0, fontSize * 0.12, 0)
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        return tb;
    }

    private static FrameworkElement RenderSubSup(SubSupNode ss, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        double scriptSize = Math.Max(9.5, fontSize * 0.68);
        bool stackAboveBelow = ss.Base is BigOpNode big &&
            ((isDisplay && big.LimitsAboveBelow && !ss.ForceNoLimits) || ss.ForceLimits);

        if (stackAboveBelow)
        {
            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(fontSize * 0.08, 0, fontSize * 0.14, 0)
            };

            if (ss.Sup is not null)
            {
                var supEl = RenderNode(ss.Sup, scriptSize, false, style, depth);
                supEl.HorizontalAlignment = HorizontalAlignment.Center;
                supEl.Margin = new Thickness(0, 0, 0, -2);
                stack.Children.Add(supEl);
            }

            var baseEl = RenderNode(ss.Base, fontSize, isDisplay, style, depth);
            baseEl.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(baseEl);

            if (ss.Sub is not null)
            {
                var subEl = RenderNode(ss.Sub, scriptSize, false, style, depth);
                subEl.HorizontalAlignment = HorizontalAlignment.Center;
                subEl.Margin = new Thickness(0, -2, 0, 0);
                stack.Children.Add(subEl);
            }

            return stack;
        }

        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mainEl = RenderNode(ss.Base, fontSize, isDisplay, style, depth);
        mainEl.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(mainEl, 0);
        grid.Children.Add(mainEl);

        if (ss.Sup is not null && ss.Sub is not null)
        {
            var scriptStack = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0, 1, 0)
            };
            scriptStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            scriptStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var supEl = RenderNode(ss.Sup, scriptSize, false, style, depth);
            supEl.VerticalAlignment = VerticalAlignment.Bottom;
            supEl.Margin = new Thickness(0, -fontSize * 0.22, 0, 1);
            Grid.SetRow(supEl, 0);
            scriptStack.Children.Add(supEl);

            var subEl = RenderNode(ss.Sub, scriptSize, false, style, depth);
            subEl.VerticalAlignment = VerticalAlignment.Top;
            subEl.Margin = new Thickness(0, 1, 0, -fontSize * 0.22);
            Grid.SetRow(subEl, 1);
            scriptStack.Children.Add(subEl);

            Grid.SetColumn(scriptStack, 1);
            grid.Children.Add(scriptStack);
        }
        else if (ss.Sup is not null)
        {
            var supEl = RenderNode(ss.Sup, scriptSize, false, style, depth);
            supEl.VerticalAlignment = VerticalAlignment.Top;
            supEl.Margin = new Thickness(1, -fontSize * 0.16, 1, 0);
            Grid.SetColumn(supEl, 1);
            grid.Children.Add(supEl);
        }
        else if (ss.Sub is not null)
        {
            var subEl = RenderNode(ss.Sub, scriptSize, false, style, depth);
            subEl.VerticalAlignment = VerticalAlignment.Bottom;
            subEl.Margin = new Thickness(1, 0, 1, -fontSize * 0.16);
            Grid.SetColumn(subEl, 1);
            grid.Children.Add(subEl);
        }

        return grid;
    }

    private static FrameworkElement RenderFrac(FracNode frac, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        double childSize = Math.Max(10.5, fontSize * (isDisplay ? 0.88 : 0.78));
        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(fontSize * 0.12, 0, fontSize * 0.12, 0)
        };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var num = RenderNode(frac.Numerator, childSize, false, style, depth);
        num.HorizontalAlignment = HorizontalAlignment.Center;
        num.Margin = new Thickness(3, 0, 3, 1.5);
        Grid.SetRow(num, 0);
        grid.Children.Add(num);

        if (frac.HasLine)
        {
            var bar = new Border
            {
                Height = Math.Max(1.0, fontSize * 0.065),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            bar.SetResourceReference(Border.BackgroundProperty, "Ink");
            Grid.SetRow(bar, 1);
            grid.Children.Add(bar);
        }

        var den = RenderNode(frac.Denominator, childSize, false, style, depth);
        den.HorizontalAlignment = HorizontalAlignment.Center;
        den.Margin = new Thickness(3, 1.5, 3, 0);
        Grid.SetRow(den, 2);
        grid.Children.Add(den);

        if (frac.LeftDelim is not null || frac.RightDelim is not null)
        {
            return WrapWithDelimiters(grid, frac.LeftDelim ?? ".", frac.RightDelim ?? ".", fontSize);
        }

        return grid;
    }

    private static FrameworkElement RenderSqrt(SqrtNode sqrt, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(fontSize * 0.08, 1, fontSize * 0.1, 1)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (sqrt.Index is not null)
        {
            var idx = RenderNode(sqrt.Index, Math.Max(9, fontSize * 0.58), false, style, depth);
            idx.VerticalAlignment = VerticalAlignment.Top;
            idx.Margin = new Thickness(0, 0, -4, 0);
            Grid.SetColumn(idx, 0);
            grid.Children.Add(idx);
        }

        // Crisp vector radical hook with 0..1 normalized geometry so natural height never inflates the row
        var radicalPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0.62 L 0.22,0.52 L 0.52,1 L 1,0"),
            Stretch = Stretch.Fill,
            Width = Math.Max(10, fontSize * 0.6),
            StrokeThickness = Math.Max(1.2, fontSize * 0.075),
            StrokeLineJoin = PenLineJoin.Miter,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 0, -0.5, 0)
        };
        radicalPath.SetResourceReference(Shape.StrokeProperty, "Ink");
        Grid.SetColumn(radicalPath, 1);
        grid.Children.Add(radicalPath);

        var body = RenderNode(sqrt.Radicand, fontSize * 0.94, isDisplay, style, depth);
        var vinculum = new Border
        {
            BorderThickness = new Thickness(0, Math.Max(1.1, fontSize * 0.07), 0, 0),
            Padding = new Thickness(3, 2, 3, 0),
            Child = body
        };
        vinculum.SetResourceReference(Border.BorderBrushProperty, "Ink");
        Grid.SetColumn(vinculum, 2);
        grid.Children.Add(vinculum);

        return grid;
    }

    private static FrameworkElement RenderAccent(AccentNode acc, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        var body = RenderNode(acc.Body, fontSize, isDisplay, style, depth);
        if (acc.Kind is "overline" or "bar")
        {
            var border = new Border
            {
                BorderThickness = new Thickness(0, Math.Max(1.0, fontSize * 0.06), 0, 0),
                Padding = new Thickness(1, 1.5, 1, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = body
            };
            border.SetResourceReference(Border.BorderBrushProperty, "Ink");
            return border;
        }
        if (acc.Kind == "underline")
        {
            var border = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, Math.Max(1.0, fontSize * 0.06)),
                Padding = new Thickness(1, 0, 1, 1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = body
            };
            border.SetResourceReference(Border.BorderBrushProperty, "Ink");
            return border;
        }

        string mark = acc.Kind switch
        {
            "hat" or "widehat" => "^",
            "vec" => "→",
            "tilde" or "widetilde" => "~",
            "dot" => "·",
            "ddot" => "¨",
            "overbrace" => "⏞",
            "underbrace" => "⏟",
            _ => "^"
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var accentText = new TextBlock
        {
            Text = mark,
            FontFamily = MathFont,
            FontSize = Math.Max(10, fontSize * 0.72),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = acc.Kind == "underbrace" ? new Thickness(0, -4, 0, 0) : new Thickness(0, 0, 0, -6)
        };
        accentText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

        if (acc.Kind == "underbrace")
        {
            stack.Children.Add(body);
            stack.Children.Add(accentText);
        }
        else
        {
            stack.Children.Add(accentText);
            stack.Children.Add(body);
        }

        return stack;
    }

    private static FrameworkElement RenderDelimited(DelimitedNode delim, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        var body = RenderNode(delim.Body, fontSize, isDisplay, style, depth);
        return WrapWithDelimiters(body, delim.Left, delim.Right, fontSize);
    }

    private static FrameworkElement WrapWithDelimiters(FrameworkElement body, string left, string right, double fontSize)
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (left != ".")
        {
            var leftEl = CreateScalableDelimiter(left, fontSize);
            Grid.SetColumn(leftEl, 0);
            grid.Children.Add(leftEl);
        }

        body.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);

        if (right != ".")
        {
            var rightEl = CreateScalableDelimiter(right, fontSize);
            Grid.SetColumn(rightEl, 2);
            grid.Children.Add(rightEl);
        }

        return grid;
    }

    private static FrameworkElement CreateScalableDelimiter(string delim, double fontSize)
    {
        double stroke = Math.Max(1.2, fontSize * 0.075);
        switch (delim)
        {
            case "(":
            case ")":
            case "[":
            case "]":
            case "{":
            case "}":
            case "|":
            case "‖":
            {
                string pathData = delim switch
                {
                    "(" => "M 10,0 C 2,0.20 2,0.80 10,1",
                    ")" => "M 0,0 C 8,0.20 8,0.80 0,1",
                    "[" => "M 10,0 L 2,0 L 2,1 L 10,1",
                    "]" => "M 0,0 L 8,0 L 8,1 L 0,1",
                    "{" => "M 10,0 C 5,0 5,0.08 5,0.20 L 5,0.42 C 5,0.48 2,0.50 0,0.50 C 2,0.50 5,0.52 5,0.58 L 5,0.80 C 5,0.92 5,1 10,1",
                    "}" => "M 0,0 C 5,0 5,0.08 5,0.20 L 5,0.42 C 5,0.48 8,0.50 10,0.50 C 8,0.50 5,0.52 5,0.58 L 5,0.80 C 5,0.92 5,1 0,1",
                    "|" => "M 4,0 L 4,1",
                    "‖" => "M 2,0 L 2,1 M 7,0 L 7,1",
                    _ => "M 4,0 L 4,1"
                };

                var path = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(pathData),
                    Stretch = Stretch.Fill,
                    Width = delim is "|" ? 7 : 10,
                    MinHeight = fontSize * 1.15,
                    StrokeThickness = stroke,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Margin = new Thickness(1.5, 1, 1.5, 1)
                };
                path.SetResourceReference(Shape.StrokeProperty, "Ink");
                return path;
            }
            default:
            {
                var tb = new TextBlock
                {
                    Text = delim,
                    FontFamily = MathFont,
                    FontSize = fontSize * 1.15,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(1, 0, 1, 0)
                };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                return tb;
            }
        }
    }

    private static FrameworkElement RenderMatrix(MatrixNode mat, double fontSize, bool isDisplay, TextStyle style, int depth)
    {
        bool isAligned = mat.Environment is "aligned" or "align" or "align*" or "split";
        bool isCases = mat.Environment is "cases";

        int maxCols = 0;
        foreach (var row in mat.Rows)
        {
            if (row.Count > maxCols) maxCols = row.Count;
        }

        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 2, 3, 2)
        };

        for (int c = 0; c < maxCols; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        for (int r = 0; r < mat.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = mat.Rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                var cell = RenderNode(row[c], fontSize * (isAligned ? 1.0 : 0.92), isDisplay && isAligned, style, depth);
                cell.HorizontalAlignment = isAligned
                    ? (c % 2 == 0 ? HorizontalAlignment.Right : HorizontalAlignment.Left)
                    : isCases
                        ? HorizontalAlignment.Left
                        : HorizontalAlignment.Center;
                cell.VerticalAlignment = VerticalAlignment.Center;
                cell.Margin = isAligned
                    ? new Thickness(c == 0 ? 0 : 2, 3, 2, 3)
                    : isCases
                        ? new Thickness(4, 3, 10, 3)
                        : new Thickness(7, 3, 7, 3);

                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        (string left, string right) = mat.Environment switch
        {
            "pmatrix" => ("(", ")"),
            "bmatrix" => ("[", "]"),
            "Bmatrix" => ("{", "}"),
            "vmatrix" => ("|", "|"),
            "Vmatrix" => ("‖", "‖"),
            "cases" => ("{", "."),
            _ => (".", ".")
        };

        if (left == "." && right == ".")
        {
            return grid;
        }

        return WrapWithDelimiters(grid, left, right, fontSize);
    }
}
