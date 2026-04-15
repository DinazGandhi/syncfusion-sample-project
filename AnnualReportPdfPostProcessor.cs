using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Syncfusion.Drawing;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;
using Syncfusion.Pdf.Interactive;
using Syncfusion.Pdf.Parsing;

namespace SyncfusionSampleProject
{
    /// <summary>
    /// Applies page numbers, bookmarks, a regenerated contents page, and
    /// repeated section headers for continuation pages in annual report PDFs.
    /// </summary>
    public static class AnnualReportPdfPostProcessor
    {
        private static readonly Regex ContentsLineRegex = new Regex(
            @"^(?<title>.+?)(?:\s+\.{2,}|\s{2,})(?<start>\d+)(?:\s*[-–]\s*(?<end>\d+))?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase
        );

        private static readonly Regex FooterLineRegex = new Regex(
            @"^(?:Page\s+\d+\s+of\s+\d+|--\s*\d+\s+of\s+\d+\s*--)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase
        );

        private static readonly Regex PeriodLineRegex = new Regex(
            @"^(FOR\s+THE\s+(YEAR|PERIOD)\s+ENDED|AS\s+AT|AS\s+OF)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase
        );

        public static void ApplyHeadersFootersContentsAndBookmarks(
            PdfDocument document,
            PdfLoadedDocument loadedDocument
        )
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            if (loadedDocument == null)
                throw new ArgumentNullException(nameof(loadedDocument));

            if (document.Pages.Count == 0 || loadedDocument.Pages.Count == 0)
                return;

            var rawPageTexts = new Dictionary<int, string>();
            var normalizedPageTexts = new Dictionary<int, string>();

            for (int i = 0; i < loadedDocument.Pages.Count; i++)
            {
                var loadedPage = loadedDocument.Pages[i] as PdfLoadedPage;
                string pageText = loadedPage?.ExtractText() ?? string.Empty;

                rawPageTexts[i] = pageText;
                normalizedPageTexts[i] = Normalize(pageText);
            }

            int contentsPageIndex = FindContentsPageIndex(normalizedPageTexts);
            if (contentsPageIndex < 0)
            {
                contentsPageIndex = Math.Min(1, document.Pages.Count - 1);
            }

            int pagesToSkip = Math.Min(contentsPageIndex + 1, document.Pages.Count);
            int pagesToNumber = Math.Max(document.Pages.Count - pagesToSkip, 0);

            string contentsPageText;
            rawPageTexts.TryGetValue(contentsPageIndex, out contentsPageText);

            var tocEntries = ParseContentsEntries(contentsPageText ?? string.Empty);

            if (tocEntries.Count == 0)
            {
                tocEntries = BuildFallbackEntries(normalizedPageTexts, contentsPageIndex, pagesToSkip);
            }

            MapEntriesToActualPages(tocEntries, pagesToSkip, document.Pages.Count);
            PopulateHeaderLines(tocEntries, rawPageTexts);

            DrawPageNumbers(document, pagesToSkip, pagesToNumber);
            RewriteContentsPage(document, contentsPageIndex, tocEntries, pagesToSkip, pagesToNumber);
            DrawContinuationHeaders(document, tocEntries);
            AddBookmarks(document, tocEntries);
        }

