using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using Wexflow.Core;

namespace Wexflow.Tasks.HtmlToPdf
{
    public class HtmlToPdf : Task
    {
        private static readonly Regex TagOrTextRegex = new Regex(
            @"<!--[\s\S]*?-->|<[^>]+>|[^<]+",
            RegexOptions.Compiled);

        private static readonly Regex IgnoredBlockRegex = new Regex(
            @"<(head|style|script)\b[\s\S]*?</\1>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex WhitespaceRegex = new Regex(
            @"\s+",
            RegexOptions.Compiled);

        public string SmbComputerName { get; }
        public string SmbDomain { get; }
        public string SmbUsername { get; }
        public string SmbPassword { get; }

        public HtmlToPdf(XElement xe, Workflow wf) : base(xe, wf)
        {
            SmbComputerName = GetSetting("smbComputerName");
            SmbDomain = GetSetting("smbDomain");
            SmbUsername = GetSetting("smbUsername");
            SmbPassword = GetSetting("smbPassword");
        }

        public override TaskStatus Run()
        {
            Info("Generating PDF files from HTML files...");

            bool success;
            var atLeastOneSuccess = false;

            try
            {
                if (!string.IsNullOrEmpty(SmbComputerName) && !string.IsNullOrEmpty(SmbUsername) && !string.IsNullOrEmpty(SmbPassword))
                {
                    using (NetworkShareAccesser.Access(SmbComputerName, SmbDomain, SmbUsername, SmbPassword))
                    {
                        success = ConvertFiles(ref atLeastOneSuccess);
                    }
                }
                else
                {
                    success = ConvertFiles(ref atLeastOneSuccess);
                }
            }
            catch (ThreadAbortException)
            {
                throw;
            }
            catch (Exception e)
            {
                ErrorFormat("An error occured while converting files.", e);
                success = false;
            }

            var status = Status.Success;

            if (!success && atLeastOneSuccess)
            {
                status = Status.Warning;
            }
            else if (!success)
            {
                status = Status.Error;
            }

            Info("Task finished.");
            return new TaskStatus(status, false);
        }

        private bool ConvertFiles(ref bool atLeastOneSuccess)
        {
            var success = true;
            var files = SelectFiles();

            if (files.Length > 0)
            {
                foreach (var file in files)
                {
                    try
                    {
                        var pdfPath = Path.Combine(Workflow.WorkflowTempFolder,
                            $"{Path.GetFileNameWithoutExtension(file.FileName)}_{DateTime.Now:yyyy-MM-dd-HH-mm-ss-fff}.pdf");

                        var html = File.ReadAllText(file.Path);
                        var blocks = ParseHtmlToBlocks(html);
                        PdfGenerator.WriteRichPdf(blocks, pdfPath);

                        Files.Add(new FileInf(pdfPath, Id));
                        InfoFormat("PDF {0} generated from the file {1}", pdfPath, file.Path);

                        if (!atLeastOneSuccess)
                        {
                            atLeastOneSuccess = true;
                        }
                    }
                    catch (ThreadAbortException)
                    {
                        throw;
                    }
                    catch (Exception e)
                    {
                        ErrorFormat("An error occured while generating the PDF of the file {0}", e, file.Path);
                        success = false;
                    }
                }
            }

            return success;
        }

