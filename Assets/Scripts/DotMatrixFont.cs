using System.Collections.Generic;
using UnityEngine;

namespace Breakthrough
{
    /// <summary>
    /// A tiny 5×7 dot-matrix font for the room terminal's LED screen and its printed keys. Text is drawn into a pixel
    /// buffer, top row first; each dot is a square block of texels.
    /// </summary>
    public static class DotMatrixFont
    {
        public const int Width = 5, Height = 7;
        /// <summary>Dots from one character to the next, and from one line to the next.</summary>
        public const int Advance = 6, LineAdvance = 9;

        // Seven rows of five, top to bottom: '#' is a lit dot.
        static readonly Dictionary<char, string> Source = new Dictionary<char, string>
        {
            { 'A', ".###. #...# #...# ##### #...# #...# #...#" }, { 'B', "####. #...# #...# ####. #...# #...# ####." },
            { 'C', ".###. #...# #.... #.... #.... #...# .###." }, { 'D', "####. #...# #...# #...# #...# #...# ####." },
            { 'E', "##### #.... #.... ####. #.... #.... #####" }, { 'F', "##### #.... #.... ####. #.... #.... #...." },
            { 'G', ".###. #...# #.... #.### #...# #...# .####" }, { 'H', "#...# #...# #...# ##### #...# #...# #...#" },
            { 'I', ".###. ..#.. ..#.. ..#.. ..#.. ..#.. .###." }, { 'J', "..### ...#. ...#. ...#. ...#. #..#. .##.." },
            { 'K', "#...# #..#. #.#.. ##... #.#.. #..#. #...#" }, { 'L', "#.... #.... #.... #.... #.... #.... #####" },
            { 'M', "#...# ##.## #.#.# #.#.# #...# #...# #...#" }, { 'N', "#...# #...# ##..# #.#.# #..## #...# #...#" },
            { 'O', ".###. #...# #...# #...# #...# #...# .###." }, { 'P', "####. #...# #...# ####. #.... #.... #...." },
            { 'Q', ".###. #...# #...# #...# #.#.# #..#. .##.#" }, { 'R', "####. #...# #...# ####. #.#.. #..#. #...#" },
            { 'S', ".#### #.... #.... .###. ....# ....# ####." }, { 'T', "##### ..#.. ..#.. ..#.. ..#.. ..#.. ..#.." },
            { 'U', "#...# #...# #...# #...# #...# #...# .###." }, { 'V', "#...# #...# #...# #...# #...# .#.#. ..#.." },
            { 'W', "#...# #...# #...# #.#.# #.#.# #.#.# .#.#." }, { 'X', "#...# #...# .#.#. ..#.. .#.#. #...# #...#" },
            { 'Y', "#...# #...# .#.#. ..#.. ..#.. ..#.. ..#.." }, { 'Z', "##### ....# ...#. ..#.. .#... #.... #####" },
            { '0', ".###. #...# #..## #.#.# ##..# #...# .###." }, { '1', "..#.. .##.. ..#.. ..#.. ..#.. ..#.. .###." },
            { '2', ".###. #...# ....# ...#. ..#.. .#... #####" }, { '3', "####. ....# ....# .###. ....# ....# ####." },
            { '4', "...#. ..##. .#.#. #..#. ##### ...#. ...#." }, { '5', "##### #.... ####. ....# ....# #...# .###." },
            { '6', "..##. .#... #.... ####. #...# #...# .###." }, { '7', "##### ....# ...#. ..#.. .#... .#... .#..." },
            { '8', ".###. #...# #...# .###. #...# #...# .###." }, { '9', ".###. #...# #...# .#### ....# ...#. .##.." },
            { ' ', "..... ..... ..... ..... ..... ..... ....." }, { '-', "..... ..... ..... ##### ..... ..... ....." },
            { '.', "..... ..... ..... ..... ..... .##.. .##.." }, { ':', "..... .##.. .##.. ..... .##.. .##.. ....." },
            { '/', "....# ....# ...#. ..#.. .#... #.... #...." }, { '!', "..#.. ..#.. ..#.. ..#.. ..#.. ..... ..#.." },
            { '?', ".###. #...# ....# ...#. ..#.. ..... ..#.." }, { '_', "..... ..... ..... ..... ..... ..... #####" },
            { '<', "...#. ..#.. .#... #.... .#... ..#.. ...#." }, { '>', ".#... ..#.. ...#. ....# ...#. ..#.. .#..." },
            { '+', "..... ..#.. ..#.. ##### ..#.. ..#.. ....." }, { '=', "..... ..... ##### ..... ##### ..... ....." },
            { '\'', "..#.. ..#.. .#... ..... ..... ..... ....." }, { ',', "..... ..... ..... ..... .##.. ..#.. .#..." },
            { '(', "...#. ..#.. .#... .#... .#... ..#.. ...#." }, { ')', ".#... ..#.. ...#. ...#. ...#. ..#.. .#..." },
            { '*', "..... #.#.# .###. ##### .###. #.#.# ....." }, { '#', ".#.#. .#.#. ##### .#.#. ##### .#.#. .#.#." },
        };

