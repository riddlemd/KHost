using System.Runtime.InteropServices;
using HarfBuzzSharp;
using SkiaSharp;
using HBBuffer = HarfBuzzSharp.Buffer;

namespace KHost.Domain.Services.BurnIn;

/// <summary>Shapes a line of words through HarfBuzz into positioned glyphs.</summary>
/// <remarks>Skia's own text drawing neither joins Arabic letters nor orders a right-to-left run, so
/// a line is shaped whole and each syllable recovered from its glyphs' clusters — shaping per
/// syllable would break every join that crosses a syllable boundary.
///
/// <para>Not thread-safe: it rewrites one HarfBuzz buffer on every call and keeps its fonts in a
/// plain dictionary. One per painting thread.</para></remarks>
internal sealed class LyricTextShaper : IDisposable
{
    private readonly Dictionary<IntPtr, HarfBuzzSharp.Font> _fonts = [];
    private readonly HBBuffer _buffer = new();
    private int _heldTables;

    /// <summary>Font tables this shaper has handed HarfBuzz and HarfBuzz still holds.</summary>
    internal int HeldTables => Volatile.Read(ref _heldTables);

    /// <summary>One glyph, positioned from the start of the run, and the character it came from.</summary>
    public readonly record struct Glyph(ushort Id, float X, float Y, float Advance, int Cluster);

    /// <summary>A shaped run: glyphs in visual (left to right) order, and its total advance.</summary>
    public readonly record struct Shaped(IReadOnlyList<Glyph> Glyphs, float Width);

    /// <param name="rightToLeft">Taken from the lyrics rather than guessed from the script: a song
    /// that says it reads right to left does so whatever letters it uses.</param>
    public Shaped Shape(SKTypeface typeface, string text, float sizePx, bool rightToLeft)
    {
        var font = FontFor(typeface);
        var scale = sizePx / typeface.UnitsPerEm;

        _buffer.ClearContents();
        _buffer.AddUtf16(text);
        _buffer.GuessSegmentProperties();
        _buffer.Direction = rightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
        font.Shape(_buffer);

        var infos = _buffer.GlyphInfos;
        var positions = _buffer.GlyphPositions;
        var glyphs = new Glyph[infos.Length];
        float penX = 0;

        for (var i = 0; i < infos.Length; i++)
        {
            var advance = positions[i].XAdvance * scale;
            glyphs[i] = new Glyph(
                (ushort)infos[i].Codepoint,
                penX + positions[i].XOffset * scale,
                -positions[i].YOffset * scale,
                advance,
                (int)infos[i].Cluster);
            penX += advance;
        }

        return new Shaped(glyphs, penX);
    }

    public void Dispose()
    {
        _buffer.Dispose();
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
    }

    /// <remarks>The face reads only the tables shaping asks for, straight from the typeface, rather
    /// than a copy of the whole font file: a fallback face (PingFang, Apple Color Emoji) runs to tens
    /// or hundreds of megabytes, nearly all of it outlines and bitmaps shaping never reads, and it
    /// was copied twice per painting thread on every encode. The face is handed to the font and its
    /// own wrapper disposed, so disposing the font frees the face and every table with it; an
    /// undisposed wrapper never frees its native object.</remarks>
    private HarfBuzzSharp.Font FontFor(SKTypeface typeface)
    {
        if (_fonts.TryGetValue(typeface.Handle, out var existing)) return existing;

        using var face = new Face((_, tag) => TableOf(typeface, tag)) { UnitsPerEm = typeface.UnitsPerEm };

        var font = new HarfBuzzSharp.Font(face);
        font.SetScale(typeface.UnitsPerEm, typeface.UnitsPerEm);
        font.SetFunctionsOpenType();
        _fonts[typeface.Handle] = font;
        return font;
    }

    /// <summary>One table of the typeface in native memory HarfBuzz owns and frees, or null when
    /// the face has no such table.</summary>
    /// <remarks>Returned to HarfBuzz, which takes the reference: the wrapper is never disposed here.
    /// </remarks>
    private Blob? TableOf(SKTypeface typeface, Tag tag)
    {
        var length = typeface.GetTableSize(tag);
        if (length <= 0) return null;

        var data = Marshal.AllocHGlobal(length);
        if (!typeface.TryGetTableData(tag, 0, length, data))
        {
            Marshal.FreeHGlobal(data);
            return null;
        }

        Interlocked.Increment(ref _heldTables);
        return new Blob(data, length, MemoryMode.ReadOnly, () =>
        {
            Marshal.FreeHGlobal(data);
            Interlocked.Decrement(ref _heldTables);
        });
    }
}
