namespace ADHDWindows.Setup.Ui
{
    /// <summary>
    /// Живая картинка установщика: ночной город из окон Windows, дождь из монеток и сундук, вокруг которого растёт гора золота.
    /// </summary>
    internal sealed class Banner
    {
        private const int CoinSize = 16;
        private const int GroundHeight = 11;
        private const int TitleScale = 3;
        private const int MaxCoins = 40;
        private const double Gravity = 190;
        private const double CoinFps = 14;

        /// <summary>Порядок Байера 4×4: плавный переход цвета из пикселей.</summary>
        private static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        private readonly int _left;
        private readonly int _top;
        private readonly int _width;
        private readonly int _height;
        private readonly uint[] _sky;
        private readonly List<Coin> _coins = new List<Coin>();
        private readonly List<Spark> _sparks = new List<Spark>();
        private readonly List<int[]> _stars = new List<int[]>();
        private readonly List<int[]> _lights = new List<int[]>();
        private readonly Random _random = new Random(27);
        private double _time;
        private double _spawn;
        private double _heap;

        public Banner(int left, int top, int width, int height)
        {
            _left = left;
            _top = top;
            _width = width;
            _height = height;
            _sky = new uint[width * height];
            PaintSky();
            PaintCity(_height - GroundHeight - 4, 14, 30, PixelSurface.Mix(Named("violetDark"), Named("night"), 0.45), false);
            PaintCity(_height - GroundHeight, 8, 24, PixelSurface.Mix(Named("night"), Named("ink"), 0.35), true);
            PaintGround();
        }

        /// <summary>Сколько золота в горе: от 0 до 1. Гора догоняет это значение плавно.</summary>
        public double Heap { get; set; }

        /// <summary>Монеток в секунду с неба.</summary>
        public double Rain { get; set; }

        /// <summary>Монеток в секунду из сундука.</summary>
        public double Fountain { get; set; }

        private int ChestX => (_width / 2) - 16;

        private int GroundY => _height - GroundHeight;

        public void Advance(double seconds)
        {
            _time += seconds;
            _heap += (Heap - _heap) * Math.Min(1, seconds * 4);
            _spawn += seconds * (Rain + Fountain);
            while (_spawn >= 1)
            {
                _spawn--;
                if (_coins.Count < MaxCoins)
                {
                    Spawn();
                }
            }

            for (var index = _coins.Count - 1; index >= 0; index--)
            {
                var coin = _coins[index];
                coin.SpeedY += Gravity * seconds;
                coin.X += coin.SpeedX * seconds;
                coin.Y += coin.SpeedY * seconds;
                var floor = GroundY + 4 - HeapHeight((int)coin.X + (CoinSize / 2)) - CoinSize;
                if (coin.SpeedY > 0 && coin.Y >= floor)
                {
                    coin.Y = floor;
                    if (coin.Bounced)
                    {
                        _coins.RemoveAt(index);
                        Burst(coin.X + (CoinSize / 2), coin.Y + (CoinSize / 2));
                        continue;
                    }

                    coin.Bounced = true;
                    coin.SpeedY *= -0.45;
                }
            }

            _sparks.RemoveAll(spark => (spark.Age += seconds) > 0.45);
        }

        public void Draw(PixelSurface surface)
        {
            for (var y = 0; y < _height; y++)
            {
                Array.Copy(_sky, y * _width, surface.Pixels, ((_top + y) * surface.Width) + _left, _width);
            }

            DrawStars(surface);
            foreach (var coin in _coins.Where(coin => !coin.Front))
            {
                DrawCoin(surface, coin);
            }

            DrawTitle(surface);
            DrawHeap(surface);
            DrawGlow(surface);
            surface.Draw("chest", _left + ChestX, _top + GroundY - 27);
            DrawHeapFront(surface);
            foreach (var coin in _coins.Where(coin => coin.Front))
            {
                DrawCoin(surface, coin);
            }

            foreach (var spark in _sparks)
            {
                var distance = 2 + (int)(spark.Age * 16);
                var color = Named(spark.Age < 0.2 ? "white" : "gold");
                Put(surface, (int)spark.X - distance, (int)spark.Y, color);
                Put(surface, (int)spark.X + distance, (int)spark.Y, color);
                Put(surface, (int)spark.X, (int)spark.Y - distance, color);
                Put(surface, (int)spark.X, (int)spark.Y + distance, color);
            }
        }

        private static uint Named(string color) => PixelArt.Color(color);

        private static double Noise(int x, int y)
        {
            var hash = unchecked((uint)((x * 374761393) + (y * 668265263)));
            hash = unchecked((hash ^ (hash >> 13)) * 1274126177);
            return (hash ^ (hash >> 16)) % 1000 / 1000.0;
        }

