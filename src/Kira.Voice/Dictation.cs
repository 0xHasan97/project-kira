using System.Text.RegularExpressions;
using Kira.Core;

namespace Kira.Voice;

/// <summary>
/// Voxa-style dictation text pipeline, ported from Voxa's app.asar (finish / basic / applyDict / applySnips / MODES).
/// Pure functions so they can be checked without a microphone.
/// </summary>
public static class Dictation
{
    public static readonly (string Id, string Name)[] Modes =
    [
        ("clean", "Clean"), ("email", "Email"), ("chat", "Chat"), ("prompt", "AI prompt"), ("notes", "Notes"), ("raw", "Raw")
    ];

    // Voxa's filler filter.
    private static readonly Regex Fill = new(@"\b(um+|uh+|erm|uhm|you know|i mean|sort of|kind of)\b[,.]?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Voxa MODES prompts (clean, email, chat, prompt, notes).</summary>
    public static string StylePrompt(string mode) => mode.ToLowerInvariant() switch
    {
        "clean" => "Clean up this dictated text: remove filler words (um, uh, like, you know), false starts and repetitions, fix punctuation, capitalization and obvious mis-hearings. Keep the speaker's wording, tone and meaning. If the speaker corrects themselves (\"no wait, I mean…\"), keep only the correction.",
        "email" => "Turn this dictated text into a polished, friendly, professional email body. Use short paragraphs. Keep every fact and request. Do not invent a subject, names or a signature that were not said.",
        "chat" => "Turn this dictated text into a short, casual chat message for Slack or a text. Lowercase is fine, no greeting or sign-off, keep it brief and natural.",
        "prompt" => "Turn this dictated text into a clear, well-structured prompt for an AI coding assistant. Keep every requirement, file name and technical term exactly. Use short paragraphs or a numbered list of steps where it helps. Do not add requirements that were not said.",
        "notes" => "Turn this dictated text into concise bullet-point notes using \"- \" bullets. Keep every fact, number, name and action item.",
        _ => ""
    };

    public static string ApplyRules(string s, IEnumerable<DictationRule>? rules)
    {
        if (rules is null) return s;
        foreach (var r in rules)
        {
            if (string.IsNullOrWhiteSpace(r.From)) continue;
            var from = Regex.Escape(r.From.Trim());
            s = Regex.Replace(s, $@"\b{from}\b[.!]?", r.To ?? "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return s;
    }

    public static string ApplyDictionary(string s, IEnumerable<DictationRule>? rules) => ApplyRules(s, rules);

    public static string ApplySnippets(string s, IEnumerable<DictationRule>? rules) => ApplyRules(s, rules);

    /// <summary>Voxa basic clean-up: fillers out, spacing and punctuation fixed, sentence case, closing period.</summary>
    public static string BasicClean(string s)
    {
        s = Fill.Replace(s, "");
        s = Regex.Replace(s, @"\s+([,.!?;:])", "$1");
        s = Regex.Replace(s, @"\s{2,}", " ").Trim();
        if (s.Length == 0) return s;
        s = char.ToUpperInvariant(s[0]) + s[1..];
        if (!Regex.IsMatch(s, @"[.!?]$")) s += ".";
        return s;
    }

    /// <summary>Spoken punctuation inside a dictation phrase ("hello comma world" -> "hello, world").</summary>
    public static string SpokenPunctuation(string s)
    {
        var map = new (string Say, string Write)[]
        {
            ("new paragraph", "\n\n"), ("new line", "\n"),
            ("exclamation mark", "!"), ("question mark", "?"), ("full stop", "."), ("period", "."),
            ("comma", ","), ("semicolon", ";"), ("colon", ":"), ("open bracket", "("), ("close bracket", ")"),
        };
        foreach (var (say, write) in map)
        {
            s = Regex.Replace(s, $@"(?:^|\s){Regex.Escape(say)}(?=\s|$|[,.!?])", write, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return s;
    }

    // Whole-utterance dictation commands (Voxa "press enter", "new line", "select all"...).
    private static readonly Dictionary<string, (string Kind, ushort Vk)> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["press enter"] = ("key", 0x0D), ["enter"] = ("key", 0x0D), ["press tab"] = ("key", 0x09),
        ["press escape"] = ("key", 0x1B), ["press backspace"] = ("key", 0x08), ["press delete"] = ("key", 0x2E),
        ["select all"] = ("ctrl", 0x41), ["copy"] = ("ctrl", 0x43), ["paste"] = ("ctrl", 0x56),
        ["undo"] = ("ctrl", 0x5A), ["redo"] = ("ctrl", 0x59), ["save"] = ("ctrl", 0x53),
    };

    /// <summary>Returns true when the whole phrase is a keyboard command; kind is "key" or "ctrl".</summary>
    public static bool TryCommand(string text, out string kind, out ushort vk)
    {
        var t = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
        // "new line"/"new paragraph" handled as text writes in SpokenPunctuation.
        if (Commands.TryGetValue(t, out var c)) { kind = c.Kind; vk = c.Vk; return true; }
        kind = ""; vk = 0; return false;
    }

    public static bool IsDeleteThat(string text)
    {
        var t = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
        return t is "scratch that" or "delete that" or "delete this" or "undo that";
    }

    public static int Words(string s) =>
        string.IsNullOrWhiteSpace(s) ? 0 : s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>"Hey Kira, make this formal" -> (true, "make this formal"). Uses the configured wake word.</summary>
    public static (bool IsCommand, string Instruction) MatchWake(string text, string wake)
    {
        var w = string.IsNullOrWhiteSpace(wake) ? "kira" : wake.Trim();
        var m = Regex.Match(text, $@"^\s*(?:hey|ok|okay)?[,]?\s*{Regex.Escape(w)}[,.!]?\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success) return (false, text.Trim());
        var rest = text[m.Length..].Trim();
        return rest.Length == 0 ? (false, text.Trim()) : (true, rest);
    }

    /// <summary>Prompt for Voxa-style command mode: rewrite the selected text, or write new text.</summary>
    public static string CommandPrompt(string instruction, string selection) =>
        selection.Length > 0
            ? $"You are a writing assistant inside a dictation app. Apply this spoken instruction to the selected text and return ONLY the rewritten text, nothing else.\nInstruction: {instruction}\nSelected text:\n\"\"\"{selection}\"\"\""
            : $"You are a writing assistant inside a dictation app. Do what this spoken instruction asks and return ONLY the text to insert at the cursor, nothing else (no preamble, no quotes).\nInstruction: {instruction}";

    public static string CleanReply(string reply)
    {
        var t = (reply ?? "").Trim();
        if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '\'' && t[^1] == '\''))) t = t[1..^1].Trim();
        return t;
    }
}
