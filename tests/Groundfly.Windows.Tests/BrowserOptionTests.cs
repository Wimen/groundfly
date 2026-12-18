using System.Windows;
using Groundfly.Windows;
using static Groundfly.Windows.BrowserSearch;

internal static class BrowserOptionTests
{
    internal static void Run()
    {
        if (!PageHit(1,2,2,1) || !PageHit(1,2,2,2) || PageHit(1,2,2,3) ||
            PageHit(1,2,3,1) || PageHit(1,2,3,2) || PageHit(1,0,0,1) || PageHit(1,1,1,1))
            throw new InvalidOperationException("A stale renderer or unrelated window supplied a page hit");
        Entry Row(string label,string proof,bool selected=false,string parent="Units",int x=10) =>
            new(PageKind.Option,label,parent,selected,new Rect(x,60,180,28),proof);
        var metric=Row("Metric","1",true);
        var imperial=Row("Imperial","2");
        var old=Row("Metric","1");
        var next=Row("Imperial","2",true);
        Entry[] before=[metric,imperial], after=[old,next];
        if (!CompleteOptions(before,"Metric") || !SelectionChanged(before,imperial,after) ||
            CompleteOptions([],"Metric") || CompleteOptions([metric],"Metric") ||
            CompleteOptions(before,"Other") || CompleteOptions([metric,next],"Metric") ||
            CompleteOptions([old,imperial],"Metric") ||
            CompleteOptions([metric,Row("ＭＥＴＲＩＣ","2")],"Metric") ||
            CompleteOptions([metric,Row("Imperial","2",parent:"Other")],"Metric") ||
            CompleteOptions([metric,Row("Password","2")],"Metric") ||
            CompleteOptions([metric,Row("Buy","2")],"Metric") ||
            CompleteOptions([metric,new(PageKind.Link,"Imperial","Units",false,imperial.Bounds,"2")],"Metric") ||
            CompleteOptions([metric,..Enumerable.Range(1,PageLimit).Select(i=>Row($"Unit {i}",i.ToString()))],"Metric"))
            throw new InvalidOperationException("Invalid, ambiguous or incomplete options passed the single-select gate");

        if (SelectionChanged(before,imperial,before) || SelectionChanged(before,metric,after) ||
            SelectionChanged(before,Row("Imperial","2"),after) ||
            SelectionChanged(before,imperial,[next,old]) ||
            SelectionChanged(before,imperial,[old]) ||
            SelectionChanged(before,imperial,[metric,next]) ||
            SelectionChanged(before,imperial,[old,Row("Imperial","replacement",true)]) ||
            SelectionChanged(before,imperial,[old,Row("Imperial","2",true,x:12)]) ||
            SelectionChanged(before,imperial,[old,Row("Imperial","2",true,parent:"Other")]))
            throw new InvalidOperationException("Another control or a stale selection supplied readback");

        Catalog catalog=new("stamp","reader.test","caption",default,123,new Rect(0,0,800,600),null,before);
        void Refused(Entry row,bool confirmed)
        {
            try { ChooseOption(null!,catalog,row,null!,default,confirmed); }
            catch (DesktopDispatch.InputChanged) { return; }
            throw new InvalidOperationException("An unconfirmed, selected or foreign option reached the browser");
        }
        Refused(imperial,false);
        Refused(metric,true);
        Refused(Row("Imperial","2"),true);
        if (!catalog.Take(imperial) || catalog.Take(imperial))
            throw new InvalidOperationException("Invalid requests consumed or reused a selection");
        Console.WriteLine("PASS / complete single-select groups, exact one-use confirmation and matching readback");
    }

    internal static void CheckFixture(Catalog catalog)
    {
        var rows=catalog.Rows.Where(r=>r.Kind==PageKind.Option).ToArray();
        if (rows is not [{ Parent:"Units",Label:"Metric",Selected:true }] || catalog.Take(rows[0]))
            throw new InvalidOperationException($"The collapsed native select was not isolated ({rows.Length} entries)");
        Console.WriteLine("PASS / native select current value only, no popup expansion or ARIA imitation");
    }
}
