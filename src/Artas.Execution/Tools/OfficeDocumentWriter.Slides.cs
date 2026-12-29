using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Artas.Execution.Tools;

internal static partial class OfficeDocumentWriter
{
    // Geometry is in points on a 960 × 540 slide. Every title and diagram is editable.
    private const long Point = 12700;
    private static void WriteDesignedPresentation(string path, string content, IReadOnlyList<PresentationImageData> images)
    {
        var sections = PptxSections(content);
        using (var resource = typeof(OfficeDocumentWriter).Assembly.GetManifestResourceStream("Artas.Execution.Resources.BlankPresentation.pptx")!)
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            resource.CopyTo(output);

        using var document = PresentationDocument.Open(path, true);
        var part = document.PresentationPart!;
        var first = part.SlideParts.Single();
        var layout = first.SlideLayoutPart!;
        var ids = part.Presentation!.SlideIdList!;
        part.Presentation.SlideSize = new P.SlideSize { Cx = 960 * (int)Point, Cy = 540 * (int)Point };
        var palette = PresentationPalette.ForTitle(sections[0][0]);
        for (var index = 0; index < sections.Count; index++)
        {
            var slide = index == 0 ? first : part.AddNewPart<SlidePart>();
            if (index != 0)
            {
                slide.AddPart(layout);
                slide.Slide = BlankSlideTemplate();
                ids.Append(new P.SlideId { Id = (uint)(512 + index), RelationshipId = part.GetIdOfPart(slide) });
            }
            var image = images.FirstOrDefault(x => x.SlideIndex == index)
                ?? (index < images.Count && images[index].SlideIndex < 0 ? images[index] : null);
            Compose(slide, sections[index], index, sections.Count, palette, image);
            slide.Slide!.Save();
        }
        part.Presentation.Save();
    }

    private static void Compose(SlidePart part, IReadOnlyList<string> lines, int page, int count,
        PresentationPalette palette, PresentationImageData? image)
    {
        var tree = part.Slide!.Descendants<P.ShapeTree>().First();
        tree.RemoveAllChildren<P.Shape>();
        uint id = 2;
        var title = lines[0];
        var entries = lines.Skip(1).ToArray();
        var sources = title.StartsWith("Источники и ограничения",StringComparison.Ordinal);
        var dark = page == 0 || (!sources && page % 3 == 0);
        var paper = dark ? palette.Background : "F8F8F6";
        var ink = dark ? "F7F9FD" : palette.Background;
        var muted = dark ? palette.Text : "424C60";
        var accent = dark ? palette.Accent : palette.Background;
        void Rule(string name, int x, int y, int width, int height, string fill) =>
            tree.Append(CreateRectangleShape(id++,name,x*Point,y*Point,width*Point,height*Point,fill));
        void Text(string name, string text, int x, int y, int width, int height, int size, string color, bool bold = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            var body = new P.TextBody(new A.BodyProperties(new A.NormalAutoFit())
            {
                LeftInset = 0, RightInset = 0, TopInset = 0, BottomInset = 0, Wrap = A.TextWrappingValues.Square,
            },new A.ListStyle());
            foreach (var line in text.Split('\n'))
            {
                var props = new A.RunProperties(new A.SolidFill(new A.RgbColorModelHex { Val = color }),
                    new A.LatinFont { Typeface = "Segoe UI" }) { FontSize = size * 100, Bold = bold, Language = "ru-RU" };
                body.Append(new A.Paragraph(new A.Run(props,DrawingText(line))));
            }
            tree.Append(new P.Shape(
                new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = id++, Name = name },
                    new P.NonVisualShapeDrawingProperties { TextBox = true },new P.ApplicationNonVisualDrawingProperties()),
                new P.ShapeProperties(new A.Transform2D(new A.Offset { X = x*Point, Y = y*Point },
                    new A.Extents { Cx = width*Point, Cy = height*Point }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                    new A.NoFill(),new A.Outline(new A.NoFill())),body));
        }
        Rule("Фон",0,0,960,540,paper);
        Rule("Линия",48,498,864,1,dark ? "43516C" : "D6DCE5");
        Rule("Прогресс",48,498,864*(page+1)/count,2,palette.Accent);
        Text("Страница",string.Create(CultureInfo.InvariantCulture,$"{page+1:00}  /  {count:00}"),843,506,75,24,11,muted);
        if (page == 0)
        {
            var span = image is null ? 548 : 440;
            if (image is null)
            {
                // Three editable concentric orbits keep an offline cover visually balanced.
                for (var n=0; n<4; n++)
                {
                    var r = 116 - n*24;
                    var ring = CreateRectangleShape(id++, "Орбита", (754-r)*Point, (244-r)*Point,
                        2*r*Point, 2*r*Point, palette.Accent);
                    var style = ring.ShapeProperties!;
                    style.GetFirstChild<A.PresetGeometry>()!.Preset = A.ShapeTypeValues.Ellipse;
                    style.GetFirstChild<A.SolidFill>()!.Remove();
                    style.GetFirstChild<A.Outline>()!.Remove();
                    style.Append(new A.Outline(new A.SolidFill(new A.RgbColorModelHex {Val=palette.Accent}))
                        { Width = 12000 + n*5000 });
                    tree.Append(ring);
                    var dot = CreateRectangleShape(id++, "Спутник", (748 + (n%2 == 0 ? 1 : -1)*r)*Point,
                        238*Point, 12*Point,12*Point,palette.Accent);
                    dot.ShapeProperties!.GetFirstChild<A.PresetGeometry>()!.Preset = A.ShapeTypeValues.Ellipse;
                    tree.Append(dot);
                }
            }
            Rule("Акцент",48,65,58,6,palette.Accent);
            Text("Название",title,48,100,span,title.Length < 40 ? 125 : 185,title.Length > 60 ? 34 : 43,ink,true);
            Text("Подзаголовок",string.Join("\n",entries),50,title.Length < 40 ? 240 : 309,span,155,19,muted);
            if (image is not null) InsertImage(part,image,100,516*Point,38*Point,404*Point,420*Point);
            return;
        }

