using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace WinPieGestures;

internal sealed record ActionContextSnapshot(
    string Folder,
    IReadOnlyList<string> SelectedFilePaths,
    string SelectedText);

internal static class ActionContextVariables
{
    private static readonly Regex PlaceholderRegex = new(
        @"%(filepath|filepaths|folder|text|text_url)%",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static Func<bool, bool, nint, ActionContextSnapshot>? CaptureOverride { get; set; }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    internal static bool ContainsAnyPlaceholder(string? text)
        => !string.IsNullOrEmpty(text) && PlaceholderRegex.IsMatch(text);

    internal static bool NeedsExplorerSelection(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (Match m in PlaceholderRegex.Matches(text))
        {
            string token = m.Groups[1].Value;
            if (token.Equals("filepath", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("filepaths", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("folder", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool NeedsSelectedText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (Match m in PlaceholderRegex.Matches(text))
        {
            string token = m.Groups[1].Value;
            if (token.Equals("text", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("text_url", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal static ActionContextSnapshot Capture(bool needFiles, bool needText, nint targetHwnd, ModifierKeys triggerModifiers)
    {
        if (CaptureOverride != null)
        {
            return CaptureOverride(needFiles, needText, targetHwnd);
        }

        string folder = "";
        List<string> selectedPaths = new();
        string selectedText = "";

        if (needFiles)
        {
            ShellActions.TryGetActiveExplorerSelection(targetHwnd, out folder, out selectedPaths);
        }

        if (needText)
        {
            selectedText = CaptureSelectedText(triggerModifiers);
        }

        return new ActionContextSnapshot(folder, selectedPaths, selectedText);
    }

    private static string CaptureSelectedText(ModifierKeys triggerModifiers)
    {
        try
        {
            string? uiaText = TryReadSelectedTextViaUia();
            if (!string.IsNullOrEmpty(uiaText))
            {
                return uiaText;
            }
        }
        catch
        {
        }

        return CaptureSelectedTextViaClipboard(triggerModifiers);
    }

    private static string? TryReadSelectedTextViaUia()
    {
        AutomationElement? focused = AutomationElement.FocusedElement;
        if (focused == null) return null;
        if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? patternObj) && patternObj is TextPattern textPattern)
        {
            var ranges = textPattern.GetSelection();
            if (ranges != null && ranges.Length > 0)
            {
                string text = string.Join(Environment.NewLine, ranges.Select(r => r.GetText(-1) ?? ""));
                if (!string.IsNullOrEmpty(text))
                {
                    return text;
                }
            }
        }
        return null;
    }

    private static string CaptureSelectedTextViaClipboard(ModifierKeys triggerModifiers)
    {
        bool hadPreviousText = false;
        string previousText = "";
        var app = Application.Current;
        if (app == null) return "";

        try
        {
            app.Dispatcher.Invoke(() =>
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText())
                    {
                        previousText = System.Windows.Clipboard.GetText();
                        hadPreviousText = true;
                    }
                }
                catch
                {
                }
            });

            uint beforeSeq = GetClipboardSequenceNumber();
            InputActions.ExecuteHotkey("Ctrl+C", false, triggerModifiers);

            bool updated = false;
            for (int i = 0; i < 12; i++)
            {
                System.Threading.Thread.Sleep(15);
                if (GetClipboardSequenceNumber() != beforeSeq)
                {
                    updated = true;
                    break;
                }
            }

            if (!updated)
            {
                return "";
            }

            string captured = "";
            app.Dispatcher.Invoke(() =>
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText())
                    {
                        captured = System.Windows.Clipboard.GetText() ?? "";
                    }
                }
                catch
                {
                }
            });

            if (hadPreviousText)
            {
                app.Dispatcher.BeginInvoke(() =>
                {
                    try { System.Windows.Clipboard.SetText(previousText); }
                    catch { }
                });
            }

            return captured;
        }
        catch
        {
            return "";
        }
    }

    internal static string EscapeWindowsQuotedContent(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length + 8);
        int backslashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(c);
                backslashes = 0;
            }
        }
        sb.Append('\\', backslashes * 2);
        return sb.ToString();
    }