        private static List<PdfBlock> ParseHtmlToBlocks(string html)
        {
            var cleaned = IgnoredBlockRegex.Replace(html ?? string.Empty, string.Empty);
            var blocks = new List<PdfBlock>();
            var currentBlock = new PdfBlock();

            var boldDepth = 0;
            var italicDepth = 0;
            var underlineDepth = 0;
            var preDepth = 0;
            var blockquoteDepth = 0;
            var listStack = new Stack<int>(); // -1 for <ul>, >= 1 for <ol> counter
            var currentFontSize = PdfGenerator.DefaultFontSize;
            var inTableRow = false;
            var cellCountInRow = 0;

            void FlushCurrentBlock(double spaceAfter = 0.0)
            {
                if (currentBlock.Spans.Count > 0)
                {
                    if (spaceAfter > 0)
                    {
                        currentBlock.SpaceAfter = Math.Max(currentBlock.SpaceAfter, spaceAfter);
                    }
                    blocks.Add(currentBlock);
                }

                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
            }

            foreach (Match match in TagOrTextRegex.Matches(cleaned))
            {
                var token = match.Value;
                if (token.StartsWith("<!--", StringComparison.Ordinal))
                {
                    continue;
                }

                if (token.StartsWith("<", StringComparison.Ordinal))
                {
                    var isClosing = token.StartsWith("</", StringComparison.Ordinal);
                    var tagName = ExtractTagName(token);
                    if (string.IsNullOrEmpty(tagName))
                    {
                        continue;
                    }

                    switch (tagName)
                    {
                        case "br":
                            currentBlock.Spans.Add(new PdfSpan("\n", GetStyle(boldDepth, italicDepth, underlineDepth), currentFontSize));
                            break;

                        case "hr":
                            FlushCurrentBlock(4.0);
                            blocks.Add(new PdfBlock
                            {
                                IsHorizontalRule = true,
                                LeftIndent = currentBlock.LeftIndent,
                                SpaceBefore = 4.0,
                                SpaceAfter = 6.0,
                                LineHeight = 14.0
                            });
                            break;

                        case "h1":
                        case "h2":
                        case "h3":
                        case "h4":
                        case "h5":
                        case "h6":
                            if (!isClosing)
                            {
                                FlushCurrentBlock(4.0);
                                boldDepth++;
                                currentFontSize = GetHeadingSize(tagName);
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, false, currentFontSize);
                                currentBlock.SpaceBefore = 6.0;
                            }
                            else
                            {
                                FlushCurrentBlock(6.0);
                                boldDepth = Math.Max(0, boldDepth - 1);
                                currentFontSize = PdfGenerator.DefaultFontSize;
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
                            }
                            break;

                        case "p":
                        case "div":
                        case "section":
                        case "article":
                        case "header":
                        case "footer":
                            if (!isClosing)
                            {
                                FlushCurrentBlock();
                            }
                            else
                            {
                                FlushCurrentBlock(tagName == "p" ? 6.0 : 2.0);
                            }
                            break;

                        case "pre":
                            if (!isClosing)
                            {
                                FlushCurrentBlock();
                                preDepth++;
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, true, currentFontSize);
                            }
                            else
                            {
                                FlushCurrentBlock(6.0);
                                preDepth = Math.Max(0, preDepth - 1);
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
                            }
                            break;

                        case "blockquote":
                            if (!isClosing)
                            {
                                FlushCurrentBlock();
                                blockquoteDepth++;
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
                            }
                            else
                            {
                                FlushCurrentBlock(6.0);
                                blockquoteDepth = Math.Max(0, blockquoteDepth - 1);
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
                            }
                            break;

                        case "ul":
                        case "ol":
                            if (!isClosing)
                            {
                                FlushCurrentBlock();
                                listStack.Push(tagName == "ol" ? 1 : -1);
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
                            }
                            else
                            {
                                FlushCurrentBlock(4.0);
                                if (listStack.Count > 0)
                                {
                                    listStack.Pop();
                                }
                                currentBlock = CreateBlock(blockquoteDepth, listStack.Count, preDepth > 0, currentFontSize);
                            }
                            break;

                        case "li":
                            if (!isClosing)
                            {
                                FlushCurrentBlock();
                                var marker = "• ";
                                if (listStack.Count > 0)
                                {
                                    var top = listStack.Pop();
                                    if (top >= 1)
                                    {
                                        marker = top + ". ";
                                        listStack.Push(top + 1);
                                    }
                                    else
                                    {
                                        listStack.Push(top);
                                    }
                                }
                                currentBlock.Spans.Add(new PdfSpan(marker, PdfTextStyle.Bold, currentFontSize));
                            }
                            else
                            {
                                FlushCurrentBlock(2.0);
                            }
                            break;

                        case "tr":
                            if (!isClosing)
                            {
                                FlushCurrentBlock();
                                inTableRow = true;
                                cellCountInRow = 0;
                            }
                            else
                            {
                                FlushCurrentBlock(3.0);
                                inTableRow = false;
                                cellCountInRow = 0;
                            }
                            break;

                        case "td":
                        case "th":
                            if (!isClosing)
                            {
                                if (inTableRow && cellCountInRow > 0)
                                {
                                    currentBlock.Spans.Add(new PdfSpan("    |    ", PdfTextStyle.Regular, currentFontSize));
                                }
                                cellCountInRow++;
                                if (tagName == "th")
                                {
                                    boldDepth++;
                                }
                            }
                            else if (tagName == "th")
                            {
                                boldDepth = Math.Max(0, boldDepth - 1);
                            }
                            break;

                        case "b":
                        case "strong":
                            boldDepth = isClosing ? Math.Max(0, boldDepth - 1) : boldDepth + 1;
                            break;

                        case "i":
                        case "em":
                            italicDepth = isClosing ? Math.Max(0, italicDepth - 1) : italicDepth + 1;
                            break;

                        case "u":
                        case "a":
                            underlineDepth = isClosing ? Math.Max(0, underlineDepth - 1) : underlineDepth + 1;
                            break;
                    }
                }
                else
                {
                    var decoded = WebUtility.HtmlDecode(token);
                    if (preDepth == 0)
                    {
                        decoded = WhitespaceRegex.Replace(decoded, " ");
                        if (currentBlock.Spans.Count == 0)
                        {
                            decoded = decoded.TrimStart(' ');
                        }
                    }

                    if (decoded.Length > 0)
                    {
                        currentBlock.Spans.Add(new PdfSpan(
                            decoded,
                            GetStyle(boldDepth, italicDepth, underlineDepth),
                            currentFontSize));
                    }
                }
            }

