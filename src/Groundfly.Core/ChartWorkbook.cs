using System.IO.Compression;
using System.Text;

namespace Groundfly.Core;

// The WPF preview and Excel package use the same series and chart state.
// All XML strings and cell locations are internal constants. No user text,
// external relationships, macros or existing Office documents are accepted.
public static class ChartWorkbook
{
    public static ReadOnlySpan<int> Data => [118, 193, 151, 226, 252, 322];
    public static string Accent(Target color) => color switch
    {
        Target.Blue => "3465DF", Target.Orange => "E17424", _ => throw new ArgumentException(nameof(color))
    };

    public static void Write(Stream destination, Chart chart)
    {
        var legend = chart.Legend switch
        {
            Target.Right => "r", Target.Bottom => "b", _ => throw new ArgumentException(nameof(chart))
        };
        var color = Accent(chart.Color);
        var bar = chart.Kind switch
        {
            Target.Bar => true, Target.Line => false, _ => throw new ArgumentException(nameof(chart))
        };
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, true);
        void Part(string name, string xml)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }
        void Links(string path, params (string Type, string Target)[] items)
        {
            var xml = new StringBuilder("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
            for (int i = 0; i < items.Length; i++)
                xml.Append($"""<Relationship Id="rId{i + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/{items[i].Type}" Target="{items[i].Target}"/>""");
            Part(path, xml.Append("</Relationships>").ToString());
        }
        Part("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
             <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
             <Default Extension="xml" ContentType="application/xml"/>
             <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
             <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
             <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
             <Override PartName="/xl/drawings/drawing1.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/>
             <Override PartName="/xl/charts/chart1.xml" ContentType="application/vnd.openxmlformats-officedocument.drawingml.chart+xml"/>
            </Types>
            """);
        Links("_rels/.rels", ("officeDocument", "xl/workbook.xml"));
        Links("xl/_rels/workbook.xml.rels", ("worksheet", "worksheets/sheet1.xml"), ("styles", "styles.xml"));
        Links("xl/worksheets/_rels/sheet1.xml.rels", ("drawing", "../drawings/drawing1.xml"));
        Links("xl/drawings/_rels/drawing1.xml.rels", ("chart", "../charts/chart1.xml"));
        Part("xl/workbook.xml", """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
             <sheets><sheet name="月报" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        Part("xl/styles.xml", """
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
             <fonts count="3">
              <font><sz val="11"/><color rgb="FF19324A"/><name val="Microsoft YaHei UI"/></font>
              <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Microsoft YaHei UI"/></font>
              <font><b/><sz val="18"/><color rgb="FF19324A"/><name val="Microsoft YaHei UI"/></font>
             </fonts>
             <fills count="4"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>
              <fill><patternFill patternType="solid"><fgColor rgb="FF234E77"/></patternFill></fill>
              <fill><patternFill patternType="solid"><fgColor rgb="FFEBF3FB"/></patternFill></fill></fills>
             <borders count="1"><border/></borders>
             <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
             <cellXfs count="4">
              <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
              <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFill="1" applyFont="1" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>
              <xf numFmtId="0" fontId="0" fillId="3" borderId="0" xfId="0" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>
              <xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1" applyAlignment="1"><alignment vertical="center"/></xf>
             </cellXfs>
             <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """);
        var rows = new StringBuilder();
        var months = new StringBuilder();
        var values = new StringBuilder();
        for (int i = 0; i < Data.Length; i++)
        {
            int row = i + 5;
            rows.Append($"""<row r="{row}"><c r="B{row}" s="2" t="inlineStr"><is><t>{i + 1} 月</t></is></c><c r="C{row}" s="2"><v>{Data[i]}</v></c></row>""");
            months.Append($"""<c:pt idx="{i}"><c:v>{i + 1} 月</c:v></c:pt>""");
            values.Append($"""<c:pt idx="{i}"><c:v>{Data[i]}</c:v></c:pt>""");
        }
        Part("xl/worksheets/sheet1.xml", $"""
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
             <sheetViews><sheetView showGridLines="0" workbookViewId="0"/></sheetViews>
             <sheetFormatPr defaultRowHeight="23"/>
             <cols><col min="1" max="1" width="3" customWidth="1"/><col min="2" max="3" width="16" customWidth="1"/><col min="4" max="4" width="3" customWidth="1"/></cols>
             <sheetData>
              <row r="2" ht="34" customHeight="1"><c r="B2" s="3" t="inlineStr"><is><t>每月新增用户</t></is></c></row>
              <row r="4"><c r="B4" s="1" t="inlineStr"><is><t>月份</t></is></c><c r="C4" s="1" t="inlineStr"><is><t>新增用户</t></is></c></row>
              {rows}
              <row r="12"><c r="B12" s="1" t="inlineStr"><is><t>合计</t></is></c><c r="C12" s="1"><f>SUM(C5:C10)</f><v>{Data.ToArray().Sum()}</v></c></row>
              <row r="17"><c r="B17" t="inlineStr"><is><t>示例数据（人）    /    修改 C5 到 C10 的数值，图表会随之更新。</t></is></c></row>
             </sheetData>
             <mergeCells count="2"><mergeCell ref="B2:N2"/><mergeCell ref="B17:N17"/></mergeCells>
             <drawing r:id="rId1"/>
            </worksheet>
            """);
        Part("xl/drawings/drawing1.xml", """
            <xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing"
                xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
             <xdr:twoCellAnchor>
              <xdr:from><xdr:col>4</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>3</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>
              <xdr:to><xdr:col>14</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>15</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>
              <xdr:graphicFrame macro="">
               <xdr:nvGraphicFramePr><xdr:cNvPr id="2" name="新增用户"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>
               <xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm>
               <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart">
                <c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" r:id="rId1"/>
               </a:graphicData></a:graphic>
              </xdr:graphicFrame>
              <xdr:clientData/>
             </xdr:twoCellAnchor>
            </xdr:wsDr>
            """);
        var type = bar ? "barChart" : "lineChart";
        var grouping = bar ? """<c:barDir val="col"/><c:grouping val="clustered"/>""" : """<c:grouping val="standard"/>""";
        var paint = $"""<a:solidFill><a:srgbClr val="{color}"/></a:solidFill>""";
        var series = bar ? $"<c:spPr>{paint}</c:spPr>" :
            $"""<c:spPr><a:ln w="34925">{paint}</a:ln></c:spPr><c:marker><c:symbol val="circle"/><c:size val="6"/><c:spPr>{paint}</c:spPr></c:marker>""";
        Part("xl/charts/chart1.xml", $"""
            <c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
             <c:chart><c:autoTitleDeleted val="1"/><c:plotArea><c:layout/>
              <c:{type}>{grouping}
               <c:ser><c:idx val="0"/><c:order val="0"/>
                <c:tx><c:strRef><c:f>'月报'!$C$4</c:f><c:strCache><c:ptCount val="1"/><c:pt idx="0"><c:v>新增用户</c:v></c:pt></c:strCache></c:strRef></c:tx>
                {series}
                <c:cat><c:strRef><c:f>'月报'!$B$5:$B$10</c:f><c:strCache><c:ptCount val="6"/>{months}</c:strCache></c:strRef></c:cat>
                <c:val><c:numRef><c:f>'月报'!$C$5:$C$10</c:f><c:numCache><c:formatCode>General</c:formatCode><c:ptCount val="6"/>{values}</c:numCache></c:numRef></c:val>
               </c:ser>
               <c:dLbls><c:dLblPos val="{(bar ? "outEnd" : "t")}"/><c:showLegendKey val="0"/><c:showVal val="1"/><c:showCatName val="0"/><c:showSerName val="0"/></c:dLbls>
               <c:axId val="1"/><c:axId val="2"/>
              </c:{type}>
              <c:catAx><c:axId val="1"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:axPos val="b"/><c:crossAx val="2"/></c:catAx>
              <c:valAx><c:axId val="2"/><c:scaling><c:orientation val="minMax"/><c:min val="0"/></c:scaling><c:axPos val="l"/><c:majorGridlines/><c:crossAx val="1"/><c:crossBetween val="between"/></c:valAx>
             </c:plotArea><c:legend><c:legendPos val="{legend}"/><c:overlay val="0"/></c:legend><c:plotVisOnly val="1"/></c:chart>
            </c:chartSpace>
            """);
    }
}
