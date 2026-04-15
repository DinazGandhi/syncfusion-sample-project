using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;
using Syncfusion.Pdf.Interactive;
using Syncfusion.Pdf.Parsing;

namespace SyncfusionSampleProject.Samples;

/// <summary>
/// Adds repeated section headers to continued annual report pages by:
/// 1. reading the contents anchors from the source HTML,
/// 2. detecting the matching PDF start page for each section,
/// 3. drawing the same header text on subsequent pages in the section,
/// 4. rebuilding the contents page ranges and bookmarks from the detected spans.
/// </summary>
public static class AnnualReportPdfHeaderHelper
{
    public const float RecommendedTopMargin = 90f;

    public const string RecommendedPageCss = "@page { size: A4; margin: 90px 40px 60px; }";

    public static void ApplyDynamicHeadersAndContents(
        PdfDocument document,
        PdfLoadedDocument loadedDocument,
        string htmlContent)
    {
        if (document is null)
        {
            throw new ArgumentNullException(nameof(document));
        }

        if (loadedDocument is null)
        {
            throw new ArgumentNullException(nameof(loadedDocument));
        }

        if (string.IsNullOrWhiteSpace(htmlContent) || document.Pages.Count == 0)
        {
            return;
        }

        var sections = BuildSectionsFromHtml(htmlContent);
        var pageTexts = ReadPageTexts(loadedDocument);

        if (pageTexts.Count == 0)
        {
            return;
        }

        int contentsPageIndex = FindContentsPageIndex(pageTexts);
        if (contentsPageIndex < 0)
        {
            contentsPageIndex = Math.Min(1, pageTexts.Count - 1);
        }

        int pagesToSkip = Math.Min(contentsPageIndex + 1, document.Pages.Count);
        int pagesToNumber = Math.Max(document.Pages.Count - pagesToSkip, 0);

        var detectedSections = DetectSections(pageTexts, sections, contentsPageIndex);

        ApplyRepeatingHeaders(document, detectedSections);
        DrawPageNumbers(document, pagesToSkip, pagesToNumber);
        RewriteContentsPage(document, contentsPageIndex, detectedSections, pagesToSkip, pagesToNumber);
        AddBookmarks(document, detectedSections);
    }

