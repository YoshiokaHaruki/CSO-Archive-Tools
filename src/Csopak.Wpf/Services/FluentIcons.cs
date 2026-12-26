using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace Csopak.Wpf.Services;

// Selected Microsoft Fluent System Icons, pinned in Assets/Fluent and embedded in the EXE.
// Each selected 16px regular SVG contains a single path with no transforms.
public static class FluentIcons
{
    public static Geometry Folder { get; } = Load("folder");
    public static Geometry FolderOpen { get; } = Load("folder_open");
    public static Geometry Archive { get; } = Load("archive");
    public static Geometry Refresh { get; } = Load("arrow_clockwise");
    public static Geometry Search { get; } = Load("search");
    public static Geometry ExtractSelected { get; } = Load("arrow_download");
    public static Geometry ExtractCurrent { get; } = Load("document_arrow_down");
    public static Geometry ExtractAll { get; } = Load("folder_open_down");
    public static Geometry Settings { get; } = CreateSettingsIcon();
    public static Geometry Audio { get; } = Load("speaker_2");
    public static Geometry Image { get; } = Load("image");
    public static Geometry Text { get; } = Load("document_text");
    public static Geometry Object { get; } = Load("cube");
    public static Geometry Texture { get; } = Load("image_multiple");
    public static Geometry Video { get; } = Load("video");
    public static Geometry Table { get; } = Load("table");
    public static Geometry Database { get; } = Load("database");
    public static Geometry Other { get; } = Load("document");
    public static Geometry Back { get; } = Load("arrow_left");

    public static IReadOnlyList<Geometry> All { get; } =
    [
        Folder, FolderOpen, Archive, Refresh, Search, ExtractSelected, ExtractCurrent, ExtractAll,
        Settings, Audio, Image, Text, Object, Texture, Video, Table, Database, Other, Back
    ];

    // Application-owned gear geometry; the remaining icons are embedded Fluent assets.
    private static Geometry CreateSettingsIcon()
    {
        var outline = new StreamGeometry();
        using (var context = outline.Open())
        {
            for (int i = 0; i < 32; i++)
            {
                double angle = (i - 0.5) * Math.PI / 16;
                double radius = i % 4 is 1 or 2 ? 7.5 : 5.8;
                var point = new System.Windows.Point(8 + radius * Math.Cos(angle), 8 + radius * Math.Sin(angle));
                if (i == 0) context.BeginFigure(point, true, true);
                else context.LineTo(point, true, false);
            }
        }
        var gear = new GeometryGroup { FillRule = FillRule.EvenOdd };
        gear.Children.Add(outline);
        gear.Children.Add(new EllipseGeometry(new System.Windows.Point(8, 8), 2.5, 2.5));
        gear.Freeze();
        return gear;
    }

    private static Geometry Load(string name)
    {
        string resource = $"Csopak.Wpf.Fluent.ic_fluent_{name}_16_regular.svg";
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded Fluent icon: {resource}");
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        var svg = XDocument.Load(reader);
        var paths = svg.Descendants().Where(element => element.Name.LocalName == "path").ToList();
        if (paths.Count != 1 || paths[0].Attribute("d")?.Value is not { Length: > 0 } pathData)
            throw new InvalidDataException($"Unsupported Fluent icon geometry: {resource}");
        Geometry geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
