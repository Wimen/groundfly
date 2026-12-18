using System.Text;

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

    public const int PageLimit=12;
    public static int PageIndex(string id) => id switch
    {
        ['p', >= '1' and <= '9'] => id[1]-'1',
        ['p','1', >= '0' and <= '2'] => 9+id[2]-'0',
        _ => -1
    };

    // Apply the same exclusions when reading a native control and when
    // constructing an observation. No label can grant permission to act.
    static readonly string[] SkipPageTerms=[
        "download","upload","attachment","install","export","delete","remove","erase","logout","signout",
        "login","signin","signup","register","account","auth","session","subscribe",
        "payment","checkout","billing","purchase","buy","order","cart","transfer","donate","send",
        "submit","confirm","approve","redeem","reset","revoke","redirect","tracking","advert","sponsor",
        "disable","activate","cancel","invite","accept","allow","consent","execute","destroy",
        "下载","上传","导出","安装","删除","移除","退出","登录","注册","注销","账户","账号","支付","付款",
        "购买","下单","转账","发送","提交","确认","同意","授权","重置","广告","赞助"
    ];

    public static bool PageLabel(string? text)
    {
        if (text==null || text!=text.Trim() || !DesktopCommand.Literal(text,80)) return false;
        var value=text.Normalize(NormalizationForm.FormKC);
        if (value.IndexOfAny(['/', '\\', '@', '<', '>', '=', '{', '}', '?', '#', ':'])>=0 ||
            value.Contains("www.",StringComparison.OrdinalIgnoreCase) || value.Count(char.IsDigit)>4) return false;
        // Short numeric choices are common on native selectors.
        if (DraftHint.Sensitive(string.Concat(value.Where(c=>!char.IsDigit(c))))) return false;
        var compact=string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return compact.Length!=0 && !SkipPageTerms.Any(w=>compact.Contains(w,StringComparison.Ordinal));
    }

    internal static bool ValidControls(Collaboration.PageControl[] rows)
    {
        if (rows.Length>PageLimit || rows.Any(row=>row==null || !PageLabel(row.Label) ||
            !(row is {Role:"link",Parent:null,Selected:false} || row.Role=="option" && PageLabel(row.Parent))))
            return false;
        // The null-parent group contains links. Every other group is a
        // native single-select, even when only its current value is visible.
        foreach (var group in rows.GroupBy(r=>r.Parent?.Normalize(NormalizationForm.FormKC),StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key!=null && (group.Count(r=>r.Selected)!=1 || group.Any(r=>r.Parent!=group.First().Parent)))
                return false;
            if (group.Select(r=>r.Label.Normalize(NormalizationForm.FormKC))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count()!=group.Count()) return false;
        }
        return true;
    }

    // Called only after the entire option group has been validated.
    internal static bool Matches(Collaboration.PageControl[] rows,DesktopCommand command)
    {
        int i=PageIndex(command.Value);
        return i>=0 && i<rows.Length && !rows[i].Selected && (command.Action,rows[i].Role) is
            (DesktopAction.OpenLink,"link") or (DesktopAction.ChooseOption,"option");
    }
}
