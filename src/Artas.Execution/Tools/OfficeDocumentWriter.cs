using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Artas.Execution.Tools;

internal static partial class OfficeDocumentWriter
{
    public static bool CanWrite(string extension) => extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase);

    public static void Write(string path, string extension, string content)
    {
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            WriteDocx(path, content);
            return;
        }

        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            WriteXlsx(path, content);
            return;
        }

        if (extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase))
        {
            WritePptx(path, content, []);
            return;
        }

        throw new NotSupportedException(extension);
    }

    private static void WriteDocx(string path, string content)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        var body = new Body(content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => new Paragraph(new DocumentFormat.OpenXml.Wordprocessing.Run(new DocumentFormat.OpenXml.Wordprocessing.Text(line ?? string.Empty)))));
        main.Document = new Document(body);
        main.Document.Save();
    }

    private static void WriteXlsx(string path, string content)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new SheetData();
        uint rowIndex = 1;
        foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var row = new Row { RowIndex = rowIndex };
            var columns = line.Split('\t', StringSplitOptions.None);
            for (var columnIndex = 0; columnIndex < columns.Length; columnIndex++)
            {
                row.Append(new Cell(new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(columns[columnIndex])))
                {
                    CellReference = ColumnName(columnIndex) + rowIndex,
                    DataType = CellValues.InlineString,
                });
            }

            sheetData.Append(row);
            rowIndex++;
        }

        worksheetPart.Worksheet = new Worksheet(sheetData);
        workbookPart.Workbook = new Workbook(new Sheets(new Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1U,
            Name = "Sheet1",
        }));
        worksheetPart.Worksheet.Save();
        workbookPart.Workbook.Save();
    }

    public static void WritePresentation(string path, string content, IReadOnlyList<PresentationImageData> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count > 5 || images.Sum(image => (long)image.Bytes.Length) > 16L * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(images), "Presentation images are limited to 5 images and 16 MiB total.");
        }

        WriteDesignedPresentation(path, content, images);
    }

    private static void WritePptx(string path, string content, IReadOnlyList<PresentationImageData> images)
    {
        using (var resource = typeof(OfficeDocumentWriter).Assembly.GetManifestResourceStream("Artas.Execution.Resources.BlankPresentation.pptx") ?? throw new InvalidOperationException("Embedded blank presentation template is missing."))
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            resource.CopyTo(output);
        }

        using var document = PresentationDocument.Open(path, true);
        var presentationPart = document.PresentationPart!;
        var firstSlidePart = presentationPart.SlideParts.Single();
        var sections = PptxSections(content);
        var firstSlide = firstSlidePart.Slide!;
        var paletteSeed = sections[0].Count != 0 ? sections[0][0] : string.Empty;
        PopulateSlide(firstSlide, sections[0], 3U, images.Count != 0, paletteSeed);
        if (images.Count != 0)
        {
            InsertImage(firstSlidePart, images[0], 100U);
        }

        firstSlide.Save();
        AppendPptxSections(document, sections.Skip(1).ToList(), images, firstSlideImageOrdinal: 1, paletteSeed);
    }

    internal static List<IReadOnlyList<string>> PptxSections(string content)
    {
        if (content.Length > 200000)
        {
            throw new ArgumentOutOfRangeException(nameof(content), "PPTX text exceeds the bounded one-step writing limit.");
        }

        var sections = new List<List<string>> { new() };
        foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Trim() == "---")
            {
                sections.Add([]);
            }
            else
            {
                sections[^1].Add(line);
            }
        }

        var meaningful = sections
            .Select(section => section.Where(line => line.Trim().Length != 0).ToList())
            .Where(section => section.Count != 0)
            .Cast<IReadOnlyList<string>>()
            .ToList();
        if (meaningful.Count == 0)
        {
            meaningful.Add([string.Empty]);
        }

        if (meaningful.Count > 30)
        {
            throw new ArgumentOutOfRangeException(nameof(content), "PPTX is limited to 30 slides in one action.");
        }

        for (var index = 0; index < meaningful.Count; index++)
        {
            if (meaningful[index].Skip(1).Count() > 30)
            {
                throw new ArgumentOutOfRangeException(nameof(content), $"PPTX slide {index + 1} exceeds the 30-line bounded simple layout.");
            }
        }

        return meaningful;
    }

    internal static void AppendPptxSections(PresentationDocument document, IReadOnlyList<IReadOnlyList<string>> sections, IReadOnlyList<PresentationImageData>? images = null, int firstSlideImageOrdinal = 0, string? paletteSeed = null)
    {
        if (sections.Count == 0)
        {
            return;
        }

        var presentationPart = document.PresentationPart!;
        var slideIdList = presentationPart.Presentation!.SlideIdList!;
        var orderedParts = slideIdList.Elements<P.SlideId>()
            .Select(id => id.RelationshipId?.Value is { Length: > 0 } relationshipId ? presentationPart.GetPartById(relationshipId) as SlidePart : null)
            .Where(part => part is not null)
            .Cast<SlidePart>()
            .ToArray();
        var layoutPart = orderedParts.FirstOrDefault()?.SlideLayoutPart;
        if (orderedParts.Length == 0 || layoutPart is null)
        {
            throw new InvalidDataException("PPTX has no slide with a usable layout; text would be lost.");
        }

        if (orderedParts.Length + sections.Count > 100)
        {
            throw new InvalidDataException("PPTX would exceed the 100-slide safety limit after appending.");
        }

        var nextId = slideIdList.Elements<P.SlideId>().Select(id => (uint?)id.Id?.Value).Max() + 1 ?? 256U;
        for (var sectionIndex = 0; sectionIndex < sections.Count; sectionIndex++)
        {
            var section = sections[sectionIndex];
            var imageOrdinal = firstSlideImageOrdinal + sectionIndex;
            var image = images is not null && imageOrdinal < images.Count ? images[imageOrdinal] : null;
            var slidePart = presentationPart.AddNewPart<SlidePart>();
            slidePart.AddPart(layoutPart);
            slidePart.Slide = BlankSlideTemplate();
            PopulateSlide(slidePart.Slide, section, 3U, image is not null, paletteSeed);
            if (image is not null)
            {
                InsertImage(slidePart, image, 100U);
            }

            slidePart.Slide.Save();
            slideIdList.Append(new P.SlideId
            {
                Id = nextId++,
                RelationshipId = presentationPart.GetIdOfPart(slidePart),
            });
        }

        presentationPart.Presentation.Save();
    }

    private static P.Slide BlankSlideTemplate()
    {
        using var resource = typeof(OfficeDocumentWriter).Assembly.GetManifestResourceStream("Artas.Execution.Resources.BlankPresentation.pptx") ?? throw new InvalidOperationException("Embedded blank presentation template is missing.");
        using var archive = new ZipArchive(resource, ZipArchiveMode.Read);
        using var entry = archive.GetEntry("ppt/slides/slide1.xml")?.Open() ?? throw new InvalidOperationException("Embedded blank slide template is missing.");
        using var reader = new StreamReader(entry);
        var xml = reader.ReadToEnd();
        return new P.Slide(xml[xml.IndexOf("<p:sld", StringComparison.Ordinal)..]);
    }

    private static void PopulateSlide(P.Slide slide, IReadOnlyList<string> lines, uint bodyShapeId, bool reserveImageSpace = false, string? paletteSeed = null)
    {
        var title = lines.Count == 0 ? string.Empty : lines[0] ?? string.Empty;
        var palette = PresentationPalette.ForTitle(paletteSeed ?? title);
        var shapeTree = slide.Descendants<P.ShapeTree>().First();
        shapeTree.InsertAt(CreateRectangleShape(90U, "Artas Background", 0, 0, 9144000, 6858000, palette.Background), 2);
        shapeTree.InsertAt(CreateRectangleShape(91U, "Artas Accent", 0, 0, 145000, 6858000, palette.Accent), 3);
        var titleBody = slide.Descendants<P.TextBody>().First();
        titleBody.RemoveAllChildren<A.Paragraph>();
        titleBody.Append(new A.Paragraph(new A.Run(TitleRunProperties(), DrawingText(title))));
        var bodyLines = lines.Skip(1).ToArray();
        if (bodyLines.Length == 0)
        {
            return;
        }

        shapeTree.Append(CreateTextShape(bodyShapeId, bodyLines, reserveImageSpace, palette));
    }

    private static A.RunProperties TitleRunProperties() =>
        new(new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }), new A.LatinFont { Typeface = "Segoe UI" })
        {
            FontSize = 2900,
            Bold = true,
        };

    private static A.RunProperties BodyRunProperties(PresentationPalette palette) =>
        new(new A.SolidFill(new A.RgbColorModelHex { Val = palette.Text }), new A.LatinFont { Typeface = "Segoe UI" })
        {
            FontSize = 1550,
        };

    private static P.Shape CreateRectangleShape(uint shapeId, string name, long x, long y, long width, long height, string color) =>
        new(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = shapeId, Name = name },
                new P.NonVisualShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = x, Y = y },
                    new A.Extents { Cx = width, Cy = height }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                new A.SolidFill(new A.RgbColorModelHex { Val = color }),
                new A.Outline(new A.NoFill())));

    private static A.Text DrawingText(string value)
    {
        var text = new A.Text(value);
        text.SetAttribute(new OpenXmlAttribute("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve"));
        return text;
    }

    private static P.Shape CreateTextShape(uint shapeId, IEnumerable<string> lines, bool reserveImageSpace, PresentationPalette palette)
    {
        var textBody = new P.TextBody(
            new A.BodyProperties { Wrap = A.TextWrappingValues.Square },
            new A.ListStyle());
        foreach (var line in lines)
        {
            textBody.Append(new A.Paragraph(new A.Run(BodyRunProperties(palette), DrawingText(line ?? string.Empty)))
            {
                ParagraphProperties = new A.ParagraphProperties { SpaceAfter = new A.SpaceAfter(new A.SpacingPoints { Val = 900 }) },
            });
        }

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = shapeId, Name = "Artas Body" },
                new P.NonVisualShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = 685800L, Y = 1550000L },
                    new A.Extents { Cx = reserveImageSpace ? 4550000L : 7772400L, Cy = 4650000L }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                new A.NoFill(),
                new A.Outline(new A.NoFill())),
            textBody);
    }

    private sealed record PresentationPalette(string Background, string Accent, string Text)
    {
        private static readonly PresentationPalette[] Palettes =
        [
            new("101828", "38BDF8", "E5EAF2"),
            new("18122B", "A78BFA", "EEEAF8"),
            new("10261F", "34D399", "E5F4EC"),
            new("2B1710", "FB923C", "F8EEE5"),
        ];

        public static PresentationPalette ForTitle(string title)
        {
            var normalized = title.ToLowerInvariant();
            if (normalized.Contains("косм", StringComparison.Ordinal) || normalized.Contains("планет", StringComparison.Ordinal) || normalized.Contains("звезд", StringComparison.Ordinal) || normalized.Contains("space", StringComparison.Ordinal))
            {
                return Palettes[1];
            }

            if (normalized.Contains("природ", StringComparison.Ordinal) || normalized.Contains("эколог", StringComparison.Ordinal) || normalized.Contains("лес", StringComparison.Ordinal) || normalized.Contains("nature", StringComparison.Ordinal))
            {
                return Palettes[2];
            }

            if (normalized.Contains("истори", StringComparison.Ordinal) || normalized.Contains("культур", StringComparison.Ordinal) || normalized.Contains("искусств", StringComparison.Ordinal) || normalized.Contains("history", StringComparison.Ordinal))
            {
                return Palettes[3];
            }

            var hash = 0;
            foreach (var character in title)
            {
                hash = unchecked((hash * 31) + character);
            }

            return Palettes[(int)((uint)hash % (uint)Palettes.Length)];
        }
    }

    private static void InsertImage(SlidePart slidePart, PresentationImageData image, uint shapeId, long frameX = 5250000L, long frameY = 1600000L, long maxWidth = 3300000L, long maxHeight = 4300000L)
    {
        var imagePartType = image.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ? ImagePartType.Png : ImagePartType.Jpeg;
        var imagePart = slidePart.AddImagePart(imagePartType);
        using (var stream = new MemoryStream(image.Bytes, writable: false))
        {
            imagePart.FeedData(stream);
        }

        var width = maxWidth;
        var height = Math.Max(1L, width * image.Height / Math.Max(1, image.Width));
        if (height > maxHeight)
        {
            height = maxHeight;
            width = Math.Max(1L, height * image.Width / Math.Max(1, image.Height));
        }

        var relationshipId = slidePart.GetIdOfPart(imagePart);
        slidePart.Slide!.Descendants<P.ShapeTree>().First().Append(new P.Picture(
            new P.NonVisualPictureProperties(
                new P.NonVisualDrawingProperties { Id = shapeId, Name = "Artas Image" },
                new P.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.BlipFill(
                new A.Blip { Embed = relationshipId },
                new A.Stretch(new A.FillRectangle())),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = frameX + (maxWidth - width)/2, Y = frameY + (maxHeight - height)/2 },
                    new A.Extents { Cx = width, Cy = height }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })));
    }

    internal static string ColumnName(int zeroBasedIndex)
    {
        var index = zeroBasedIndex + 1;
        var name = string.Empty;
        while (index > 0)
        {
            index--;
            name = (char)('A' + index % 26) + name;
            index /= 26;
        }

        return name;
    }
}
