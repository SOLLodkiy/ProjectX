using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ADHDWindows.Setup.Ui
{
    /// <summary>Палитра, спрайты и шрифты программы. Установщик хранит их внутри себя.</summary>
    internal static class PixelArt
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private static readonly Dictionary<string, uint> Colors = LoadPalette();

        /// <summary>Пиксели атласа. Объявлены раньше спрайтов: поля заполняются по порядку, и загрузка спрайтов задаёт это значение.</summary>
        public static uint[] Atlas { get; private set; } = new uint[0];

        public static readonly Dictionary<string, Sprite> Sprites = LoadSprites();
        public static readonly Font Body = LoadFont("body.json");
        public static readonly Font Title = LoadFont("title.json");

        public static int AtlasWidth { get; private set; }

        public static uint Color(string name) => Colors[name];

        private static Dictionary<string, object> Read(string name)
        {
            using (var reader = new StreamReader(Open(name), Encoding.UTF8))
            {
                var text = Regex.Replace(reader.ReadToEnd(), @"^\s*//.*$", "", RegexOptions.Multiline);
                return (Dictionary<string, object>)Json.DeserializeObject(text);
            }
        }

        private static Stream Open(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;

        private static IEnumerable<Dictionary<string, object>> List(Dictionary<string, object> file, string name) =>
            ((object[])file[name]).Cast<Dictionary<string, object>>();

        private static Dictionary<string, uint> LoadPalette() => List(Read("palette.json"), "colors").ToDictionary(
            color => (string)color["name"],
            color => 0xFF000000u | uint.Parse(((string)color["hex"]).TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

        private static Dictionary<string, Sprite> LoadSprites()
        {
            using (var stream = Open("atlas.png"))
            {
                var bitmap = new FormatConvertedBitmap(
                    new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0],
                    PixelFormats.Bgra32,
                    null,
                    0);
                AtlasWidth = bitmap.PixelWidth;
                Atlas = new uint[bitmap.PixelWidth * bitmap.PixelHeight];
                bitmap.CopyPixels(Atlas, AtlasWidth * 4, 0);
            }

            return List(Read("atlas.json"), "sprites").ToDictionary(
                sprite => (string)sprite["name"],
                sprite => new Sprite(
                    (int)sprite["x"], (int)sprite["y"], (int)sprite["width"], (int)sprite["height"], (int)sprite["slice"], (int)sprite["frames"]));
        }

        private static Font LoadFont(string name)
        {
            var file = Read(name);
            return new Font(
                (int)file["lineHeight"],
                List(file, "glyphs").ToDictionary(
                    glyph => (char)(int)glyph["code"],
                    glyph => new Glyph(
                        (int)glyph["advance"],
                        (int)glyph["offsetX"],
                        (int)glyph["offsetY"],
                        ((object[])glyph["rows"]).Cast<string>().ToArray())));
        }
    }

    internal sealed class Sprite
    {
        public Sprite(int x, int y, int width, int height, int slice, int frames)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Slice = slice;
            Frames = frames;
        }

        public int X { get; }

        public int Y { get; }

        public int Width { get; }

        public int Height { get; }

        public int Slice { get; }

        public int Frames { get; }
    }

    internal sealed class Glyph
    {
        public Glyph(int advance, int offsetX, int offsetY, string[] rows)
        {
            Advance = advance;
            OffsetX = offsetX;
            OffsetY = offsetY;
            Rows = rows;
        }

        public int Advance { get; }

        public int OffsetX { get; }

        public int OffsetY { get; }

        public string[] Rows { get; }
    }

    internal sealed class Font
    {
        private readonly Dictionary<char, Glyph> _glyphs;

        public Font(int lineHeight, Dictionary<char, Glyph> glyphs)
        {
            LineHeight = lineHeight;
            _glyphs = glyphs;
        }

        public int LineHeight { get; }

        public Glyph Glyph(char symbol) => _glyphs.TryGetValue(symbol, out var glyph) ? glyph : _glyphs['?'];

        public int Measure(string text) => text.Sum(symbol => Glyph(symbol).Advance);

        public List<string> Wrap(string text, int width)
        {
            var lines = new List<string>();
            foreach (var paragraph in text.Split('\n'))
            {
                var line = "";
                foreach (var word in paragraph.Split(' '))
                {
                    var next = line.Length == 0 ? word : line + " " + word;
                    if (Measure(next) > width && line.Length > 0)
                    {
                        lines.Add(line);
                        next = word;
                    }

                    line = next;
                }

                lines.Add(line);
            }

            return lines;
        }

        /// <summary>Путь, который не помещается, сокращается в середине: видны диск и последняя папка.</summary>
        public string Shorten(string text, int width)
        {
            if (Measure(text) <= width)
            {
                return text;
            }

            const string dots = "...";
            var head = Math.Min(3, text.Length);
            var tail = text.Length - head;
            while (tail > 1 && Measure(text.Substring(0, head) + dots + text.Substring(text.Length - tail)) > width)
            {
                tail--;
            }

            return text.Substring(0, head) + dots + text.Substring(text.Length - tail);
        }
    }

    /// <summary>Холст из пикселей арта. Увеличивается на экране целое число раз.</summary>
    internal sealed class PixelSurface
    {
        public PixelSurface(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new uint[width * height];
        }

        public int Width { get; }

        public int Height { get; }

        public uint[] Pixels { get; }

        public static uint Mix(uint from, uint to, double share)
        {
            var part = (int)(Math.Max(0, Math.Min(1, share)) * 256);
            uint Channel(int shift) => (uint)((((from >> shift) & 255) * (256 - part) + ((to >> shift) & 255) * part) >> 8) << shift;
            return 0xFF000000u | Channel(16) | Channel(8) | Channel(0);
        }

        public void Set(int x, int y, uint color)
        {
            if ((uint)x < (uint)Width && (uint)y < (uint)Height && color >> 24 != 0)
            {
                Pixels[(y * Width) + x] = color;
            }
        }

        public void Blend(int x, int y, uint color, double share)
        {
            if ((uint)x < (uint)Width && (uint)y < (uint)Height)
            {
                var index = (y * Width) + x;
                Pixels[index] = Mix(Pixels[index], color, share);
            }
        }

        public void Fill(int x, int y, int width, int height, uint color)
        {
            for (var row = y; row < y + height; row++)
            {
                for (var column = x; column < x + width; column++)
                {
                    Set(column, row, color);
                }
            }
        }

        public void Draw(string name, int x, int y, int frame = 0)
        {
            var sprite = PixelArt.Sprites[name];
            var left = sprite.X + (frame % sprite.Frames * sprite.Width);
            for (var row = 0; row < sprite.Height; row++)
            {
                for (var column = 0; column < sprite.Width; column++)
                {
                    Set(x + column, y + row, PixelArt.Atlas[((sprite.Y + row) * PixelArt.AtlasWidth) + left + column]);
                }
            }
        }

        /// <summary>Рамка: углы сохраняют размер, края и середина растягиваются.</summary>
        public void Frame(string name, int x, int y, int width, int height)
        {
            var sprite = PixelArt.Sprites[name];
            int Source(int position, int size, int length) =>
                position < sprite.Slice ? position
                : position >= size - sprite.Slice ? length - (size - position)
                : sprite.Slice + ((position - sprite.Slice) % Math.Max(1, length - (2 * sprite.Slice)));

            for (var row = 0; row < height; row++)
            {
                var sourceY = sprite.Y + Source(row, height, sprite.Height);
                for (var column = 0; column < width; column++)
                {
                    Set(x + column, y + row, PixelArt.Atlas[(sourceY * PixelArt.AtlasWidth) + sprite.X + Source(column, width, sprite.Width)]);
                }
            }
        }

        /// <param name="color">Цвет по строке символа: так рисуются надписи с переливом.</param>
        public void Text(Font font, string text, int x, int y, Func<int, uint> color, int scale = 1)
        {
            foreach (var symbol in text)
            {
                var glyph = font.Glyph(symbol);
                for (var row = 0; row < glyph.Rows.Length; row++)
                {
                    for (var column = 0; column < glyph.Rows[row].Length; column++)
                    {
                        if (glyph.Rows[row][column] != '#')
                        {
                            continue;
                        }

                        for (var part = 0; part < scale * scale; part++)
                        {
                            var line = ((glyph.OffsetY + row) * scale) + (part / scale);
                            Set(x + ((glyph.OffsetX + column) * scale) + (part % scale), y + line, color(line));
                        }
                    }
                }

                x += glyph.Advance * scale;
            }
        }

        public void Text(Font font, string text, int x, int y, string color)
        {
            var value = PixelArt.Color(color);
            Text(font, text, x, y, _ => value);
        }
    }
}
