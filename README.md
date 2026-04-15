# syncfusion-sample-project

This workspace only included a placeholder README, so the annual-report fix has been added as a standalone helper you can drop into your existing Syncfusion export service:

- `AnnualReportPdfPostProcessor.cs`

## What the helper does

- parses the Contents page dynamically instead of relying on a static section list
- maps each Contents entry back to the real PDF page range
- extracts the actual first-page header text for each section
- redraws that same header on continuation pages in the same section
- keeps page numbering, bookmarks, and regenerated Contents entries aligned

## How to use it in your method

Keep your existing HTML cleanup and HTML-to-PDF conversion, then replace the current page text / section detection / footer / contents / bookmark block with:

```csharp
using var tempStream = new MemoryStream();
document.Save(tempStream);
tempStream.Position = 0;

using var loadedDocument = new PdfLoadedDocument(tempStream);

AnnualReportPdfPostProcessor.ApplyHeadersFootersContentsAndBookmarks(
    document,
    loadedDocument
);

var pdfStream = new MemoryStream();
document.Save(pdfStream);
pdfStream.Position = 0;

document.Close(true);

return (pdfStream, $"AnnualReport_{fileName}.pdf");
```

Also update the helper namespace (`SyncfusionSampleProject`) so it matches your application.

## What to remove from your current method

You no longer need the hard-coded:

- `sections` list
- manual section detection loop based on that list
- separate footer numbering loop
- manual TOC redraw loop that depends on `detectedSections`
- manual bookmark creation loop that depends on `detectedSections`

The helper handles all of those in one place and uses the real Contents entries plus the real extracted section header text from the PDF.

## Small tuning knobs

If your template has slightly less or more whitespace at the top of continuation pages, adjust these values in `AnnualReportPdfPostProcessor.DrawContinuationHeaders`:

- `float y = 8f;`
- `float leftX = 55f;`
- the header font sizes (`9.5f` and `8.5f`)

Those are the only layout-sensitive values in the helper.