        Text("Заголовок",title,48,30,864,92,title.Length > 70 ? 25 : 31,ink,true);
        if (sources || entries.Length > 6)
        {
            var split = entries.Length <= 6 ? entries.Length : (entries.Length+1)/2;
            var columns = split == entries.Length ? 1 : 2;
            for (var n=0; n<columns; n++)
                Text("Ссылки",string.Join("\n",entries.Skip(n*split).Take(split)),48+n*438,135,
                    columns == 1 ? 864 : 418,344,14,muted);
            return;
        }
        if (entries.Length == 0) return;
        var photoLeft = page % 2 == 0 && image is not null;
        if (image is not null)
            InsertImage(part,image,100,(photoLeft?48:541)*Point,132*Point,371*Point,340*Point);
        var x = photoLeft ? 450 : 48;
        var width = image is null ? 864 : 462;
        var timeline = title.Contains("этап",StringComparison.OrdinalIgnoreCase) || title.Contains("истори",StringComparison.OrdinalIgnoreCase)
            || entries.All(s => s.TrimStart('•',' ').Take(4).Count(char.IsDigit) == 4);
        var columnsMode = image is null && entries.Length is 2 or 3 && !timeline && entries.All(s=>s.Length<125);
        var step = 344/entries.Length;
        if (timeline) Rule("Шкала",x+5,139,2,step*(entries.Length-1)+12,palette.Accent);
        for (var i=0; i<entries.Length; i++)
        {
            var item = entries[i].TrimStart('•',' ');
            if (columnsMode)
            {
                var column = width/entries.Length;
                var left = x+i*column;
                Rule("Разделитель",left,151,column-28,3,palette.Accent);
                Text("Номер",(i+1).ToString("00",CultureInfo.InvariantCulture),left,173,column-28,68,35,accent,true);
                Text("Тезис",item,left,258,column-26,214,20,ink);
            }
            else
            {
                var y = 132+step*i;
                Rule("Метка",x,y+8,12,timeline?12:4,palette.Accent);
                var size = entries.Length > 4 || item.Length > 110 ? 16 : 20;
                Text("Тезис",item,x+26,y,width-26,step-6,size,ink);
            }
        }
    }

    internal static void VerifyPresentation(string path, int expected)
    {
        using var file = PresentationDocument.Open(path,false);
        var part = file.PresentationPart ?? throw new InvalidDataException("Нет данных презентации.");
        var ids = part.Presentation!.SlideIdList?.Elements<P.SlideId>().ToArray() ?? [];
        if (ids.Length != expected || part.SlideParts.Count() != expected || new OpenXmlValidator().Validate(file).Any())
            throw new InvalidDataException("Не прошла проверка структуры или числа слайдов PPTX.");
        foreach (var id in ids)
        {
            var slide = ((SlidePart)part.GetPartById(id.RelationshipId!)).Slide!;
            if (string.IsNullOrWhiteSpace(slide.InnerText))
                throw new InvalidDataException("Обнаружен пустой слайд.");
        }
    }
}
