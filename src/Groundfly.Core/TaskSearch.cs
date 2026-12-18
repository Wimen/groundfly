namespace Groundfly.Core;

// A browser search is limited to plain words drawn from the current request.
// Titles are observation data. They cannot supply a URL, a new query or a key.
public static class TaskSearch
{
    public static bool Valid(string? text)
    {
        if (text is not { Length: >= 2 and <= 72 } || text.Trim() != text || text.Contains("  ") ||
            !text.Any(char.IsLetter) || text.Any(c => c != ' ' && !char.IsLetterOrDigit(c))) return false;
        return text.Split(' ',2)[0].ToLowerInvariant() is not
            ("cmd" or "powershell" or "pwsh" or "bash" or "wscript" or "cscript" or "mshta" or "javascript" or "localhost");
    }

    public static bool FromRequest(string goal,string query)
    {
        if (!Valid(query) || !DesktopCommand.Literal(goal,256)) return false;
        int offset=0;
        foreach (string word in query.Split(' '))
        {
            int index=goal.IndexOf(word,offset,StringComparison.OrdinalIgnoreCase);
            if (index<0) return false;
            offset=index+word.Length;
        }
        return true;
    }

    public static int ResultIndex(string id) => id switch
    {
        ['r', >= '1' and <= '9'] => id[1]-'1',
        "r10" => 9,
        _ => -1
    };
}
