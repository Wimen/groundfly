using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;

internal static class ChangedControlTests
{
    internal static void Run()
    {
        var client=new Rect(-1640,-320,1600,1000);
        var outer=new Rect(-1648,-356,1616,1044);
        var scope=new ControlScope(120,23,456,true,outer,client,144);
        WindowFrame Image(int width,int height,byte value=255)
        {
            var pixels=new byte[800*500];
            for (int y=50;y<50+height;y++) Array.Fill(pixels,value,800*y+45,width);
            var image=BitmapSource.Create(800,500,96,96,PixelFormats.Gray8,null,pixels,800);
            image.Freeze();
            return new([1],image,outer) { Scope=scope };
        }

        var before=Image(0,0);
        var after=Image(100,18);
        var area=ChangedControl.Difference(before,after);
        if (area!=new Rect(-1550,-220,200,36) || CollaborationView.OnlyCaret(before.Preview,after.Preview) ||
            !CollaborationView.OnlyCaret(before.Preview,Image(4,66).Preview) ||
            CollaborationView.OnlyCaret(before.Preview,Image(5,66).Preview))
            throw new InvalidOperationException("Incorrect scaled client or caret projection");
        foreach (var invalid in new[] { before,Image(4,66),Image(100,18,8),Image(100,155),Image(520,18),
            after with { Scope=scope with { Dpi=96 } }, after with { Scope=scope with { ProcessStart=123 } },
            after with { Scope=scope with { Client=new(-1639,-320,1600,1000) } } })
            if (!ChangedControl.Difference(before,invalid).IsEmpty)
                throw new InvalidOperationException("A stale, ambiguous or unchanged frame produced an observation");

        var button=new LocalControl([100,55],"container",null,ControlType.Button,"Waiting",
            new(-1580,-240,260,72),true);
        var fresh=button with { Name="A527814", Id=[100,55] };
        var toggle=button with { Role=ControlType.CheckBox,Name="Agenda" };
        LocalControl[] Rows(bool complete,params LocalControl[] controls) =>
            new ControlSnapshot(scope,controls,complete,controls.Length,default,null,null).ObservationRows();
        if (ChangedControl.Unique(Rows(true,button),area)!=button ||
            ChangedControl.Unique(Rows(true,button,toggle),area)!=null ||
            ChangedControl.Unique(Rows(true,button),Rect.Empty)!=null ||
            ChangedControl.Unique(Rows(true,button),new Rect(-1600,-220,120,30))!=null ||
            Rows(false,button).Length!=0 || Rows(true,button,button with { Id=[110],Name="WAITING" }).Length!=0 ||
            Rows(true,button,toggle with { Popup="dialog" }).Length!=0)
            throw new InvalidOperationException("An ambiguous or incomplete control tree supplied a label");
        foreach (var unsafeRow in new[] { button with { Enabled=false }, button with { Id=[] },
            button with { Role=ControlType.Edit },button with { Role=ControlType.Hyperlink },
            button with { Role=ControlType.Text }, button with { Name=null },button with { Name="\u202eA" },
            button with { Name="A\nB" },button with { Name=new string('x',65) },
            button with { Bounds=new(-1650,-240,240,72) } })
            if (Rows(true,unsafeRow).Length!=0)
                throw new InvalidOperationException("Unusable control included in observation");

        if (ChangedControl.Detail(button,null,fresh,null)!="按钮「A527814」" ||
            ChangedControl.Detail(button,null,button,null)!=null ||
            ChangedControl.Detail(toggle,false,toggle,true)!="复选框「Agenda」已勾选" ||
            ChangedControl.Detail(toggle,true,toggle,true)!=null || ChangedControl.Detail(toggle,null,toggle,true)!=null ||
            ChangedControl.Detail(toggle,true,toggle,null)!=null)
            throw new InvalidOperationException("Hover, unreadable toggle or unchanged state treated as new content");
        foreach (var stale in new[] { fresh with { Id=[101,55] }, fresh with { Parent="another" },
            fresh with { Bounds=area },fresh with { Role=ControlType.CheckBox } })
            if (ChangedControl.Detail(button,null,stale,null)!=null)
                throw new InvalidOperationException("A changed control identity reused another control's baseline");
        Console.WriteLine("PASS / visually changed buttons and checkboxes require a unique stable identity and state");
    }
}