        private void PaintSky()
        {
            var ramp = new[] { "ink", "night", "panel", "violetDark", "violet", "pink", "amber" }.Select(Named).ToArray();
            var stops = new[] { 0, 0.22, 0.45, 0.68, 0.86, 0.97, 1.1 };
            for (var y = 0; y < _height; y++)
            {
                for (var x = 0; x < _width; x++)
                {
                    var level = ((double)y / GroundY) + ((Bayer[((y & 3) * 4) + (x & 3)] - 7.5) / 16 * 0.07);
                    var step = 0;
                    while (step < stops.Length - 2 && level > stops[step + 1])
                    {
                        step++;
                    }

                    // Ступени вместо гладкого перехода: так небо остаётся пиксельным.
                    var share = Math.Round((level - stops[step]) / (stops[step + 1] - stops[step]) * 3) / 3;
                    _sky[(y * _width) + x] = PixelSurface.Mix(ramp[step], ramp[step + 1], share);
                }
            }

            for (var index = 0; index < 46; index++)
            {
                _stars.Add(new[] { _random.Next(_width), _random.Next(GroundY / 2), _random.Next(100) });
            }
        }

        /// <summary>Дома — силуэты окон Windows: с заголовком, крестиком и светящимися квадратиками внутри.</summary>
        private void PaintCity(int bottom, int minHeight, int maxHeight, uint color, bool lights)
        {
            var edge = PixelSurface.Mix(color, Named("line"), 0.55);
            for (var x = -_random.Next(8); x < _width;)
            {
                var width = _random.Next(15, 32);
                var height = _random.Next(minHeight, maxHeight);
                for (var row = 0; row < height + GroundHeight; row++)
                {
                    for (var column = 0; column < width; column++)
                    {
                        Paint(x + column, bottom - height + row, row == 0 || row == 4 ? edge : color);
                    }
                }

                Paint(x + width - 3, bottom - height + 2, Named("red"));
                Paint(x + width - 5, bottom - height + 2, edge);
                for (var row = 7; lights && row < height - 2; row += 4)
                {
                    for (var column = 3; column < width - 4; column += 4)
                    {
                        if (_random.Next(100) < 42)
                        {
                            _lights.Add(new[] { x + column, bottom - height + row, _random.Next(100) });
                        }
                    }
                }

                x += width + _random.Next(1, 4);
            }
        }

        private void PaintGround()
        {
            for (var y = GroundY; y < _height; y++)
            {
                for (var x = 0; x < _width; x++)
                {
                    var depth = y - GroundY;
                    Paint(x, y, depth == 0 ? Named("line")
                        : depth == 1 ? Named("panelHi")
                        : Noise(x / 2, y) > 0.82 ? Named("panelHi")
                        : Named("panel"));
                }
            }
        }

        private void Paint(int x, int y, uint color)
        {
            if (x >= 0 && x < _width && y >= 0 && y < _height)
            {
                _sky[(y * _width) + x] = color;
            }
        }

        private void Put(PixelSurface surface, int x, int y, uint color)
        {
            if (x >= 0 && x < _width && y >= 0 && y < _height)
            {
                surface.Set(_left + x, _top + y, color);
            }
        }

        private void DrawStars(PixelSurface surface)
        {
            foreach (var star in _stars)
            {
                var light = 0.5 + (0.5 * Math.Sin((_time * (1 + (star[2] % 3))) + star[2]));
                surface.Blend(_left + star[0], _top + star[1], Named("text"), light);
                if (star[2] < 12 && light > 0.75)
                {
                    foreach (var side in new[] { -1, 1 })
                    {
                        surface.Blend(_left + Math.Max(0, Math.Min(_width - 1, star[0] + side)), _top + star[1], Named("mist"), 0.6);
                        surface.Blend(_left + star[0], _top + Math.Max(0, star[1] + side), Named("mist"), 0.6);
                    }
                }
            }

            foreach (var light in _lights)
            {
                // Окна гаснут и загораются по очереди, а не мигают все сразу.
                if (Math.Sin((_time * 0.5) + (light[2] * 1.7)) > -0.6)
                {
                    var color = Named(light[2] % 5 == 0 ? "blue" : "gold");
                    Put(surface, light[0], light[1], color);
                    Put(surface, light[0] + 1, light[1], color);
                    Put(surface, light[0], light[1] + 1, PixelSurface.Mix(color, Named("bronze"), 0.5));
                    Put(surface, light[0] + 1, light[1] + 1, PixelSurface.Mix(color, Named("bronze"), 0.5));
                }
            }
        }

