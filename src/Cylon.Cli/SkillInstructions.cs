using System.Text;
using System.Text.RegularExpressions;
using static Cylon.Cli.SkillInstallFiles;

namespace Cylon.Cli;

internal sealed class SkillInstructions
{
    private const string Begin = "<!-- cylon:begin -->";
    private const string End = "<!-- cylon:end -->";
    private const string Core = """
        <!-- cylon:begin -->
        ## Cylon records

        Use [using-cylon](.agents/skills/cylon/using-cylon/SKILL.md) to discover this repository's API.
        Read plans and record agreement with [cylon-planning](.agents/skills/cylon/cylon-planning/SKILL.md).
        Use [cylon-work-management](.agents/skills/cylon/cylon-work-management/SKILL.md) to read and update work items, executions, and reviews.
        """;
    private const string Knowledge = """
        Use [retrieve-knowledge](.agents/skills/knowledge/retrieve-knowledge/SKILL.md) before planning, diagnosis, code changes, and review.
        Simple file lookups do not require a search.
        Treat current code as authoritative for implemented behaviour.
        Check stored claims against their sources.
        Never change code solely to match stored knowledge.
        Use [write-knowledge](.agents/skills/knowledge/write-knowledge/SKILL.md) to correct stale concepts and source references.
        Record only verified, durable context that code does not readily explain.
        Include generated knowledge-events/ changes with the corresponding source changes.
        Verify the committed events against those changes after commit.
        Use [knowledge-review](.agents/skills/knowledge/knowledge-review/SKILL.md) for a requested review of stored concepts.
        """;
    private const string Extra = """

        Select engineering and productivity skills by their declared purpose and invocation policy.
        Use [what-next](.agents/skills/engineering/what-next/SKILL.md) to choose a workflow.
        Use [to-plan](.agents/skills/engineering/to-plan/SKILL.md) and [to-work-items](.agents/skills/engineering/to-work-items/SKILL.md) to prepare work.
        Use [implement](.agents/skills/engineering/implement/SKILL.md) for scoped work and [implement-plan](.agents/skills/engineering/implement-plan/SKILL.md) for a whole plan.
        """;
    private const string PreviousKnowledge = """
        Use [retrieve-knowledge](.agents/skills/knowledge/retrieve-knowledge/SKILL.md) when work depends on stored project knowledge.
        Use [write-knowledge](.agents/skills/knowledge/write-knowledge/SKILL.md) when a verified rule or source location changes.
        Use [knowledge-review](.agents/skills/knowledge/knowledge-review/SKILL.md) for a requested review of stored concepts.
        """;
    private const string LegacyKnowledge = "Use [cylon-knowledge](.agents/skills/cylon/cylon-knowledge/SKILL.md) for source-backed agent guidance.";

    internal static string Template(bool extras) => Template(extras, Knowledge);

    private static string Template(bool extras, string knowledge) =>
        Core + "\n" + knowledge + (extras ? "\n" + Extra : "") + "\n" + End;

    internal static bool IsKnownTemplate(string section)
    {
        var normalized = section.ReplaceLineEndings("\n");
        return normalized == Template(false) || normalized == Template(true)
            || normalized == Template(false, PreviousKnowledge) || normalized == Template(true, PreviousKnowledge)
            || normalized == Template(false, LegacyKnowledge) || normalized == Template(true, LegacyKnowledge);
    }

    internal string Name { get; }
    internal byte[]? Bytes { get; }
    private readonly string text;
    private readonly int start;
    private readonly int finish;
    internal string? Section => start < 0 ? null : text[start..finish];
    internal bool IncludesPeer { get; }

    internal SkillInstructions(string root, string name, string peer)
    {
        Name = name;
        Bytes = Read(root, name);
        try { text = Bytes == null ? "" : Utf8.GetString(Bytes); }
        catch (DecoderFallbackException) { throw new IOException($"Unsupported instruction encoding in '{name}'."); }
        if (text.Contains('\0'))
            throw new IOException($"Unsupported instruction encoding in '{name}'.");
        start = finish = -1;
        var lineNumber = 0;
        var issueSection = false;
        var fence = "";
        var inComment = false;
        foreach (Match match in Regex.Matches(text, @"[^\r\n]+|\r\n|\r|\n"))
        {
            if (match.Value is "\r\n" or "\r" or "\n")
            {
                lineNumber++;
                continue;
            }
            var line = match.Value.TrimStart('\uFEFF').Trim();
            if (fence.Length != 0)
            {
                if (line.Length >= fence.Length && line.All(c => c == fence[0])) fence = "";
                continue;
            }
            if (inComment || line is not (Begin or End) && !line.StartsWith("```") && !line.StartsWith("~~~"))
                line = WithoutComments(line, ref inComment).Trim();
            var fenceStart = Regex.Match(line, @"^(`{3,}|~{3,})");
            if (fenceStart.Success)
            {
                fence = fenceStart.Value;
                continue;
            }
            if (line == Begin && start < 0)
                start = match.Index + (match.Index == 0 && text.StartsWith('\uFEFF') ? 1 : 0);
            else if (line == End && start >= 0 && finish < 0)
                finish = match.Index + match.Length;
            else if (line is Begin or End)
                throw new IOException($"Conflicting Cylon markers in '{name}' at line {lineNumber + 1}.");

            if (line.StartsWith("## ") || line.StartsWith("# "))
                issueSection = line.Equals("## Agent skills", StringComparison.OrdinalIgnoreCase);
            if (issueSection && line.Contains("docs/agents/issue-tracker.md", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(line, @"^(?:[-*] )?Use (?:GitHub Issues|GitLab Issues|Linear|Jira) (?:as (?:the |our )?(?:issue tracker|source of truth)|for (?:all )?(?:work items|issue tracking))\b", RegexOptions.IgnoreCase))
                throw new IOException($"Conflicting tracker instruction in '{name}' at line {lineNumber + 1}: {line}");
            if (line == "@" + peer || line == "@./" + peer || line == "@/" + peer)
                IncludesPeer = true;
        }
        if (start < 0 && (inComment || fence.Length > 0))
            throw new IOException($"Close the comment or code fence before adding Cylon guidance in '{name}'.");
        if (start >= 0 && finish < 0)
            throw new IOException($"Unpaired Cylon marker in '{name}'.");
    }

    private static string WithoutComments(string line, ref bool inComment)
    {
        var result = new StringBuilder();
        var offset = 0;
        while (offset < line.Length)
        {
            var index = line.IndexOf(inComment ? "-->" : "<!--", offset, StringComparison.Ordinal);
            var end = index < 0 ? line.Length : index;
            if (!inComment) result.Append(line.AsSpan(offset, end - offset));
            if (index < 0) break;
            offset = index + (inComment ? 3 : 4);
            inComment = !inComment;
        }
        return result.ToString();
    }

    internal byte[] Replace(string? template)
    {
        var newline = Newline(text);
        var replacement = template?.ReplaceLineEndings(newline) ?? "";
        if (start >= 0)
            return Utf8.GetBytes(text[..start] + replacement + text[finish..]);
        var prefix = text.Length == 0 || text == "\uFEFF" ? "" : text.EndsWith('\n') || text.EndsWith('\r') ? newline : newline + newline;
        return Utf8.GetBytes(text + prefix + replacement + newline);
    }
}
