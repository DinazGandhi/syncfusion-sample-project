# syncfusion-sample-project

This repository contains a drop-in helper for the annual report PDF scenario described in the task:

- source HTML already contains the first-page section header,
- the contents page determines the section order,
- continuation pages need the same header repeated automatically,
- the header text is dynamic because the company name and period change per report.

## Added sample

`samples/AnnualReportPdfHeaderHelper.cs`

The helper:

1. reads the contents anchors from the HTML,
2. extracts the real header lines from each section's first HTML page,
3. detects the matching PDF start page for every section,
4. draws the same header on continuation pages,
5. rebuilds contents page ranges from the detected page spans,
6. recreates bookmarks from the same section detection.

## Integration outline

Use the helper from your existing `DownloadAnnualReportSavedFileAsync` PDF branch.

### 1. Reserve enough top space for repeated headers

Replace the CSS override with:

```csharp
htmlContent = Regex.Replace(
    htmlContent,
    @"@page\s*{[^}]*}",
    AnnualReportPdfHeaderHelper.RecommendedPageCss,
    RegexOptions.IgnoreCase | RegexOptions.Singleline
);
```

And increase the Syncfusion top margin:

```csharp
var settings = new BlinkConverterSettings
{
    Margin = new Syncfusion.Pdf.Graphics.PdfMargins
    {
        Top = (int)AnnualReportPdfHeaderHelper.RecommendedTopMargin,
        Bottom = 40,
        Left = 40,
        Right = 40
    },
    EnableHyperLink = true,
    ViewPortSize = new Syncfusion.Drawing.Size(1024, 0)
};
```

### 2. Replace the manual section/footer/toc block

After `document.Save(tempStream)` and `using var loadedDocument = new PdfLoadedDocument(tempStream);`,
replace the large manual block that:

- extracts page text,
- finds the contents page,
- detects section starts,
- draws footers,
- rewrites the contents page,
- adds bookmarks,

with:

```csharp
AnnualReportPdfHeaderHelper.ApplyDynamicHeadersAndContents(
    document,
    loadedDocument,
    htmlContent);
```

## Why this fixes the issue

If the contents page says:

- `Trustees' Report ........ 2 - 3`
- `Independent Auditor's Report ........ 4 - 6`

the helper detects page 2 and page 4 as section starts, captures their dynamic header lines,
then draws the same header on pages 3, 5 and 6.

That means the repeated header is no longer static and does not depend on hard-coded company names
or dates.