        private static int FindContentsPageIndex(IReadOnlyDictionary<int, string> pageTexts)
        {
            foreach (var item in pageTexts.OrderBy(x => x.Key))
            {
                if (item.Value.IndexOf("CONTENTS", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return item.Key;
                }
            }

            return -1;
        }

        private static List<ContentsEntry> ParseContentsEntries(string contentsPageText)
        {
            var entries = new List<ContentsEntry>();

            foreach (string line in SplitLines(contentsPageText))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                Match match = ContentsLineRegex.Match(trimmed);
                if (!match.Success)
                    continue;

                string title = match.Groups["title"].Value.Trim();
                if (!int.TryParse(match.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int startPage))
                    continue;

                int endPage = startPage;
                if (match.Groups["end"].Success)
                {
                    int.TryParse(match.Groups["end"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out endPage);
                }

                if (endPage < startPage)
                    endPage = startPage;

                entries.Add(new ContentsEntry(title, startPage, endPage));
            }

            return entries;
        }

        private static List<ContentsEntry> BuildFallbackEntries(
            IReadOnlyDictionary<int, string> normalizedPageTexts,
            int contentsPageIndex,
            int pagesToSkip
        )
        {
            var fallbackTitles = new List<string>
            {
                "Legal and Administrative Information",
                "Trustees' Report",
                "Independent Examiner's Report",
                "Independent Auditor's Report",
                "Statement of Financial Activities",
                "Receipts and Payments",
                "Statement of Assets and Liabilities",
                "Balance Sheet",
                "Notes to the Financial Statements"
            };

            var entries = new List<ContentsEntry>();
            int lastDisplayPage = Math.Max(normalizedPageTexts.Count - pagesToSkip, 0);

            foreach (var page in normalizedPageTexts.OrderBy(x => x.Key))
            {
                if (page.Key <= contentsPageIndex)
                    continue;

                string headerPart = page.Value.Length > 500 ? page.Value.Substring(0, 500) : page.Value;
                string matchedTitle = fallbackTitles.FirstOrDefault(
                    title => headerPart.Contains(Normalize(title))
                );

                if (string.IsNullOrWhiteSpace(matchedTitle))
                    continue;

                int startDisplayPage = (page.Key - pagesToSkip) + 1;
                entries.Add(new ContentsEntry(matchedTitle, startDisplayPage, startDisplayPage));
                fallbackTitles.Remove(matchedTitle);
            }

            for (int i = 0; i < entries.Count; i++)
            {
                int endPage = i < entries.Count - 1
                    ? Math.Max(entries[i + 1].StartDisplayPage - 1, entries[i].StartDisplayPage)
                    : Math.Max(lastDisplayPage, entries[i].StartDisplayPage);

                entries[i].EndDisplayPage = endPage;
            }

            return entries;
        }

        private static void MapEntriesToActualPages(
            List<ContentsEntry> entries,
            int pagesToSkip,
            int totalPageCount
        )
        {
            if (totalPageCount == 0)
                return;

            int lastPageIndex = totalPageCount - 1;

            foreach (var entry in entries)
            {
                int startIndex = pagesToSkip + Math.Max(entry.StartDisplayPage, 1) - 1;
                int endIndex = pagesToSkip + Math.Max(entry.EndDisplayPage, entry.StartDisplayPage) - 1;

                entry.ActualStartPageIndex = Clamp(startIndex, 0, lastPageIndex);
                entry.ActualEndPageIndex = Clamp(endIndex, entry.ActualStartPageIndex, lastPageIndex);
            }
        }

        private static void PopulateHeaderLines(
            IEnumerable<ContentsEntry> entries,
            IReadOnlyDictionary<int, string> rawPageTexts
        )
        {
            foreach (var entry in entries)
            {
                string sectionFirstPageText;
                if (!rawPageTexts.TryGetValue(entry.ActualStartPageIndex, out sectionFirstPageText))
                    continue;

                var headerLines = ExtractHeaderLines(sectionFirstPageText);

                if (headerLines.Count == 0)
                {
                    headerLines = BuildFallbackHeaderLines(sectionFirstPageText, entry.Title);
                }

                entry.HeaderLines.Clear();
                entry.HeaderLines.AddRange(headerLines);
            }
        }

        private static List<string> ExtractHeaderLines(string pageText)
        {
            var lines = SplitLines(pageText)
                .Where(line => !FooterLineRegex.IsMatch(line))
                .ToList();

            var headerLines = new List<string>();

            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                if (FooterLineRegex.IsMatch(trimmed))
                    break;

                headerLines.Add(trimmed);

                if (PeriodLineRegex.IsMatch(trimmed) && headerLines.Count > 1)
                    break;

                if (headerLines.Count >= 6)
                    break;
            }

            if (headerLines.Count > 0 && !headerLines.Any(line => PeriodLineRegex.IsMatch(line)))
            {
                string periodLine = lines.FirstOrDefault(line => PeriodLineRegex.IsMatch(line));
                if (!string.IsNullOrWhiteSpace(periodLine))
                {
                    headerLines.Add(periodLine.Trim());
                }
            }

            return headerLines;
        }