        private void DrawTitle(PixelSurface surface)
        {
            const string title = "ADHDWindows";
            var font = PixelArt.Title;
            var x = _left + ((_width - (font.Measure(title) * TitleScale)) / 2) + 1;
            var y = _top + 11;
            var ink = Named("ink");
            for (var shiftY = -2; shiftY <= 5; shiftY++)
            {
                for (var shiftX = -2; shiftX <= 2; shiftX++)
                {
                    if (Math.Abs(shiftX) + Math.Abs(Math.Min(0, shiftY)) < 4)
                    {
                        surface.Text(font, title, x + shiftX, y + shiftY, _ => ink, TitleScale);
                    }
                }
            }

            // Толщина букв снизу, затем лицо с переливом и бликом, который пробегает по надписи.
            var side = Named("bronze");
            surface.Text(font, title, x, y + 3, _ => side, TitleScale);
            surface.Text(font, title, x, y + 2, _ => side, TitleScale);
            surface.Text(font, title, x, y, line => Named(line < 3 ? "text" : line < 12 ? "gold" : "amber"), TitleScale);

            var shine = (int)(_time * 130 % 620) - 60;
            for (var row = 0; row < 7 * TitleScale; row++)
            {
                for (var column = 0; column < 10; column++)
                {
                    var pixelX = _left + shine + column - (row / 2);
                    if (pixelX < _left || pixelX >= _left + _width)
                    {
                        continue;
                    }

                    var current = surface.Pixels[((y + row) * surface.Width) + pixelX];
                    if (current == Named("gold") || current == Named("amber"))
                    {
                        surface.Set(pixelX, y + row, Named(column < 7 ? "text" : "white"));
                    }
                }
            }
        }

        private int HeapHeight(int x)
        {
            var distance = (x - (_width / 2)) / 78.0;
            var height = 25 * _heap * Math.Exp(-distance * distance * 1.6);
            return height < 1 ? 0 : (int)(height + (Noise(x / 3, 5) * 2 * _heap));
        }

        private void DrawHeap(PixelSurface surface)
        {
            for (var x = 0; x < _width; x++)
            {
                DrawGold(surface, x, HeapHeight(x));
            }
        }

        /// <summary>Низ горы перед сундуком: он стоит в золоте, а не на нём.</summary>
        private void DrawHeapFront(PixelSurface surface)
        {
            for (var x = ChestX - 12; x < ChestX + 44; x++)
            {
                DrawGold(surface, x, (int)(HeapHeight(x) * 0.42));
            }
        }

        private void DrawGold(PixelSurface surface, int x, int height)
        {
            if (height <= 0)
            {
                return;
            }

            // К краям гора сходит на нет и сверху, и снизу.
            var below = Math.Min(5, height);
            for (var row = 0; row < height + below; row++)
            {
                var y = GroundY - height + row;
                var grain = Noise(x / 2, y + (x / 2 % 2));
                var color = row == 0 ? "text"
                    : row == 1 ? "gold"
                    : grain > 0.8 ? "text"
                    : grain > 0.42 ? "gold"
                    : grain > 0.14 ? "amber"
                    : "bronze";

                // Редкие крупинки вспыхивают по очереди.
                if (grain > 0.975 && Math.Sin((_time * 3) + x + y) > 0.4)
                {
                    color = "white";
                }

                Put(surface, x, y, Named(color));
            }
        }

        private void DrawGlow(PixelSurface surface)
        {
            if (Fountain <= 0)
            {
                return;
            }

            for (var y = 0; y < 34; y++)
            {
                var half = 9 + (y / 2);
                for (var x = -half; x <= half; x++)
                {
                    var share = (1 - (y / 34.0)) * (1 - (Math.Abs(x) / (double)(half + 1))) * (0.5 + (0.08 * Math.Sin(_time * 7)));
                    if (share > (Bayer[((y & 3) * 4) + (x & 3)] + 1) / 40.0)
                    {
                        surface.Blend(_left + (_width / 2) + x, _top + GroundY - 22 - y, Named("gold"), share * 0.8);
                    }
                }
            }
        }

        private void Spawn()
        {
            var fromChest = _random.NextDouble() * (Rain + Fountain) < Fountain;
            _coins.Add(fromChest
                ? new Coin
                {
                    X = (_width / 2) - 8,
                    Y = GroundY - 32,
                    SpeedX = _random.Next(-85, 86),
                    SpeedY = -_random.Next(60, 110),
                    Phase = _random.Next(28),
                    Front = true,
                }
                : new Coin
                {
                    X = _random.Next(_width - CoinSize),
                    Y = -CoinSize,
                    SpeedY = _random.Next(5, 40),
                    Phase = _random.Next(28),
                    Front = _random.Next(3) == 0,
                });
        }

        private void Burst(double x, double y) => _sparks.Add(new Spark { X = x, Y = y });

        private void DrawCoin(PixelSurface surface, Coin coin)
        {
            var sprite = PixelArt.Sprites["coin"];
            var frame = ((int)(_time * CoinFps) + coin.Phase) % sprite.Frames;
            for (var row = 0; row < sprite.Height; row++)
            {
                for (var column = 0; column < sprite.Width; column++)
                {
                    var color = PixelArt.Atlas[((sprite.Y + row) * PixelArt.AtlasWidth) + sprite.X + (frame * sprite.Width) + column];
                    if (color >> 24 != 0)
                    {
                        Put(surface, (int)coin.X + column, (int)coin.Y + row, color);
                    }
                }
            }
        }

        private sealed class Coin
        {
            public double X;
            public double Y;
            public double SpeedX;
            public double SpeedY;
            public int Phase;
            public bool Front;
            public bool Bounced;
        }

        private sealed class Spark
        {
            public double X;
            public double Y;
            public double Age;
        }
    }
}