    private static IReadOnlyList<AnnualReportSectionHeader> BuildSectionsFromHtml(string htmlContent)
    {
        var sections = new List<AnnualReportSectionHeader>();
        var seenAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var tocMatches = Regex.Matches(
            htmlContent,
            "<a\\s+href=['\"]#(?<id>[^'\"]+)['\"][^>]*>(?<title>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        foreach (Match tocMatch in tocMatches)
        {
            string anchorId = tocMatch.Groups["id"].Value.Trim();
            if (string.IsNullOrWhiteSpace(anchorId) || !seenAnchors.Add(anchorId))
            {
                continue;
            }

            string tocTitle = CleanHtmlText(tocMatch.Groups["title"].Value);
            string sectionHtml = ExtractSectionHtml(htmlContent, anchorId);
            var headerLines = ExtractHeaderLinesFromSectionHtml(sectionHtml);

            sections.Add(
                new AnnualReportSectionHeader
                {
                    AnchorId = anchorId,
                    TocTitle = tocTitle,
                    DetectionKeys = BuildDetectionKeys(tocTitle, headerLines),
                    HeaderLines = headerLines
                });
        }

        if (sections.Count > 0)
        {
            return sections;
        }

        return BuildFallbackSections();
    }

    private static IReadOnlyList<AnnualReportSectionHeader> BuildFallbackSections()
    {
        return new List<AnnualReportSectionHeader>
        {
            new() { TocTitle = "Legal and Administrative Information", DetectionKeys = BuildDetectionKeys("Legal and Administrative Information", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Trustees' Report", DetectionKeys = BuildDetectionKeys("Trustees' Report", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Independent Examiner's Report", DetectionKeys = BuildDetectionKeys("Independent Examiner's Report", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Independent Auditor's Report", DetectionKeys = BuildDetectionKeys("Independent Auditor's Report", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Statement of Financial Activities", DetectionKeys = BuildDetectionKeys("Statement of Financial Activities", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Balance Sheet", DetectionKeys = BuildDetectionKeys("Balance Sheet", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Receipts and Payments", DetectionKeys = BuildDetectionKeys("Receipts and Payments", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Statement of Assets and Liabilities", DetectionKeys = BuildDetectionKeys("Statement of Assets and Liabilities", Array.Empty<string>()), HeaderLines = Array.Empty<string>() },
            new() { TocTitle = "Notes to the Financial Statements", DetectionKeys = BuildDetectionKeys("Notes to the Financial Statements", Array.Empty<string>()), HeaderLines = Array.Empty<string>() }
        };
    }

    private static string ExtractSectionHtml(string htmlContent, string anchorId)
    {
        if (string.IsNullOrWhiteSpace(anchorId))
        {
            return string.Empty;
        }

        string pattern =
            $"<div[^>]*\\bid=['\"]{Regex.Escape(anchorId)}['\"][^>]*>(?<section>.*?)(?=<!--PAGE_BREAK-->|</body>)";

        var match = Regex.Match(
            htmlContent,
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        return match.Success ? match.Groups["section"].Value : string.Empty;
    }

    private static IReadOnlyList<string> ExtractHeaderLinesFromSectionHtml(string sectionHtml)
    {
        if (string.IsNullOrWhiteSpace(sectionHtml))
        {
            return Array.Empty<string>();
        }

        var lines = Regex.Matches(
                sectionHtml,
                "<(h1|h2|h3|h4|p)\\b[^>]*>(?<text>.*?)</\\1>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline)
            .Cast<Match>()
            .Select(match => CleanHtmlText(match.Groups["text"].Value))
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Take(3)
            .ToList();

        return lines;
    }

    private static IReadOnlyList<string> BuildDetectionKeys(string tocTitle, IReadOnlyList<string> headerLines)
    {
        var keys = new List<string>();

        void AddKey(string value)
        {
            string normalized = Normalize(value);
            if (!string.IsNullOrWhiteSpace(normalized) && !keys.Contains(normalized, StringComparer.Ordinal))
            {
                keys.Add(normalized);
            }
        }

        AddKey(tocTitle);

        foreach (string line in headerLines)
        {
            AddKey(line);
        }

        return keys;
    }

    private static IReadOnlyDictionary<int, PageTextInfo> ReadPageTexts(PdfLoadedDocument loadedDocument)
    {
        var pageTexts = new Dictionary<int, PageTextInfo>();

        for (int index = 0; index < loadedDocument.Pages.Count; index++)
        {
            var page = loadedDocument.Pages[index] as PdfLoadedPage;
            string rawText = page?.ExtractText() ?? string.Empty;

            pageTexts[index] = new PageTextInfo
            {
                Raw = rawText,
                Normalized = Normalize(rawText),
                LeadingWindow = Normalize(string.Join(" ", SplitNonEmptyLines(rawText).Take(12)))
            };
        }

        return pageTexts;
    }

    private static int FindContentsPageIndex(IReadOnlyDictionary<int, PageTextInfo> pageTexts)
    {
        foreach (var item in pageTexts.OrderBy(x => x.Key))
        {
            if (item.Value.Normalized.Contains("CONTENTS", StringComparison.Ordinal))
            {
                return item.Key;
            }
        }

        return -1;
    }

    private static IReadOnlyList<DetectedAnnualReportSection> DetectSections(
        IReadOnlyDictionary<int, PageTextInfo> pageTexts,
        IReadOnlyList<AnnualReportSectionHeader> sections,
        int contentsPageIndex)
    {
        var detected = new List<DetectedAnnualReportSection>();
        int searchFromPage = Math.Max(contentsPageIndex + 1, 0);

        foreach (AnnualReportSectionHeader section in sections)
        {
            for (int pageIndex = searchFromPage; pageIndex < pageTexts.Count; pageIndex++)
            {
                if (!SectionMatchesPage(section, pageTexts[pageIndex]))
                {
                    continue;
                }

                var headerLines = section.HeaderLines.Count >= 3
                    ? section.HeaderLines
                    : ExtractHeaderLinesFromPageText(pageTexts[pageIndex].Raw);

                detected.Add(
                    new DetectedAnnualReportSection
                    {
                        TocTitle = section.TocTitle,
                        StartPageIndex = pageIndex,
                        EndPageIndex = pageIndex,
                        HeaderLines = headerLines
                    });

                searchFromPage = pageIndex + 1;
                break;
            }
        }

        for (int index = 0; index < detected.Count; index++)
        {
            detected[index].EndPageIndex = index < detected.Count - 1
                ? detected[index + 1].StartPageIndex - 1
                : pageTexts.Count - 1;
        }

        return detected;
    }

    private static bool SectionMatchesPage(AnnualReportSectionHeader section, PageTextInfo pageText)
    {
        foreach (string detectionKey in section.DetectionKeys)
        {
            if (pageText.LeadingWindow.Contains(detectionKey, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> ExtractHeaderLinesFromPageText(string rawText)
    {
        return SplitNonEmptyLines(rawText)
            .Take(3)
            .ToList();
    }

    private static IReadOnlyList<string> SplitNonEmptyLines(string rawText)
    {
        return (rawText ?? string.Empty)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToList();
    }

    private static void ApplyRepeatingHeaders(
        PdfDocument document,
        IReadOnlyList<DetectedAnnualReportSection> detectedSections)
    {
        var companyFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10f, PdfFontStyle.Bold);
        var titleFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10f, PdfFontStyle.Bold);
        var periodFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10f);
        PdfBrush brush = PdfBrushes.Black;

        foreach (DetectedAnnualReportSection section in detectedSections)
        {
            if (section.HeaderLines.Count == 0)
            {
                continue;
            }

            for (int pageIndex = section.StartPageIndex + 1; pageIndex <= section.EndPageIndex; pageIndex++)
            {
                if (pageIndex < 0 || pageIndex >= document.Pages.Count)
                {
                    continue;
                }

                var page = document.Pages[pageIndex];
                float pageWidth = page.GetClientSize().Width;
                float topY = 18f;

                for (int lineIndex = 0; lineIndex < section.HeaderLines.Count; lineIndex++)
                {
                    string line = section.HeaderLines[lineIndex];
                    PdfFont font = lineIndex switch
                    {
                        0 => companyFont,
                        1 => titleFont,
                        _ => periodFont
                    };

                    SizeF textSize = font.MeasureString(line);
                    float x = (pageWidth - textSize.Width) / 2;
                    float y = topY + (lineIndex * 14f);

                    page.Graphics.DrawString(line, font, brush, new PointF(Math.Max(x, 40f), y));
                }
            }
        }
    }

    private static void DrawPageNumbers(PdfDocument document, int pagesToSkip, int pagesToNumber)
    {
        PdfFont footerFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10f);
        PdfBrush brush = PdfBrushes.Black;

        for (int pageIndex = pagesToSkip; pageIndex < document.Pages.Count; pageIndex++)
        {
            int displayPage = (pageIndex - pagesToSkip) + 1;
            string footer = $"Page {displayPage} of {pagesToNumber}";

            var page = document.Pages[pageIndex];
            SizeF size = footerFont.MeasureString(footer);

            float x = (page.GetClientSize().Width - size.Width) / 2;
            float y = page.GetClientSize().Height - size.Height - 10f;

            page.Graphics.DrawString(footer, footerFont, brush, new PointF(x, y));
        }
    }

    private static void RewriteContentsPage(
        PdfDocument document,
        int contentsPageIndex,
        IReadOnlyList<DetectedAnnualReportSection> detectedSections,
        int pagesToSkip,
        int pagesToNumber)
    {
        if (contentsPageIndex < 0 || contentsPageIndex >= document.Pages.Count)
        {
            return;
        }

        var contentsPage = document.Pages[contentsPageIndex];
        PdfBrush whiteBrush = new PdfSolidBrush(Color.White);
        PdfBrush textBrush = PdfBrushes.Black;
        PdfFont tocFont = new PdfStandardFont(PdfFontFamily.Helvetica, 10f);

        contentsPage.Graphics.DrawRectangle(
            whiteBrush,
            new RectangleF(60f, 120f, contentsPage.GetClientSize().Width - 120f, 350f));

        float leftX = 55f;
        float rightX = contentsPage.GetClientSize().Width - 70f;
        float y = 160f;

        var tocEntries = detectedSections
            .Select(section => new
            {
                section.TocTitle,
                Start = Math.Max((section.StartPageIndex - pagesToSkip) + 1, 1),
                End = Math.Max((section.EndPageIndex - pagesToSkip) + 1, 1)
            })
            .Where(entry => entry.Start <= pagesToNumber)
            .Select(entry => new
            {
                entry.TocTitle,
                PageNo = entry.Start == entry.End ? entry.Start.ToString() : $"{entry.Start} - {entry.End}"
            })
            .ToList();

        float maxPageWidth = tocEntries.Count == 0
            ? 0f
            : tocEntries.Max(entry => tocFont.MeasureString(entry.PageNo).Width);

        float fixedDotStart = leftX + 180f;
        float dotsEnd = rightX - maxPageWidth - 25f;

        foreach (var entry in tocEntries)
        {
            contentsPage.Graphics.DrawString(entry.TocTitle, tocFont, textBrush, new PointF(leftX, y));

            float titleWidth = tocFont.MeasureString(entry.TocTitle).Width;
            float dotWidth = tocFont.MeasureString(".").Width;

            float dotsStart = Math.Max(leftX + titleWidth + 10f, fixedDotStart);
            float available = dotsEnd - dotsStart;
            int dotCount = available > 0 ? (int)Math.Floor(available / dotWidth) : 0;

            float actualStartX = dotsEnd - (dotCount * dotWidth);
            if (actualStartX < dotsStart)
            {
                actualStartX = dotsStart;
            }

            for (int index = 0; index < dotCount; index++)
            {
                float dotX = actualStartX + (index * dotWidth);
                contentsPage.Graphics.DrawString(".", tocFont, textBrush, new PointF(dotX, y));
            }

            contentsPage.Graphics.DrawString(entry.PageNo, tocFont, textBrush, new PointF(dotsEnd + 15f, y));
            y += 25f;
        }
    }

    private static void AddBookmarks(
        PdfDocument document,
        IReadOnlyList<DetectedAnnualReportSection> detectedSections)
    {
        foreach (DetectedAnnualReportSection section in detectedSections)
        {
            if (section.StartPageIndex < 0 || section.StartPageIndex >= document.Pages.Count)
            {
                continue;
            }

            var bookmark = document.Bookmarks.Add(section.TocTitle);
            bookmark.Destination = new PdfDestination(document.Pages[section.StartPageIndex])
            {
                Mode = PdfDestinationMode.Location,
                Location = new PointF(0, 0),
                Zoom = 1
            };
        }
    }

    private static string CleanHtmlText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string withoutTags = Regex.Replace(value, "<[^>]+>", " ", RegexOptions.Singleline);
        string decoded = WebUtility.HtmlDecode(withoutTags);
        return Regex.Replace(decoded, "\\s+", " ").Trim();
    }

    private static string Normalize(string value)
    {
        return (value ?? string.Empty)
            .Replace("’", "'", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal)
            .ToUpperInvariant();
    }

    private sealed class PageTextInfo
    {
        public string Raw { get; init; } = string.Empty;

        public string Normalized { get; init; } = string.Empty;

        public string LeadingWindow { get; init; } = string.Empty;
    }

    private sealed class AnnualReportSectionHeader
    {
        public string AnchorId { get; init; } = string.Empty;

        public string TocTitle { get; init; } = string.Empty;

        public IReadOnlyList<string> DetectionKeys { get; init; } = Array.Empty<string>();

        public IReadOnlyList<string> HeaderLines { get; init; } = Array.Empty<string>();
    }

    private sealed class DetectedAnnualReportSection
    {
        public string TocTitle { get; init; } = string.Empty;

        public int StartPageIndex { get; init; }

        public int EndPageIndex { get; set; }

        public IReadOnlyList<string> HeaderLines { get; init; } = Array.Empty<string>();
    }
}