            FlushCurrentBlock();
            return blocks;
        }

        private static PdfBlock CreateBlock(int blockquoteDepth, int listDepth, bool preserveWhitespace, double fontSize)
        {
            return new PdfBlock
            {
                LeftIndent = (blockquoteDepth * 18.0) + (listDepth * 16.0),
                LineHeight = Math.Max(PdfGenerator.DefaultLineHeight, fontSize * 1.45),
                PreserveWhitespace = preserveWhitespace
            };
        }

        private static PdfTextStyle GetStyle(int boldDepth, int italicDepth, int underlineDepth)
        {
            var style = PdfTextStyle.Regular;
            if (boldDepth > 0)
            {
                style |= PdfTextStyle.Bold;
            }
            if (italicDepth > 0)
            {
                style |= PdfTextStyle.Italic;
            }
            if (underlineDepth > 0)
            {
                style |= PdfTextStyle.Underline;
            }
            return style;
        }

        private static double GetHeadingSize(string tagName)
        {
            switch (tagName)
            {
                case "h1": return 22.0;
                case "h2": return 18.0;
                case "h3": return 15.0;
                case "h4": return 13.5;
                case "h5": return 12.0;
                case "h6": return 11.0;
                default: return PdfGenerator.DefaultFontSize;
            }
        }

        private static string ExtractTagName(string tagToken)
        {
            var sb = new StringBuilder();
            for (var i = 1; i < tagToken.Length; i++)
            {
                var ch = tagToken[i];
                if (ch == '/' && sb.Length == 0)
                {
                    continue;
                }
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    sb.Append(char.ToLowerInvariant(ch));
                }
                else
                {
                    break;
                }
            }
            return sb.ToString();
        }
    }
}