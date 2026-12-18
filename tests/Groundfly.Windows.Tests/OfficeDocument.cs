using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

// Synthetic native OpenDocument files are both the input and the independent
// witness. No Office API, macros, clipboard or screen text drive the app.
internal sealed class OfficeDocument(string folder, bool spreadsheet)
{
    const string Odf = "urn:oasis:names:tc:opendocument:xmlns:";
    const string Mime = "application/vnd.oasis.opendocument.";
    const string Title = "DesignReview", Neighbour = "Owner";
    static readonly XNamespace Office = Odf+"office:1.0", Text = Odf+"text:1.0", Table = Odf+"table:1.0",
        Style = Odf+"style:1.0", Fo = Odf+"xsl-fo-compatible:1.0";

    internal string FileName { get; } = Path.Combine(folder, "Review-" + Guid.NewGuid().ToString("N") +
        (spreadsheet ? ".ods" : ".odt"));

    internal void Create()
    {
        string media = Mime + (spreadsheet ? "spreadsheet" : "text");
        string body = spreadsheet ? $"""
            <office:spreadsheet><table:table table:name="Review">
              <table:table-column table:number-columns-repeated="2"/>
              <table:table-row>
                <table:table-cell office:value-type="string"><text:p>{Title}</text:p></table:table-cell>
                <table:table-cell office:value-type="string"><text:p>{Neighbour}</text:p></table:table-cell>
              </table:table-row>
            </table:table></office:spreadsheet>
            """ : $"<office:text><text:p>{Title}</text:p></office:text>";
        using var archive = ZipFile.Open(FileName,ZipArchiveMode.Create);
        // OpenDocument requires the media type as the first, uncompressed member.
        void Add(string name, string content)
        {
            using var entry = archive.CreateEntry(name,CompressionLevel.NoCompression).Open();
            entry.Write(Encoding.UTF8.GetBytes(content));
        }
        Add("mimetype",media);
        Add("META-INF/manifest.xml",$"""
            <manifest:manifest xmlns:manifest="{Odf}manifest:1.0" manifest:version="1.2">
              <manifest:file-entry manifest:full-path="/" manifest:media-type="{media}" manifest:version="1.2"/>
              <manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>
            </manifest:manifest>
            """);
        Add("content.xml",$"""
            <office:document-content xmlns:office="{Office}" xmlns:text="{Text}" xmlns:table="{Table}" office:version="1.2">
              <office:automatic-styles/><office:body>{body}</office:body>
            </office:document-content>
            """);
    }

    internal bool Matches(bool bold)
    {
        // LibreOffice keeps its own write handle for the lifetime of the
        // document and may replace the file on Save. Inspect only the file
        // opened for this attempt, without taking a lock against its owner.
        using var snapshot = new FileStream(FileName,FileMode.Open,FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var archive = new ZipArchive(snapshot,ZipArchiveMode.Read);
        var entry = archive.GetEntry("content.xml");
        if (entry==null || entry.Length is <=0 or >2_000_000) return false;
        using var xml = entry.Open();
        var root = XDocument.Load(xml).Root;
        var styles = root?.Element(Office+"automatic-styles");
        var body = root?.Element(Office+"body");
        if (body==null || styles==null) return false;

        // Writer stores direct formatting on a span or on the paragraph.
        // Calc can store the same property on the cell itself.
        // Calc optimizes a one-row sheet by putting a shared cell style
        // on a (possibly repeated) column. A direct cell or row still wins.
        XAttribute? CellDefault(int column)
        {
            var table = body.Element(Office+"spreadsheet")?.Element(Table+"table");
            var fallback = Table+"default-cell-style-name";
            if (table?.Element(Table+"table-row")?.Attribute(fallback) is { } row) return row;
            foreach (var col in table?.Elements(Table+"table-column") ?? [])
            {
                column -= (int?)col.Attribute(Table+"number-columns-repeated") ?? 1;
                if (column<0) return col.Attribute(fallback);
            }
            return null;
        }
        bool Bold(XText run, int column)
        {
            foreach (var container in run.Ancestors())
            {
                var family = container.Name == Text+"span" ? "text" : container.Name == Text+"p" ? "paragraph" :
                    container.Name == Table+"table-cell" ? "table-cell" : null;
                if (family==null) continue;
                var name = container.Attribute(container.Name.Namespace+"style-name") ??
                    (family=="table-cell" ? CellDefault(column) : null);
                if (name==null) continue;
                var style = styles.Elements(Style+"style").SingleOrDefault(s =>
                    (string?)s.Attribute(Style+"name")==name.Value && (string?)s.Attribute(Style+"family")==family);
                if (style?.Element(Style+"text-properties")?.Attribute(Fo+"font-weight") is { } weight)
                    return weight.Value is "bold" or "700";
            }
            return false;
        }
        bool Verify(XElement paragraph, string value, bool expected, int column=0) =>
            paragraph.Value==value && paragraph.Descendants().All(x=>x.Name==Text+"span") &&
            paragraph.DescendantNodes().OfType<XText>().All(run=>Bold(run,column)==expected);
        if (!spreadsheet)
            return body.Element(Office+"text")?.Descendants(Text+"p").ToArray() is [var title] &&
                Verify(title,Title,bold);

        var row = body.Element(Office+"spreadsheet")?.Element(Table+"table")?.Element(Table+"table-row");
        if (row?.Elements(Table+"table-cell").Take(2).ToArray() is not [var a, var b] ||
            (int?)a.Attribute(Table+"number-columns-repeated") is >1) return false;
        return a.Elements(Text+"p").ToArray() is [var first] && Verify(first,Title,bold) &&
            b.Elements(Text+"p").ToArray() is [var second] && Verify(second,Neighbour,false,1);
    }
}