        private static List<string> BuildFallbackHeaderLines(string pageText, string tocTitle)
        {
            var lines = SplitLines(pageText).ToList();
            string companyName = lines.FirstOrDefault() ?? string.Empty;
            string periodLine = lines.FirstOrDefault(line => PeriodLineRegex.IsMatch(line)) ?? string.Empty;

            var headerLines = new List<string>();

            if (!string.IsNullOrWhiteSpace(companyName))
                headerLines.Add(companyName.Trim());

            if (!string.IsNullOrWhiteSpace(tocTitle))
                headerLines.Add(tocTitle.Trim().ToUpperInvariant());

            if (!string.IsNullOrWhiteSpace(periodLine))
                headerLines.Add(periodLine.Trim());

            return headerLines;
        }

        private static void DrawPageNumbers(PdfDocument document, int pagesToSkip, int pagesToNumber)
        {
            PdfFont footerFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10);
            PdfBrush brush = PdfBrushes.Black;

            for (int i = pagesToSkip; i < document.Pages.Count; i++)
            {
                int displayPage = (i - pagesToSkip) + 1;
                string footer = string.Format(
                    CultureInfo.InvariantCulture,
                    "Page {0} of {1}",
                    displayPage,
                    pagesToNumber
                );

                PdfPageBase page = document.Pages[i];
                SizeF size = footerFont.MeasureString(footer);

                float x = (page.GetClientSize().Width - size.Width) / 2;
                float y = page.GetClientSize().Height - size.Height - 10;

                page.Graphics.DrawString(footer, footerFont, brush, new PointF(x, y));
            }
        }

        private static void RewriteContentsPage(
            PdfDocument document,
            int contentsPageIndex,
            IReadOnlyCollection<ContentsEntry> entries,
            int pagesToSkip,
            int pagesToNumber
        )
        {
            if (contentsPageIndex < 0 || contentsPageIndex >= document.Pages.Count)
                return;

            var orderedEntries = entries
                .Where(entry => entry.ActualStartPageIndex >= pagesToSkip)
                .OrderBy(entry => entry.ActualStartPageIndex)
                .ToList();

            if (orderedEntries.Count == 0)
                return;

            PdfPageBase contentsPage = document.Pages[contentsPageIndex];
            PdfBrush whiteBrush = new PdfSolidBrush(Color.White);
            PdfBrush brush = PdfBrushes.Black;
            PdfFont tocFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10);

            float boxHeight = Math.Max(350f, orderedEntries.Count * 25f + 60f);
            contentsPage.Graphics.DrawRectangle(
                whiteBrush,
                new RectangleF(60, 120, contentsPage.GetClientSize().Width - 120, boxHeight)
            );

            float leftX = 55f;
            float rightX = contentsPage.GetClientSize().Width - 70f;
            float y = 160f;

            var tocEntries = new List<RenderedContentsEntry>();

            foreach (var entry in orderedEntries)
            {
                int startPage = (entry.ActualStartPageIndex - pagesToSkip) + 1;
                int endPage = (entry.ActualEndPageIndex - pagesToSkip) + 1;

                if (startPage < 1 || startPage > pagesToNumber)
                    continue;

                if (endPage < startPage)
                    endPage = startPage;

                string pageNo = startPage == endPage
                    ? startPage.ToString(CultureInfo.InvariantCulture)
                    : string.Format(CultureInfo.InvariantCulture, "{0} - {1}", startPage, endPage);

                tocEntries.Add(new RenderedContentsEntry(entry.Title, pageNo));
            }

            float maxPageWidth = 0f;
            foreach (var entry in tocEntries)
            {
                float width = tocFont.MeasureString(entry.PageNo).Width;
                if (width > maxPageWidth)
                    maxPageWidth = width;
            }

            float fixedDotStart = leftX + 180f;
            float dotsEnd = rightX - maxPageWidth - 25f;

            foreach (var entry in tocEntries)
            {
                contentsPage.Graphics.DrawString(entry.Title, tocFont, brush, new PointF(leftX, y));

                float titleWidth = tocFont.MeasureString(entry.Title).Width;
                float dotsStart = Math.Max(leftX + titleWidth + 10f, fixedDotStart);
                float dotWidth = tocFont.MeasureString(".").Width;

                float available = dotsEnd - dotsStart;
                int dotCount = available > 0 ? (int)Math.Floor(available / dotWidth) : 0;
                float actualStartX = dotsEnd - (dotCount * dotWidth);

                if (actualStartX < dotsStart)
                    actualStartX = dotsStart;

                for (int i = 0; i < dotCount; i++)
                {
                    float dotX = actualStartX + (i * dotWidth);
                    contentsPage.Graphics.DrawString(".", tocFont, brush, new PointF(dotX, y));
                }

                float pageNumberX = dotsEnd + 15f;
                contentsPage.Graphics.DrawString(entry.PageNo, tocFont, brush, new PointF(pageNumberX, y));

                y += 25f;
            }
        }

        private static void DrawContinuationHeaders(PdfDocument document, IEnumerable<ContentsEntry> entries)
        {
            PdfBrush brush = PdfBrushes.Black;
            PdfFont companyFont = new PdfStandardFont(PdfFontFamily.Helvetica, 9.5f, PdfFontStyle.Bold);
            PdfFont titleFont = new PdfStandardFont(PdfFontFamily.Helvetica, 9.5f, PdfFontStyle.Bold);
            PdfFont periodFont = new PdfStandardFont(PdfFontFamily.Helvetica, 8.5f);

            foreach (var entry in entries)
            {
                if (entry.HeaderLines.Count == 0)
                    continue;

                if (entry.ActualEndPageIndex <= entry.ActualStartPageIndex)
                    continue;

                for (int pageIndex = entry.ActualStartPageIndex + 1; pageIndex <= entry.ActualEndPageIndex; pageIndex++)
                {
                    if (pageIndex < 0 || pageIndex >= document.Pages.Count)
                        continue;

                    PdfPageBase page = document.Pages[pageIndex];
                    float y = 8f;
                    float leftX = 55f;

                    for (int i = 0; i < entry.HeaderLines.Count; i++)
                    {
                        string line = entry.HeaderLines[i];
                        PdfFont font;

                        if (i == 0)
                        {
                            font = companyFont;
                        }
                        else if (PeriodLineRegex.IsMatch(line))
                        {
                            font = periodFont;
                        }
                        else
                        {
                            font = titleFont;
                        }

                        page.Graphics.DrawString(line, font, brush, new PointF(leftX, y));
                        y += 10.5f;
                    }
                }
            }
        }

        private static void AddBookmarks(PdfDocument document, IEnumerable<ContentsEntry> entries)
        {
            foreach (var entry in entries)
            {
                if (entry.ActualStartPageIndex < 0 || entry.ActualStartPageIndex >= document.Pages.Count)
                    continue;

                PdfBookmark bookmark = document.Bookmarks.Add(entry.Title);
                bookmark.Destination = new PdfDestination(document.Pages[entry.ActualStartPageIndex])
                {
                    Mode = PdfDestinationMode.Location,
                    Location = new PointF(0, 0),
                    Zoom = 1
                };
            }
        }

        private static IEnumerable<string> SplitLines(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Enumerable.Empty<string>();

            return Regex.Split(text, @"\r\n|\r|\n")
                .Select(line => line.Trim())
                .Where(line => line.Length > 0);
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            string normalized = value
                .Replace("’", "'")
                .Replace("‘", "'")
                .Replace("–", "-")
                .Replace("—", "-")
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Replace("\t", " ");

            normalized = Regex.Replace(normalized, @"\s+", " ");
            return normalized.Trim().ToUpperInvariant();
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min)
                return min;

            if (value > max)
                return max;

            return value;
        }

        private sealed class ContentsEntry
        {
            public ContentsEntry(string title, int startDisplayPage, int endDisplayPage)
            {
                Title = title;
                StartDisplayPage = startDisplayPage;
                EndDisplayPage = endDisplayPage;
                HeaderLines = new List<string>();
            }

            public string Title { get; }
            public int StartDisplayPage { get; }
            public int EndDisplayPage { get; set; }
            public int ActualStartPageIndex { get; set; }
            public int ActualEndPageIndex { get; set; }
            public List<string> HeaderLines { get; }
        }

        private sealed class RenderedContentsEntry
        {
            public RenderedContentsEntry(string title, string pageNo)
            {
                Title = title;
                PageNo = pageNo;
            }

            public string Title { get; }
            public string PageNo { get; }
        }
    }
}