        static Dictionary<char, bool[]> glyphs;

        /// <summary>The dots of a character, row by row from the top (null if the font doesn't have it).</summary>
        public static bool[] Glyph(char c)
        {
            if (glyphs == null)
            {
                glyphs = new Dictionary<char, bool[]>();
                foreach (var kv in Source)
                {
                    string s = kv.Value.Replace(" ", "");
                    var dots = new bool[Width * Height];
                    for (int i = 0; i < dots.Length && i < s.Length; i++) dots[i] = s[i] == '#';
                    glyphs[kv.Key] = dots;
                }
            }
            return glyphs.TryGetValue(char.ToUpperInvariant(c), out var g) ? g : null;
        }

        /// <summary>Width of a line of text, in dots.</summary>
        public static int DotsWide(string text) => string.IsNullOrEmpty(text) ? 0 : text.Length * Advance - 1;

        /// <summary>
        /// Draws text into a texture's pixels. x and yTop are in texels from the left and from the top; each dot is a
        /// dotSize×dotSize block with a gap texels wide around it (round-cornered when it's 3 or more).
        /// </summary>
        public static void Draw(Color32[] pixels, int width, int height, string text, int x, int yTop, int dotSize, int gap, Color32 color)
        {
            if (string.IsNullOrEmpty(text)) return;
            int pitch = dotSize;
            for (int i = 0; i < text.Length; i++)
            {
                var g = Glyph(text[i]);
                if (g == null) continue;
                int cx = x + i * Advance * pitch;
                for (int r = 0; r < Height; r++)
                    for (int c = 0; c < Width; c++)
                        if (g[r * Width + c]) Dot(pixels, width, height, cx + c * pitch, yTop + r * pitch, pitch - gap, color);
            }
        }

        /// <summary>One dot: a square of side size at (x, yTop), with its corners trimmed when it's big enough.</summary>
        public static void Dot(Color32[] pixels, int width, int height, int x, int yTop, int size, Color32 color)
        {
            bool round = size >= 3;
            for (int dy = 0; dy < size; dy++)
                for (int dx = 0; dx < size; dx++)
                {
                    if (round && (dx == 0 || dx == size - 1) && (dy == 0 || dy == size - 1)) continue;
                    Set(pixels, width, height, x + dx, yTop + dy, color);
                }
        }

        public static void Fill(Color32[] pixels, int width, int height, int x, int yTop, int w, int h, Color32 color)
        {
            for (int dy = 0; dy < h; dy++)
                for (int dx = 0; dx < w; dx++) Set(pixels, width, height, x + dx, yTop + dy, color);
        }

        static void Set(Color32[] pixels, int width, int height, int x, int yTop, Color32 color)
        {
            if (x < 0 || x >= width || yTop < 0 || yTop >= height) return;
            pixels[(height - 1 - yTop) * width + x] = color;
        }
    }
}
