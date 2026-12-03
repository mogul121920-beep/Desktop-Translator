using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tesseract;

namespace DesktopTranslator;

internal static class ScreenshotOcr
{
    private static readonly Regex English = new("[A-Za-z]", RegexOptions.CultureInvariant);

    // Scaling small labels before recognition is useful for cropped figures.
    // Bound the pixel count and analysis size even if the clipboard holds a large image.
    internal static byte[] Encode(BitmapSource image)
    {
        if (image.PixelWidth < 10 || image.PixelHeight < 8)
            throw new TranslationException("截图范围太小，请重新框选文字。");

        double area = (double)image.PixelWidth * image.PixelHeight;
        if (area > 24_000_000)
            throw new TranslationException("截图太大，请只框选要翻译的英文区域。");

        double scale = Math.Min(2600d / Math.Max(image.PixelWidth, image.PixelHeight),
            image.PixelHeight <= 100 ? 2 : 1);
        BitmapSource input = Math.Abs(scale - 1) < 0.01
            ? image
            : new TransformedBitmap(image, new ScaleTransform(scale, scale));
        using var buffer = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(input, PixelFormats.Gray8, null, 0)));
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    internal static string Read(byte[] png) => ReadWithQuality(png).Text;

    internal static ScreenshotOcrResult ReadWithQuality(byte[] png)
    {
        string data = Path.Combine(AppContext.BaseDirectory, "tessdata");
        using var image = Pix.LoadFromMemory(png);
        using var engine = new TesseractEngine(data, "eng", EngineMode.LstmOnly);
        var primary = Recognize(engine, image, PageSegMode.Auto);
        if (!English.IsMatch(primary.Text))
            primary = Recognize(engine, image, PageSegMode.SparseText);

        string text = ReaderSelectionText.JoinWrappedProse(primary.Text).Trim();
        bool needsReview = primary.Confidence < 0.60f
            || Regex.IsMatch(text, @"^[;|_]+[ \t]+", RegexOptions.CultureInvariant);
        if (English.IsMatch(text) && image.Height <= 220 && image.Width >= 1.6 * image.Height)
        {
            // Compact captions and chart labels should usually agree with a single-block pass.
            // Don't discard extra glyphs on a guess; flag disagreement so the user can reselect.
            var block = Recognize(engine, image, PageSegMode.SingleBlock);
            if (English.IsMatch(block.Text) && !EquivalentText(text, block.Text))
                needsReview = true;
        }

        if (!English.IsMatch(text))
            throw new TranslationException("没有识别到英文。请放大图表后只框选需要的文字。");
        if (text.Length > TranslationText.MaxLength)
            throw new TranslationException(TranslationText.TooLong);

        return new ScreenshotOcrResult(text, needsReview);
    }

    private static bool EquivalentText(string a, string b) =>
        string.Equals(Regex.Replace(a.Trim(), @"\s+", " "), Regex.Replace(b.Trim(), @"\s+", " "),
            StringComparison.OrdinalIgnoreCase);

    private static (string Text, float Confidence) Recognize(TesseractEngine engine, Pix image, PageSegMode mode)
    {
        using var page = engine.Process(image, mode);
        return (page.GetText() ?? "", page.GetMeanConfidence());
    }
}

internal readonly record struct ScreenshotOcrResult(string Text, bool NeedsReview);