    internal static string QuoteWindowsArgument(string value)
    {
        if (value == null) return "\"\"";
        return "\"" + EscapeWindowsQuotedContent(value) + "\"";
    }

    internal static string AppendSelectedFilesArgument(string existingArgs, IReadOnlyList<string>? selectedPaths)
    {
        if (selectedPaths == null || selectedPaths.Count == 0)
        {
            return existingArgs ?? "";
        }
        string filesArg = string.Join(" ", selectedPaths.Where(p => !string.IsNullOrEmpty(p)).Select(QuoteWindowsArgument));
        if (filesArg.Length == 0)
        {
            return existingArgs ?? "";
        }
        string trimmed = (existingArgs ?? "").Trim();
        return trimmed.Length == 0 ? filesArg : trimmed + " " + filesArg;
    }

    internal static string ExpandLaunchArguments(string template, ActionContextSnapshot ctx)
    {
        if (string.IsNullOrEmpty(template)) return "";
        return PlaceholderRegex.Replace(template, match =>
        {
            bool insideQuotes = IsInsideDoubleQuotes(template, match.Index);
            string key = match.Groups[1].Value.ToLowerInvariant();
            string firstFile = ctx.SelectedFilePaths.Count > 0 ? ctx.SelectedFilePaths[0] : "";
            return key switch
            {
                "filepath" => string.IsNullOrEmpty(firstFile)
                    ? ""
                    : (insideQuotes ? EscapeWindowsQuotedContent(firstFile) : QuoteWindowsArgument(firstFile)),
                "filepaths" => ctx.SelectedFilePaths.Count == 0
                    ? ""
                    : (insideQuotes
                        ? string.Join(" ", ctx.SelectedFilePaths.Select(EscapeWindowsQuotedContent))
                        : string.Join(" ", ctx.SelectedFilePaths.Select(QuoteWindowsArgument))),
                "folder" => string.IsNullOrEmpty(ctx.Folder)
                    ? ""
                    : (insideQuotes ? EscapeWindowsQuotedContent(ctx.Folder) : QuoteWindowsArgument(ctx.Folder)),
                "text" => string.IsNullOrEmpty(ctx.SelectedText)
                    ? ""
                    : (insideQuotes ? EscapeWindowsQuotedContent(ctx.SelectedText) : QuoteWindowsArgument(ctx.SelectedText)),
                "text_url" => Uri.EscapeDataString((ctx.SelectedText ?? "").Trim()),
                _ => match.Value
            };
        });
    }

    internal static string ExpandCommand(string template, ActionContextSnapshot ctx)
        => ExpandLaunchArguments(template, ctx);

    internal static string ExpandWebUrl(string template, ActionContextSnapshot ctx)
    {
        if (string.IsNullOrEmpty(template)) return "";
        return PlaceholderRegex.Replace(template, match =>
        {
            string key = match.Groups[1].Value.ToLowerInvariant();
            string firstFile = ctx.SelectedFilePaths.Count > 0 ? ctx.SelectedFilePaths[0] : "";
            return key switch
            {
                "text" or "text_url" => Uri.EscapeDataString((ctx.SelectedText ?? "").Trim()),
                "filepath" => Uri.EscapeDataString(firstFile),
                "filepaths" => Uri.EscapeDataString(string.Join("\n", ctx.SelectedFilePaths)),
                "folder" => Uri.EscapeDataString(ctx.Folder ?? ""),
                _ => match.Value
            };
        });
    }

    private static bool IsInsideDoubleQuotes(string text, int index)
    {
        bool inQuotes = false;
        for (int i = 0; i < index; i++)
        {
            if (text[i] == '"' && (i == 0 || text[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
        }
        return inQuotes;
    }
}
