using System.Text.RegularExpressions;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.Mcp;

/// <summary>Finds what is likely wrong with a theme, in words a model can act on.</summary>
public static class ThemeProblems
{
    /// <summary>exec() runs each command in its own thread and has room for this many (NUM_THREADS in plugin_exec.c).</summary>
    public const int MaxCommands = 16;

    private const int MaxOverlaps = 20;

    private static readonly Regex Strings = new(@"'[^']*'|""[^""]*""", RegexOptions.Compiled);
    private static readonly Regex Names = new(@"(?<![\w.:])[A-Za-z_]\w*(?!\w|\s*\(|\s*::)", RegexOptions.Compiled);
    private static readonly Regex Assigned = new(@"([A-Za-z_]\w*)\s*=(?!=)", RegexOptions.Compiled);
    private static readonly Regex CommandCall = new(@"\b(python::exec|button_exec|exec)\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AnyCall = new(@"[A-Za-z_]\w*\s*\(", RegexOptions.Compiled);
    private static readonly Regex RateCall = new(@"\b(netdev|diskstats)\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> WordOperators = new(StringComparer.Ordinal) { "eq", "ne", "lt", "le", "gt", "ge" };

    public static IReadOnlyList<string> Find(Theme theme, RenderedTheme rendered, DateTime now)
    {
        var problems = new List<string>(theme.Document.Errors);
        var display = rendered.Display;
        var placed = rendered.Frame.Widgets;

        // Text that fits at the sample level can still be cut off at 100%.
        using var full = RenderedTheme.Render(theme, 100, now);

        for (int i = 0; i < placed.Count; i++)
        {
            var w = placed[i];
            var name = w.Placement.WidgetName;
            var render = w.Render;
            if (render.Warning != null) problems.Add($"{name}: {render.Warning}");

            int right = w.Left + render.Width, bottom = w.Top + render.Height;
            if (w.Left >= display.Width || w.Top >= display.Height)
                problems.Add($"{name}: completely outside the {display.Width}x{display.Height} display");
            else if (right > display.Width || bottom > display.Height)
                problems.Add($"{name}: {Math.Max(0, right - display.Width)} px past the right edge and {Math.Max(0, bottom - display.Height)} px past the bottom edge");

            foreach (var (level, text) in new[] { ("", render), (" at level 100", full.Frame.Widgets[i].Render) })
            {
                if (text.TextSize is not { } size || (size.Width <= text.Width && size.Height <= text.Height)) continue;
                problems.Add($"{name}: text is {size.Width}x{size.Height} px{level} but the box is {text.Width}x{text.Height}, so it is cut off");
                break;
            }
        }

        problems.AddRange(Overlaps(placed.Where(w => w.Render.Visible && !ThemeEditing.IsBackground(w, display)).ToList()));
        problems.AddRange(theme.Widgets.Where(w => !theme.IsPlaced(w.Name)).Select(w => $"{w.Name}: defined but not placed in a layout"));
        problems.AddRange(Properties(theme, now));

        int commands = theme.Widgets.Append(theme.Variables).OfType<ConfigSection>()
            .SelectMany(s => s.Entries).SelectMany(e => Calls(e.Value))
            .Where(c => c.Function.Equals("exec", StringComparison.OrdinalIgnoreCase)).Select(c => c.Command).Distinct().Count();
        if (commands > MaxCommands)
            problems.Add($"{commands} different exec() commands, but lcd4linux only has room for {MaxCommands}: the rest stay empty. Combine some, or use a built-in function.");
        return problems;
    }

    /// <summary>Shell commands and Python the theme runs, which happens as root on most installs.</summary>
    public static IReadOnlyList<string> Commands(Theme theme) =>
        AllEntries(theme.Document.Root).SelectMany(e => Calls(e.Value)).Select(c => $"{c.Function}({c.Command})").Distinct().ToList();

    private static IEnumerable<ConfigEntry> AllEntries(ConfigSection section) =>
        section.Entries.Concat(section.Sections.SelectMany(AllEntries));

    private static IEnumerable<string> Overlaps(List<PlacedWidget> placed)
    {
        var found = new List<string>();
        for (int i = 0; i < placed.Count; i++)
        {
            for (int j = i + 1; j < placed.Count; j++)
            {
                var (a, b) = (placed[i], placed[j]);
                if (a.Placement.Layer != b.Placement.Layer) continue;
                int w = Math.Min(a.Left + a.Render.Width, b.Left + b.Render.Width) - Math.Max(a.Left, b.Left);
                int h = Math.Min(a.Top + a.Render.Height, b.Top + b.Render.Height) - Math.Max(a.Top, b.Top);
                if (w > 0 && h > 0) found.Add($"{b.Placement.WidgetName} over {a.Placement.WidgetName} ({w}x{h} px)");
            }
        }
        if (found.Count == 0) yield break;
        yield return "Overlaps inside one layer, where the second widget erases what is under its whole box, transparent parts included: " +
            string.Join("; ", found.Take(MaxOverlaps)) + (found.Count > MaxOverlaps ? $"; and {found.Count - MaxOverlaps} more" : "") +
            ". Fine for a bar inside its frame; otherwise move one to another layer.";
    }

    private static IEnumerable<string> Properties(Theme theme, DateTime now)
    {
        var evaluator = ThemeRenderer.CreateEvaluator(theme, RenderedTheme.DefaultLevel, now);
        var variables = theme.Variables?.Entries.Select(e => e.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new();

        foreach (var widget in theme.Widgets)
        {
            var className = ThemeEditing.ClassName(widget);
            bool known = WidgetSchema.For(className).Count > 0;

            double? Number(string key) => widget.Find(key)?.Value is { } value ? evaluator.Evaluate(value).AsNumber() : null;
            if (IsFrozen(widget, className, Number))
                yield return $"{widget.Name}: drawn once and never again, whatever update says, although the preview looks right. Add reload 1 so it follows its value";
            if (IsRateOnPercentScale(widget, className, Number))
                yield return $"{widget.Name}: shows bytes or sectors per second on a scale that ends at {Number("max") ?? 100}, so it stays full, although the preview looks right. " +
                    (className.Equals("Gauge", StringComparison.OrdinalIgnoreCase) ? "Set max to the highest rate" : "Remove max to scale it to its values, or set max to the highest rate");

            foreach (var entry in widget.Entries)
            {
                var definition = WidgetSchema.Find(className, entry.Key);
                if (known && definition == null)
                {
                    yield return $"{widget.Name}: {className} widgets don't read '{entry.Key}'";
                    continue;
                }

                var code = Strings.Replace(entry.Value, "''");
                var assigned = Assigned.Matches(code).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var unknown = Names.Matches(code).Select(m => m.Value)
                    .FirstOrDefault(n => !variables.Contains(n) && !assigned.Contains(n) && !WordOperators.Contains(n) &&
                                         n != "e" && !n.Equals("Pi", StringComparison.OrdinalIgnoreCase));
                if (unknown != null)
                    yield return $"{widget.Name}: {entry.Key} uses '{unknown}', which is not a variable. A string needs quotes: '{unknown}'";
                else if (definition?.Kind == PropertyKind.Color && !LcdColor.LooksLikeColor(evaluator.Evaluate(entry.Value).AsString()))
                    yield return $"{widget.Name}: {entry.Key} {entry.Value} is not a color. Use 'RRGGBB' or 'RRGGBBAA', in quotes";
            }
        }
    }

    /// <summary>widget_ttf.c and widget_image.c keep the first picture they draw unless reload is set. Other widgets ignore reload.</summary>
    private static bool IsFrozen(ConfigSection widget, string className, Func<string, double?> number)
    {
        var source = className.ToLowerInvariant() switch
        {
            "truetype" => widget.Find("expression")?.Value,
            "image" => widget.Find("file")?.Value,
            _ => null,
        };
        return source != null && AnyCall.IsMatch(Strings.Replace(source, "''")) && number("update") != 0 && number("reload") is null or 0.0;
    }

    /// <summary>netdev() and diskstats() count per second, far above 100. An expression that divides has its own unit.</summary>
    private static bool IsRateOnPercentScale(ConfigSection widget, string className, Func<string, double?> number)
    {
        // A gauge without max ends at 100. The others follow their values.
        double? max = className.ToLowerInvariant() switch
        {
            "gauge" => number("max") ?? 100,
            "graphicbar" or "sparkline" => number("max"),
            _ => null,
        };
        var code = Strings.Replace(widget.Find("expression")?.Value ?? "", "''");
        return max <= 100 && RateCall.IsMatch(code) && !code.Contains('/');
    }

    /// <summary>The calls in an expression that run a program, with their first argument as written.</summary>
    private static IEnumerable<(string Function, string Command)> Calls(string value)
    {
        // Function names inside strings aren't calls, so look for them with the strings blanked out.
        var code = Strings.Replace(value, m => new string('_', m.Length));
        foreach (Match call in CommandCall.Matches(code))
        {
            int start = call.Index + call.Length, end = start;
            for (int depth = 0; end < code.Length; end++)
            {
                char c = code[end];
                if (c == '(') depth++;
                else if (c == ')' && depth-- == 0) break;
                else if (c == ',' && depth == 0) break;
            }
            yield return (call.Groups[1].Value, value[start..end].Trim());
        }
    }
}
