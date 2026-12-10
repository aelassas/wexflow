using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Wexflow.Core
{
    /// <summary>
    /// Specifies text styling flags for PDF spans.
    /// </summary>
    [Flags]
    public enum PdfTextStyle
    {
        /// <summary>
        /// Regular upright text.
        /// </summary>
        Regular = 0,

        /// <summary>
        /// Bold text.
        /// </summary>
        Bold = 1,

        /// <summary>
        /// Italic or oblique text.
        /// </summary>
        Italic = 2,

        /// <summary>
        /// Underlined text.
        /// </summary>
        Underline = 4
    }

    /// <summary>
    /// Represents a styled run of text within a <see cref="PdfBlock"/>.
    /// </summary>
    public sealed class PdfSpan
    {
        /// <summary>
        /// Gets the text content of the span.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Gets the text style flags applied to the span.
        /// </summary>
        public PdfTextStyle Style { get; }

        /// <summary>
        /// Gets the font size in points.
        /// </summary>
        public double FontSize { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="PdfSpan"/> class.
        /// </summary>
        /// <param name="text">The text content of the span.</param>
        /// <param name="style">The text style flags.</param>
        /// <param name="fontSize">The font size in points.</param>
        public PdfSpan(string text, PdfTextStyle style = PdfTextStyle.Regular, double fontSize = 12.0)
        {
            Text = text ?? string.Empty;
            Style = style;
            FontSize = fontSize;
        }
    }

    /// <summary>
    /// Represents a block-level layout element (such as a paragraph, heading, list item, or horizontal rule) in a PDF document.
    /// </summary>
    public sealed class PdfBlock
    {
        /// <summary>
        /// Gets the inline spans contained within this block.
        /// </summary>
        public List<PdfSpan> Spans { get; } = new List<PdfSpan>();

        /// <summary>
        /// Gets or sets the additional left indentation in points.
        /// </summary>
        public double LeftIndent { get; set; }

        /// <summary>
        /// Gets or sets the vertical spacing in points before the block.
        /// </summary>
        public double SpaceBefore { get; set; }

        /// <summary>
        /// Gets or sets the vertical spacing in points after the block.
        /// </summary>
        public double SpaceAfter { get; set; }

        /// <summary>
        /// Gets or sets the line height in points.
        /// </summary>
        public double LineHeight { get; set; } = 18.0;

        /// <summary>
        /// Gets or sets a value indicating whether this block renders as a horizontal divider line.
        /// </summary>
        public bool IsHorizontalRule { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether leading spaces and whitespace are preserved.
        /// </summary>
        public bool PreserveWhitespace { get; set; }
    }

    /// <summary>
    /// Generates PDF 1.4 documents from plain text or structured rich blocks without external third-party dependencies.
    /// </summary>
    public static class PdfGenerator
    {
        /// <summary>
        /// The default A4 page width in points (595 pt).
        /// </summary>
        public const double PageWidth = 595.0;

        /// <summary>
        /// The default A4 page height in points (842 pt).
        /// </summary>
        public const double PageHeight = 842.0;

        /// <summary>
        /// The default page margin in points (36 pt).
        /// </summary>
        public const double Margin = 36.0;

        /// <summary>
        /// The default font size in points (12 pt).
        /// </summary>
        public const double DefaultFontSize = 12.0;

        /// <summary>
        /// The default line height in points (18 pt).
        /// </summary>
        public const double DefaultLineHeight = 18.0;

        // Standard Adobe AFM glyph widths (in 1/1000 em) for Helvetica (ASCII 32..126)
        private static readonly int[] HelveticaAsciiWidths =
        {
            278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
            556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
            1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
            667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
            333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
            556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584
        };

        private static readonly string[] DefaultFontCandidates =
        {
            // Windows
            @"C:\Windows\Fonts\arialuni.ttf",
            @"C:\Windows\Fonts\msyh.ttc",
            @"C:\Windows\Fonts\simsun.ttc",
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            // Linux
            "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
            "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttc",
            "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttf",
            "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            // macOS
            "/System/Library/Fonts/PingFang.ttc",
            "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf",
            "/Library/Fonts/Arial Unicode.ttf"
        };

        private static readonly object FontLock = new object();
        private static bool _fontSearched;
        private static TrueTypeFontData _cachedFont;

        /// <summary>
        /// Generates a PDF file from plain text content with automatic word wrapping and pagination.
        /// </summary>
        /// <param name="content">The plain text content to render.</param>
        /// <param name="pdfPath">The destination file path for the generated PDF.</param>
        public static void WriteTextPdf(string content, string pdfPath)
        {
            var block = new PdfBlock
            {
                LineHeight = DefaultLineHeight,
                PreserveWhitespace = true
            };
            block.Spans.Add(new PdfSpan(content ?? string.Empty, PdfTextStyle.Regular, DefaultFontSize));
            WriteRichPdf(new List<PdfBlock> { block }, pdfPath);
        }

        /// <summary>
        /// Generates a PDF file from a sequence of styled <see cref="PdfBlock"/> elements.
        /// </summary>
        /// <param name="blocks">The blocks to lay out and render into PDF pages.</param>
        /// <param name="pdfPath">The destination file path for the generated PDF.</param>
        public static void WriteRichPdf(IList<PdfBlock> blocks, string pdfPath)
        {
            var ttfFont = GetSystemTrueTypeFont();
            var pages = LayoutBlocks(blocks, ttfFont);

            if (ttfFont != null)
            {
                WriteUnicodePdf(pages, pdfPath, ttfFont);
            }
            else
            {
                WriteStandardHelveticaPdf(pages, pdfPath);
            }
        }

        private static TrueTypeFontData GetSystemTrueTypeFont()
        {
            if (_fontSearched)
            {
                return _cachedFont;
            }

            lock (FontLock)
            {
                if (_fontSearched)
                {
                    return _cachedFont;
                }

                foreach (var candidate in DefaultFontCandidates)
                {
                    if (File.Exists(candidate))
                    {
                        try
                        {
                            _cachedFont = TrueTypeFontData.Load(candidate);
                            break;
                        }
                        catch
                        {
                            // Try next candidate
                        }
                    }
                }

                _fontSearched = true;
                return _cachedFont;
            }
        }

        #region Layout Engine

        private sealed class RenderedRun
        {
            public string Text;
            public PdfTextStyle Style;
            public double FontSize;
            public double Width;
        }

        private sealed class RenderedLine
        {
            public List<RenderedRun> Runs = new List<RenderedRun>();
            public double XOffset;
            public double Y;
            public double LineHeight;
            public double MaxFontSize;
            public bool IsHorizontalRule;
        }

        private static List<List<RenderedLine>> LayoutBlocks(IList<PdfBlock> blocks, TrueTypeFontData ttfFont)
        {
            var pages = new List<List<RenderedLine>>();
            var currentPage = new List<RenderedLine>();
            pages.Add(currentPage);

            var currentY = PageHeight - Margin;

            if (blocks == null || blocks.Count == 0)
            {
                return pages;
            }

            foreach (var block in blocks)
            {
                if (block.SpaceBefore > 0)
                {
                    currentY -= block.SpaceBefore;
                }

                var leftX = Margin + block.LeftIndent;
                var maxWidth = Math.Max(36.0, PageWidth - Margin - leftX);

                if (block.IsHorizontalRule)
                {
                    var hrHeight = Math.Max(12.0, block.LineHeight);
                    if (currentY - hrHeight < Margin && currentPage.Count > 0)
                    {
                        currentPage = new List<RenderedLine>();
                        pages.Add(currentPage);
                        currentY = PageHeight - Margin;
                    }

                    currentPage.Add(new RenderedLine
                    {
                        XOffset = leftX,
                        Y = currentY - (hrHeight * 0.5),
                        LineHeight = hrHeight,
                        IsHorizontalRule = true
                    });
                    currentY -= hrHeight + block.SpaceAfter;
                    continue;
                }

                var wrappedLines = WrapBlockSpans(block, maxWidth, ttfFont);
                foreach (var line in wrappedLines)
                {
                    var lineHeight = line.LineHeight > 0 ? line.LineHeight : DefaultLineHeight;
                    var fontSize = line.MaxFontSize > 0 ? line.MaxFontSize : DefaultFontSize;

                    if (currentY - lineHeight < Margin && currentPage.Count > 0)
                    {
                        currentPage = new List<RenderedLine>();
                        pages.Add(currentPage);
                        currentY = PageHeight - Margin;
                    }

                    line.XOffset = leftX;
                    line.Y = currentY - fontSize;
                    currentPage.Add(line);
                    currentY -= lineHeight;
                }

                if (block.SpaceAfter > 0)
                {
                    currentY -= block.SpaceAfter;
                }
            }

            return pages;
        }

        private static List<RenderedLine> WrapBlockSpans(PdfBlock block, double maxWidth, TrueTypeFontData ttfFont)
        {
            var lines = new List<RenderedLine>();
            var currentLine = NewRenderedLine(block);
            var currentWidth = 0.0;

            foreach (var span in block.Spans)
            {
                if (string.IsNullOrEmpty(span.Text))
                {
                    continue;
                }

                var normalized = span.Text
                    .Replace("\r\n", "\n")
                    .Replace('\r', '\n')
                    .Replace("\t", "    ");

                var paragraphs = normalized.Split('\n');
                for (var p = 0; p < paragraphs.Length; p++)
                {
                    if (p > 0)
                    {
                        lines.Add(currentLine);
                        currentLine = NewRenderedLine(block);
                        currentWidth = 0.0;
                    }

                    var text = paragraphs[p];
                    if (text.Length == 0)
                    {
                        continue;
                    }

                    var word = new StringBuilder();
                    var wordWidth = 0.0;

                    foreach (var cp in EnumerateCodePoints(text))
                    {
                        var chStr = char.ConvertFromUtf32(cp);
                        var chWidth = MeasureCodePoint(cp, span.FontSize, span.Style, ttfFont);

                        if (cp == ' ')
                        {
                            FlushSpanWord(
                                lines,
                                ref currentLine,
                                ref currentWidth,
                                word,
                                ref wordWidth,
                                span,
                                block,
                                maxWidth,
                                chWidth,
                                block.PreserveWhitespace);
                        }
                        else if (IsCjkCodePoint(cp))
                        {
                            FlushSpanWord(
                                lines,
                                ref currentLine,
                                ref currentWidth,
                                word,
                                ref wordWidth,
                                span,
                                block,
                                maxWidth,
                                0.0,
                                block.PreserveWhitespace);

                            if (currentWidth + chWidth > maxWidth && currentLine.Runs.Count > 0)
                            {
                                lines.Add(currentLine);
                                currentLine = NewRenderedLine(block);
                                currentWidth = 0.0;
                            }

                            AppendRun(currentLine, chStr, span.Style, span.FontSize, chWidth);
                            currentWidth += chWidth;
                        }
                        else
                        {
                            word.Append(chStr);
                            wordWidth += chWidth;
                        }
                    }

                    FlushSpanWord(
                        lines,
                        ref currentLine,
                        ref currentWidth,
                        word,
                        ref wordWidth,
                        span,
                        block,
                        maxWidth,
                        0.0,
                        block.PreserveWhitespace);
                }
            }

            if (currentLine.Runs.Count > 0 || lines.Count == 0)
            {
                lines.Add(currentLine);
            }

            return lines;
        }

        private static void FlushSpanWord(
            List<RenderedLine> lines,
            ref RenderedLine currentLine,
            ref double currentWidth,
            StringBuilder word,
            ref double wordWidth,
            PdfSpan span,
            PdfBlock block,
            double maxWidth,
            double trailingSpaceWidth,
            bool preserveLeadingSpace)
        {
            if (word.Length > 0)
            {
                if (currentWidth + wordWidth <= maxWidth)
                {
                    AppendRun(currentLine, word.ToString(), span.Style, span.FontSize, wordWidth);
                    currentWidth += wordWidth;
                }
                else
                {
                    if (currentLine.Runs.Count > 0)
                    {
                        lines.Add(currentLine);
                        currentLine = NewRenderedLine(block);
                        currentWidth = 0.0;
                    }

                    if (wordWidth <= maxWidth)
                    {
                        AppendRun(currentLine, word.ToString(), span.Style, span.FontSize, wordWidth);
                        currentWidth = wordWidth;
                    }
                    else
                    {
                        var wordStr = word.ToString();
                        var avgWidth = wordWidth / Math.Max(1, wordStr.Length);
                        foreach (var cp in EnumerateCodePoints(wordStr))
                        {
                            var chStr = char.ConvertFromUtf32(cp);
                            if (currentWidth + avgWidth > maxWidth && currentLine.Runs.Count > 0)
                            {
                                lines.Add(currentLine);
                                currentLine = NewRenderedLine(block);
                                currentWidth = 0.0;
                            }

                            AppendRun(currentLine, chStr, span.Style, span.FontSize, avgWidth);
                            currentWidth += avgWidth;
                        }
                    }
                }

                word.Clear();
                wordWidth = 0.0;
            }

            if (trailingSpaceWidth > 0.0)
            {
                if (currentLine.Runs.Count == 0 && !preserveLeadingSpace)
                {
                    return;
                }

                if (currentWidth + trailingSpaceWidth <= maxWidth)
                {
                    AppendRun(currentLine, " ", span.Style, span.FontSize, trailingSpaceWidth);
                    currentWidth += trailingSpaceWidth;
                }
                else if (currentLine.Runs.Count > 0)
                {
                    lines.Add(currentLine);
                    currentLine = NewRenderedLine(block);
                    currentWidth = 0.0;
                }
            }
        }

        private static RenderedLine NewRenderedLine(PdfBlock block)
        {
            return new RenderedLine
            {
                LineHeight = block.LineHeight > 0 ? block.LineHeight : DefaultLineHeight,
                MaxFontSize = DefaultFontSize
            };
        }

        private static void AppendRun(RenderedLine line, string text, PdfTextStyle style, double fontSize, double width)
        {
            if (fontSize > line.MaxFontSize)
            {
                line.MaxFontSize = fontSize;
                line.LineHeight = Math.Max(line.LineHeight, fontSize * 1.45);
            }

            if (line.Runs.Count > 0)
            {
                var last = line.Runs[line.Runs.Count - 1];
                if (last.Style == style && Math.Abs(last.FontSize - fontSize) < 0.01)
                {
                    last.Text += text;
                    last.Width += width;
                    return;
                }
            }

            line.Runs.Add(new RenderedRun
            {
                Text = text,
                Style = style,
                FontSize = fontSize,
                Width = width
            });
        }

        private static double MeasureCodePoint(int codePoint, double fontSize, PdfTextStyle style, TrueTypeFontData ttfFont)
        {
            if (ttfFont != null)
            {
                var scale = (style & PdfTextStyle.Bold) != 0 ? 1.04 : 1.0;
                return ttfFont.MeasureCodePointWidth(codePoint, fontSize) * scale;
            }

            return MeasureHelveticaCodePointWidth(codePoint, fontSize, style);
        }

        #endregion

        #region Unicode TrueType PDF Writer

        private static void WriteUnicodePdf(List<List<RenderedLine>> pages, string pdfPath, TrueTypeFontData font)
        {
            var usedGlyphs = new SortedDictionary<ushort, int>();
            foreach (var pageLines in pages)
            {
                foreach (var line in pageLines)
                {
                    foreach (var run in line.Runs)
                    {
                        foreach (var cp in EnumerateCodePoints(run.Text))
                        {
                            var gid = font.GetGlyphId(cp);
                            if (!usedGlyphs.ContainsKey(gid))
                            {
                                usedGlyphs[gid] = cp;
                            }
                        }
                    }
                }
            }

            var totalObjects = 7 + (pages.Count * 2);
            var offsets = new long[totalObjects + 1];

            using (var fs = new FileStream(pdfPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                WriteAscii(fs, "%PDF-1.4\n");
                fs.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 6);

                offsets[1] = fs.Position;
                WriteAscii(fs, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

                var kids = new StringBuilder();
                for (var i = 0; i < pages.Count; i++)
                {
                    if (i > 0)
                    {
                        kids.Append(' ');
                    }
                    kids.Append(8 + (i * 2)).Append(" 0 R");
                }

                offsets[2] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "2 0 obj\n<< /Type /Pages /Kids [{0}] /Count {1} >>\nendobj\n",
                    kids,
                    pages.Count));

                offsets[3] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "3 0 obj\n<< /Type /Font /Subtype /Type0 /BaseFont /{0} /Encoding /Identity-H /DescendantFonts [4 0 R] /ToUnicode 7 0 R >>\nendobj\n",
                    font.PostScriptName));

                var widthArray = BuildCidWidthArray(font, usedGlyphs.Keys);
                offsets[4] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "4 0 obj\n<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{0} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 5 0 R /DW 1000 /W [{1}] /CIDToGIDMap /Identity >>\nendobj\n",
                    font.PostScriptName,
                    widthArray));

                offsets[5] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "5 0 obj\n<< /Type /FontDescriptor /FontName /{0} /Flags 32 /FontBBox [{1} {2} {3} {4}] /ItalicAngle 0 /Ascent {5} /Descent {6} /CapHeight {5} /StemV 80 /FontFile2 6 0 R >>\nendobj\n",
                    font.PostScriptName,
                    font.BBoxXMin,
                    font.BBoxYMin,
                    font.BBoxXMax,
                    font.BBoxYMax,
                    font.Ascent,
                    font.Descent));

                var compressedFont = ZlibCompress(font.RawBytes);
                offsets[6] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "6 0 obj\n<< /Length {0} /Length1 {1} /Filter /FlateDecode >>\nstream\n",
                    compressedFont.Length,
                    font.RawBytes.Length));
                fs.Write(compressedFont, 0, compressedFont.Length);
                WriteAscii(fs, "\nendstream\nendobj\n");

                var toUnicodeBytes = Encoding.ASCII.GetBytes(BuildToUnicodeCMap(usedGlyphs));
                offsets[7] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "7 0 obj\n<< /Length {0} >>\nstream\n",
                    toUnicodeBytes.Length));
                fs.Write(toUnicodeBytes, 0, toUnicodeBytes.Length);
                WriteAscii(fs, "\nendstream\nendobj\n");

                for (var i = 0; i < pages.Count; i++)
                {
                    var pageObjNum = 8 + (i * 2);
                    var contentObjNum = pageObjNum + 1;

                    offsets[pageObjNum] = fs.Position;
                    WriteAscii(fs, string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {1} {2}] /Resources << /Font << /F1 3 0 R >> >> /Contents {3} 0 R >>\nendobj\n",
                        pageObjNum,
                        PageWidth,
                        PageHeight,
                        contentObjNum));

                    var streamBytes = BuildUnicodePageStream(pages[i], font);
                    offsets[contentObjNum] = fs.Position;
                    WriteAscii(fs, string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Length {1} >>\nstream\n",
                        contentObjNum,
                        streamBytes.Length));
                    fs.Write(streamBytes, 0, streamBytes.Length);
                    WriteAscii(fs, "\nendstream\nendobj\n");
                }

                WriteXrefAndTrailer(fs, offsets, totalObjects);
            }
        }

        private static string BuildCidWidthArray(TrueTypeFontData font, IEnumerable<ushort> glyphIds)
        {
            var sb = new StringBuilder();
            var first = true;
            foreach (var gid in glyphIds)
            {
                if (!first)
                {
                    sb.Append(' ');
                }
                first = false;
                sb.Append(gid.ToString(CultureInfo.InvariantCulture))
                  .Append(" [")
                  .Append(font.GetAdvanceWidth1000(gid).ToString(CultureInfo.InvariantCulture))
                  .Append(']');
            }
            return sb.ToString();
        }

        private static string BuildToUnicodeCMap(SortedDictionary<ushort, int> usedGlyphs)
        {
            var sb = new StringBuilder();
            sb.Append("/CIDInit /ProcSet findresource begin\n");
            sb.Append("12 dict begin\n");
            sb.Append("begincmap\n");
            sb.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
            sb.Append("/CMapName /Adobe-Identity-UCS def\n");
            sb.Append("/CMapType 2 def\n");
            sb.Append("1 begincodespacerange\n");
            sb.Append("<0000> <FFFF>\n");
            sb.Append("endcodespacerange\n");

            var entries = new List<KeyValuePair<ushort, int>>(usedGlyphs);
            for (var i = 0; i < entries.Count; i += 100)
            {
                var chunkCount = Math.Min(100, entries.Count - i);
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0} beginbfchar\n", chunkCount);
                for (var j = 0; j < chunkCount; j++)
                {
                    var entry = entries[i + j];
                    var utf16 = char.ConvertFromUtf32(entry.Value);
                    sb.AppendFormat(CultureInfo.InvariantCulture, "<{0:X4}> <", entry.Key);
                    foreach (var ch in utf16)
                    {
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:X4}", (int)ch);
                    }
                    sb.Append(">\n");
                }
                sb.Append("endbfchar\n");
            }

            sb.Append("endcmap\n");
            sb.Append("CMapName currentdict /CMap defineresource pop\n");
            sb.Append("end\n");
            sb.Append("end");
            return sb.ToString();
        }

        private static byte[] BuildUnicodePageStream(List<RenderedLine> lines, TrueTypeFontData font)
        {
            var sb = new StringBuilder();

            foreach (var line in lines)
            {
                if (line.IsHorizontalRule)
                {
                    sb.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "q 0.6 G 0.75 w {0} {1} m {2} {1} l S Q\n",
                        line.XOffset,
                        line.Y,
                        PageWidth - Margin);
                    continue;
                }

                if (line.Runs.Count == 0)
                {
                    continue;
                }

                var x = line.XOffset;
                foreach (var run in line.Runs)
                {
                    if (string.IsNullOrEmpty(run.Text))
                    {
                        continue;
                    }

                    var isBold = (run.Style & PdfTextStyle.Bold) != 0;
                    var isItalic = (run.Style & PdfTextStyle.Italic) != 0;
                    var isUnderline = (run.Style & PdfTextStyle.Underline) != 0;

                    sb.Append("BT\n");
                    sb.AppendFormat(CultureInfo.InvariantCulture, "/F1 {0} Tf\n", run.FontSize);

                    if (isBold)
                    {
                        sb.AppendFormat(CultureInfo.InvariantCulture, "2 Tr {0} w\n", run.FontSize * 0.03);
                    }
                    else
                    {
                        sb.Append("0 Tr\n");
                    }

                    var skew = isItalic ? "0.2125" : "0";
                    sb.AppendFormat(CultureInfo.InvariantCulture, "1 0 {0} 1 {1} {2} Tm <", skew, x, line.Y);
                    foreach (var cp in EnumerateCodePoints(run.Text))
                    {
                        var gid = font.GetGlyphId(cp);
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:X4}", gid);
                    }
                    sb.Append("> Tj\nET\n");

                    if (isUnderline)
                    {
                        var underlineY = line.Y - (run.FontSize * 0.12);
                        sb.AppendFormat(
                            CultureInfo.InvariantCulture,
                            "q {0} w {1} {2} m {3} {2} l S Q\n",
                            Math.Max(0.5, run.FontSize * 0.05),
                            x,
                            underlineY,
                            x + run.Width);
                    }

                    x += run.Width;
                }
            }

            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        #endregion

        #region Standard Helvetica Fallback Writer

        private static void WriteStandardHelveticaPdf(List<List<RenderedLine>> pages, string pdfPath)
        {
            var totalObjects = 6 + (pages.Count * 2);
            var offsets = new long[totalObjects + 1];

            using (var fs = new FileStream(pdfPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                WriteAscii(fs, "%PDF-1.4\n");
                fs.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 6);

                offsets[1] = fs.Position;
                WriteAscii(fs, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

                var kids = new StringBuilder();
                for (var i = 0; i < pages.Count; i++)
                {
                    if (i > 0)
                    {
                        kids.Append(' ');
                    }
                    kids.Append(7 + (i * 2)).Append(" 0 R");
                }

                offsets[2] = fs.Position;
                WriteAscii(fs, string.Format(
                    CultureInfo.InvariantCulture,
                    "2 0 obj\n<< /Type /Pages /Kids [{0}] /Count {1} >>\nendobj\n",
                    kids,
                    pages.Count));

                offsets[3] = fs.Position;
                WriteAscii(fs, "3 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

                offsets[4] = fs.Position;
                WriteAscii(fs, "4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>\nendobj\n");

                offsets[5] = fs.Position;
                WriteAscii(fs, "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Oblique /Encoding /WinAnsiEncoding >>\nendobj\n");

                offsets[6] = fs.Position;
                WriteAscii(fs, "6 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-BoldOblique /Encoding /WinAnsiEncoding >>\nendobj\n");

                for (var i = 0; i < pages.Count; i++)
                {
                    var pageObjNum = 7 + (i * 2);
                    var contentObjNum = pageObjNum + 1;

                    offsets[pageObjNum] = fs.Position;
                    WriteAscii(fs, string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {1} {2}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R /F4 6 0 R >> >> /Contents {3} 0 R >>\nendobj\n",
                        pageObjNum,
                        PageWidth,
                        PageHeight,
                        contentObjNum));

                    var streamBytes = BuildHelveticaPageStream(pages[i]);
                    offsets[contentObjNum] = fs.Position;
                    WriteAscii(fs, string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} 0 obj\n<< /Length {1} >>\nstream\n",
                        contentObjNum,
                        streamBytes.Length));
                    fs.Write(streamBytes, 0, streamBytes.Length);
                    WriteAscii(fs, "\nendstream\nendobj\n");
                }

                WriteXrefAndTrailer(fs, offsets, totalObjects);
            }
        }

        private static byte[] BuildHelveticaPageStream(List<RenderedLine> lines)
        {
            using (var ms = new MemoryStream())
            {
                foreach (var line in lines)
                {
                    if (line.IsHorizontalRule)
                    {
                        WriteAscii(ms, string.Format(
                            CultureInfo.InvariantCulture,
                            "q 0.6 G 0.75 w {0} {1} m {2} {1} l S Q\n",
                            line.XOffset,
                            line.Y,
                            PageWidth - Margin));
                        continue;
                    }

                    if (line.Runs.Count == 0)
                    {
                        continue;
                    }

                    var x = line.XOffset;
                    foreach (var run in line.Runs)
                    {
                        if (string.IsNullOrEmpty(run.Text))
                        {
                            continue;
                        }

                        var fontAlias = GetHelveticaAlias(run.Style);
                        WriteAscii(ms, string.Format(
                            CultureInfo.InvariantCulture,
                            "BT\n/{0} {1} Tf\n1 0 0 1 {2} {3} Tm (",
                            fontAlias,
                            run.FontSize,
                            x,
                            line.Y));
                        WriteEscapedWinAnsi(ms, run.Text);
                        WriteAscii(ms, ") Tj\nET\n");

                        if ((run.Style & PdfTextStyle.Underline) != 0)
                        {
                            var underlineY = line.Y - (run.FontSize * 0.12);
                            WriteAscii(ms, string.Format(
                                CultureInfo.InvariantCulture,
                                "q {0} w {1} {2} m {3} {2} l S Q\n",
                                Math.Max(0.5, run.FontSize * 0.05),
                                x,
                                underlineY,
                                x + run.Width));
                        }

                        x += run.Width;
                    }
                }

                return ms.ToArray();
            }
        }

        private static string GetHelveticaAlias(PdfTextStyle style)
        {
            var isBold = (style & PdfTextStyle.Bold) != 0;
            var isItalic = (style & PdfTextStyle.Italic) != 0;
            if (isBold && isItalic)
            {
                return "F4";
            }
            if (isBold)
            {
                return "F2";
            }
            if (isItalic)
            {
                return "F3";
            }
            return "F1";
        }

        private static double MeasureHelveticaCodePointWidth(int codePoint, double fontSize, PdfTextStyle style)
        {
            int units;
            if (codePoint >= 32 && codePoint <= 126)
            {
                units = HelveticaAsciiWidths[codePoint - 32];
            }
            else if (codePoint == 0x00CC || codePoint == 0x00CD || codePoint == 0x00CE || codePoint == 0x00CF ||
                     codePoint == 0x00EC || codePoint == 0x00ED || codePoint == 0x00EE || codePoint == 0x00EF)
            {
                units = 278;
            }
            else if (codePoint == 0x00C6 || codePoint == 0x0152)
            {
                units = 1000;
            }
            else if (codePoint == 0x00E6 || codePoint == 0x0153)
            {
                units = 889;
            }
            else
            {
                units = 556;
            }

            var scale = (style & PdfTextStyle.Bold) != 0 ? 1.05 : 1.0;
            return (units / 1000.0) * fontSize * scale;
        }

        private static void WriteEscapedWinAnsi(Stream stream, string text)
        {
            foreach (var cp in EnumerateCodePoints(text))
            {
                var b = MapToWinAnsiByte(cp);
                if (b == 0x28 || b == 0x29 || b == 0x5C)
                {
                    stream.WriteByte(0x5C);
                }
                stream.WriteByte(b);
            }
        }

        private static byte MapToWinAnsiByte(int cp)
        {
            if ((cp >= 0x20 && cp <= 0x7E) || (cp >= 0xA0 && cp <= 0xFF))
            {
                return (byte)cp;
            }

            switch (cp)
            {
                case 0x20AC: return 0x80;
                case 0x201A: return 0x82;
                case 0x0192: return 0x83;
                case 0x201E: return 0x84;
                case 0x2026: return 0x85;
                case 0x2020: return 0x86;
                case 0x2021: return 0x87;
                case 0x02C6: return 0x88;
                case 0x2030: return 0x89;
                case 0x0160: return 0x8A;
                case 0x2039: return 0x8B;
                case 0x0152: return 0x8C;
                case 0x017D: return 0x8E;
                case 0x2018: return 0x91;
                case 0x2019: return 0x92;
                case 0x201C: return 0x93;
                case 0x201D: return 0x94;
                case 0x2022: return 0x95;
                case 0x2013: return 0x96;
                case 0x2014: return 0x97;
                case 0x02DC: return 0x98;
                case 0x2122: return 0x99;
                case 0x0161: return 0x9A;
                case 0x203A: return 0x9B;
                case 0x0153: return 0x9C;
                case 0x017E: return 0x9E;
                case 0x0178: return 0x9F;
                default: return 0x3F;
            }
        }

        #endregion

        #region Shared Binary & Unicode Helpers

        private static bool IsCjkCodePoint(int cp)
        {
            return (cp >= 0x4E00 && cp <= 0x9FFF) ||
                   (cp >= 0x3400 && cp <= 0x4DBF) ||
                   (cp >= 0x3040 && cp <= 0x30FF) ||
                   (cp >= 0xAC00 && cp <= 0xD7AF) ||
                   (cp >= 0x20000 && cp <= 0x2A6DF);
        }

        private static IEnumerable<int> EnumerateCodePoints(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                yield break;
            }

            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    yield return char.ConvertToUtf32(ch, text[i + 1]);
                    i++;
                }
                else
                {
                    yield return ch;
                }
            }
        }

        private static void WriteXrefAndTrailer(FileStream fs, long[] offsets, int totalObjects)
        {
            var xrefOffset = fs.Position;
            WriteAscii(fs, string.Format(CultureInfo.InvariantCulture, "xref\n0 {0}\n", totalObjects + 1));
            WriteAscii(fs, "0000000000 65535 f \n");
            for (var obj = 1; obj <= totalObjects; obj++)
            {
                WriteAscii(fs, string.Format(CultureInfo.InvariantCulture, "{0:D10} 00000 n \n", offsets[obj]));
            }

            WriteAscii(fs, string.Format(
                CultureInfo.InvariantCulture,
                "trailer\n<< /Size {0} /Root 1 0 R >>\nstartxref\n{1}\n%%EOF\n",
                totalObjects + 1,
                xrefOffset));
        }

        private static void WriteAscii(Stream stream, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static byte[] ZlibCompress(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78);
                ms.WriteByte(0x9C);

                using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, true))
                {
                    deflate.Write(data, 0, data.Length);
                }

                uint s1 = 1;
                uint s2 = 0;
                for (var i = 0; i < data.Length; i++)
                {
                    s1 = (s1 + data[i]) % 65521;
                    s2 = (s2 + s1) % 65521;
                }
                var adler = (s2 << 16) | s1;

                ms.WriteByte((byte)((adler >> 24) & 0xFF));
                ms.WriteByte((byte)((adler >> 16) & 0xFF));
                ms.WriteByte((byte)((adler >> 8) & 0xFF));
                ms.WriteByte((byte)(adler & 0xFF));

                return ms.ToArray();
            }
        }

        #endregion

        #region Minimal TrueType (.ttf & .ttc) Parser

        private sealed class TrueTypeFontData
        {
            public byte[] RawBytes { get; private set; }
            public string PostScriptName { get; private set; }
            public int UnitsPerEm { get; private set; }
            public int Ascent { get; private set; }
            public int Descent { get; private set; }
            public int BBoxXMin { get; private set; }
            public int BBoxYMin { get; private set; }
            public int BBoxXMax { get; private set; }
            public int BBoxYMax { get; private set; }

            private readonly Dictionary<int, ushort> _cmap = new Dictionary<int, ushort>();
            private readonly ushort[] _advanceWidths;

            private TrueTypeFontData(
                byte[] rawBytes,
                string postScriptName,
                int unitsPerEm,
                int ascent,
                int descent,
                int xMin,
                int yMin,
                int xMax,
                int yMax,
                ushort[] advanceWidths)
            {
                RawBytes = rawBytes;
                PostScriptName = postScriptName;
                UnitsPerEm = unitsPerEm;
                Ascent = ascent;
                Descent = descent;
                BBoxXMin = xMin;
                BBoxYMin = yMin;
                BBoxXMax = xMax;
                BBoxYMax = yMax;
                _advanceWidths = advanceWidths;
            }

            public static TrueTypeFontData Load(string path)
            {
                var fileBytes = File.ReadAllBytes(path);
                var tag0 = ReadUInt32BE(fileBytes, 0);

                // Extract standalone SFNT (.ttf) bytes if this is a TrueType Collection (.ttc)
                var bytes = tag0 == 0x74746366
                    ? ExtractStandaloneTtfFromCollection(fileBytes, 0)
                    : fileBytes;

                var scalerType = ReadUInt32BE(bytes, 0);
                if (scalerType != 0x00010000 && scalerType != 0x74727565)
                {
                    throw new InvalidDataException("Unsupported TrueType font header.");
                }

                var numTables = ReadUInt16BE(bytes, 4);
                var tables = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var i = 0; i < numTables; i++)
                {
                    var recordOffset = 12 + (i * 16);
                    var tag = Encoding.ASCII.GetString(bytes, recordOffset, 4);
                    var offset = (int)ReadUInt32BE(bytes, recordOffset + 8);
                    tables[tag] = offset;
                }

                var headOffset = tables["head"];
                var unitsPerEm = ReadUInt16BE(bytes, headOffset + 18);
                var xMin = ScaleTo1000(ReadInt16BE(bytes, headOffset + 36), unitsPerEm);
                var yMin = ScaleTo1000(ReadInt16BE(bytes, headOffset + 38), unitsPerEm);
                var xMax = ScaleTo1000(ReadInt16BE(bytes, headOffset + 40), unitsPerEm);
                var yMax = ScaleTo1000(ReadInt16BE(bytes, headOffset + 42), unitsPerEm);

                var hheaOffset = tables["hhea"];
                var ascent = ScaleTo1000(ReadInt16BE(bytes, hheaOffset + 4), unitsPerEm);
                var descent = ScaleTo1000(ReadInt16BE(bytes, hheaOffset + 6), unitsPerEm);
                var numberOfHMetrics = ReadUInt16BE(bytes, hheaOffset + 34);

                var maxpOffset = tables["maxp"];
                var numGlyphs = ReadUInt16BE(bytes, maxpOffset + 4);

                var hmtxOffset = tables["hmtx"];
                var advanceWidths = new ushort[numGlyphs];
                ushort lastWidth = 0;
                for (var gid = 0; gid < numGlyphs; gid++)
                {
                    if (gid < numberOfHMetrics)
                    {
                        lastWidth = ReadUInt16BE(bytes, hmtxOffset + (gid * 4));
                    }
                    advanceWidths[gid] = lastWidth;
                }

                var psName = SanitizePdfName(Path.GetFileNameWithoutExtension(path));
                var font = new TrueTypeFontData(
                    bytes,
                    psName,
                    unitsPerEm,
                    ascent,
                    descent,
                    xMin,
                    yMin,
                    xMax,
                    yMax,
                    advanceWidths);

                font.ParseCmap(bytes, tables["cmap"]);
                return font;
            }

            private static byte[] ExtractStandaloneTtfFromCollection(byte[] ttcBytes, int fontIndex)
            {
                var numFonts = (int)ReadUInt32BE(ttcBytes, 8);
                if (fontIndex < 0 || fontIndex >= numFonts)
                {
                    throw new InvalidDataException("Invalid font index in TrueType Collection.");
                }

                var fontOffset = (int)ReadUInt32BE(ttcBytes, 12 + (fontIndex * 4));
                var numTables = ReadUInt16BE(ttcBytes, fontOffset + 4);
                var headerSize = 12 + (numTables * 16);

                var totalSize = headerSize;
                for (var i = 0; i < numTables; i++)
                {
                    var len = (int)ReadUInt32BE(ttcBytes, fontOffset + 12 + (i * 16) + 12);
                    totalSize += (len + 3) & ~3;
                }

                var standalone = new byte[totalSize];
                Buffer.BlockCopy(ttcBytes, fontOffset, standalone, 0, headerSize);

                var writePos = headerSize;
                for (var i = 0; i < numTables; i++)
                {
                    var recOffset = fontOffset + 12 + (i * 16);
                    var srcOffset = (int)ReadUInt32BE(ttcBytes, recOffset + 8);
                    var length = (int)ReadUInt32BE(ttcBytes, recOffset + 12);

                    WriteUInt32BE(standalone, 12 + (i * 16) + 8, (uint)writePos);
                    Buffer.BlockCopy(ttcBytes, srcOffset, standalone, writePos, length);
                    writePos += (length + 3) & ~3;
                }

                return standalone;
            }

            public ushort GetGlyphId(int codePoint)
            {
                return _cmap.TryGetValue(codePoint, out var gid) ? gid : (ushort)0;
            }

            public int GetAdvanceWidth1000(ushort gid)
            {
                var raw = gid < _advanceWidths.Length
                    ? _advanceWidths[gid]
                    : (_advanceWidths.Length > 0 ? _advanceWidths[0] : (ushort)500);
                return ScaleTo1000(raw, UnitsPerEm);
            }

            public double MeasureCodePointWidth(int codePoint, double fontSize)
            {
                var gid = GetGlyphId(codePoint);
                return (GetAdvanceWidth1000(gid) / 1000.0) * fontSize;
            }

            private void ParseCmap(byte[] bytes, int cmapOffset)
            {
                var numSubtables = ReadUInt16BE(bytes, cmapOffset + 2);
                var format4Offset = -1;
                var format12Offset = -1;

                for (var i = 0; i < numSubtables; i++)
                {
                    var recOffset = cmapOffset + 4 + (i * 8);
                    var platformId = ReadUInt16BE(bytes, recOffset);
                    var encodingId = ReadUInt16BE(bytes, recOffset + 2);
                    var subtableOffset = cmapOffset + (int)ReadUInt32BE(bytes, recOffset + 4);
                    var format = ReadUInt16BE(bytes, subtableOffset);

                    if ((platformId == 3 && encodingId == 10 && format == 12) ||
                        (platformId == 0 && format == 12))
                    {
                        format12Offset = subtableOffset;
                    }
                    else if ((platformId == 3 && encodingId == 1 && format == 4) ||
                             (platformId == 0 && format == 4))
                    {
                        if (format4Offset < 0)
                        {
                            format4Offset = subtableOffset;
                        }
                    }
                }

                if (format12Offset >= 0)
                {
                    var numGroups = (int)ReadUInt32BE(bytes, format12Offset + 12);
                    for (var g = 0; g < numGroups; g++)
                    {
                        var grpOffset = format12Offset + 16 + (g * 12);
                        var startChar = (int)ReadUInt32BE(bytes, grpOffset);
                        var endChar = (int)ReadUInt32BE(bytes, grpOffset + 4);
                        var startGlyph = (int)ReadUInt32BE(bytes, grpOffset + 8);
                        for (var cp = startChar; cp <= endChar; cp++)
                        {
                            _cmap[cp] = (ushort)(startGlyph + (cp - startChar));
                        }
                    }
                }
                else if (format4Offset >= 0)
                {
                    var segCount = ReadUInt16BE(bytes, format4Offset + 6) / 2;
                    var endCodeBase = format4Offset + 14;
                    var startCodeBase = endCodeBase + (segCount * 2) + 2;
                    var idDeltaBase = startCodeBase + (segCount * 2);
                    var idRangeOffsetBase = idDeltaBase + (segCount * 2);

                    for (var s = 0; s < segCount; s++)
                    {
                        var endCode = ReadUInt16BE(bytes, endCodeBase + (s * 2));
                        var startCode = ReadUInt16BE(bytes, startCodeBase + (s * 2));
                        var idDelta = ReadInt16BE(bytes, idDeltaBase + (s * 2));
                        var idRangeOffsetPos = idRangeOffsetBase + (s * 2);
                        var idRangeOffset = ReadUInt16BE(bytes, idRangeOffsetPos);

                        if (startCode == 0xFFFF && endCode == 0xFFFF)
                        {
                            break;
                        }

                        for (var cp = startCode; cp <= endCode; cp++)
                        {
                            ushort gid;
                            if (idRangeOffset == 0)
                            {
                                gid = (ushort)((cp + idDelta) & 0xFFFF);
                            }
                            else
                            {
                                var glyphAddr = idRangeOffsetPos + idRangeOffset + ((cp - startCode) * 2);
                                var glyphVal = ReadUInt16BE(bytes, glyphAddr);
                                gid = glyphVal == 0 ? (ushort)0 : (ushort)((glyphVal + idDelta) & 0xFFFF);
                            }

                            if (gid != 0)
                            {
                                _cmap[cp] = gid;
                            }
                        }
                    }
                }
            }

            private static int ScaleTo1000(int value, int unitsPerEm)
            {
                return unitsPerEm > 0 ? (int)Math.Round((value * 1000.0) / unitsPerEm) : value;
            }

            private static string SanitizePdfName(string name)
            {
                var sb = new StringBuilder();
                foreach (var ch in name)
                {
                    if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                    {
                        sb.Append(ch);
                    }
                }
                return sb.Length > 0 ? sb.ToString() : "CustomUnicodeFont";
            }

            private static ushort ReadUInt16BE(byte[] data, int offset)
            {
                return (ushort)((data[offset] << 8) | data[offset + 1]);
            }

            private static short ReadInt16BE(byte[] data, int offset)
            {
                return (short)((data[offset] << 8) | data[offset + 1]);
            }

            private static uint ReadUInt32BE(byte[] data, int offset)
            {
                return ((uint)data[offset] << 24) |
                       ((uint)data[offset + 1] << 16) |
                       ((uint)data[offset + 2] << 8) |
                       data[offset + 3];
            }

            private static void WriteUInt32BE(byte[] data, int offset, uint value)
            {
                data[offset] = (byte)((value >> 24) & 0xFF);
                data[offset + 1] = (byte)((value >> 16) & 0xFF);
                data[offset + 2] = (byte)((value >> 8) & 0xFF);
                data[offset + 3] = (byte)(value & 0xFF);
            }
        }

        #endregion
    }
}