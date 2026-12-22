using System.Buffers.Binary;

namespace ShoneHtml.Tests;

public sealed class HtmlRasterTests
{
    internal const string Webp = "UklGRhoAAABXRUJQVlA4TA4AAAAvAAAAEIGI6H8g+h8NDA==";
    private const string Lossy = "UklGRjgAAABXRUJQVlA4ICwAAACQAQCdASoBAAEAAkAuAAnWqA/gCA7A/vFNr/ylXgsbo8//LQvloXy0L/laAA==";
    private const string Extended = "UklGRlQAAABXRUJQVlA4WAoAAAAQAAAAAAAAAAAAQUxQSAIAAAAAgFZQOCAsAAAAkAEAnQEqAQABAAJALgAJ1qgP4AgOwP7xTa/8pV4LG6PP/y0L5aF8tC/5WgA=";

    // The JD feature checks omit both trailing '=' characters. The AVIF's major brand is mif1.
    private const string JdWebp = "UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA";
    private const string JdAvif = "AAAAHGZ0eXBtaWYxAAAAAG1pZjFhdmlmbWlhZgAAAPFtZXRhAAAAAAAAACFoZGxyAAAAAAAAAABwaWN0AAAAAAAAAAAAAAAAAAAAAA5waXRtAAAAAAABAAAAHmlsb2MAAAAABEAAAQABAAAAAAEVAAEAAAAeAAAAKGlpbmYAAAAAAAEAAAAaaW5mZQIAAAAAAQAAYXYwMUltYWdlAAAAAHBpcHJwAAAAUWlwY28AAAAUaXNwZQAAAAAAAAABAAAAAQAAABBwYXNwAAAAAQAAAAEAAAAVYXYxQ4EgAAAKBzgABpAQ0AIAAAAQcGl4aQAAAAADCAgIAAAAF2lwbWEAAAAAAAAAAQABBAECg4QAAAAmbWRhdAoHOAAGkBDQAjITFkAAAEgAAAB5TNw9UxdXU6F6oA";
    // A 2 x 1 red still encoded independently with libheif.
    private const string RedAvif = "AAAAHGZ0eXBhdmlmAAAAAG1pZjFhdmlmbWlhZgAAANZtZXRhAAAAAAAAACFoZGxyAAAAAAAAAABwaWN0AAAAAAAAAAAAAAAAAAAAACJpbG9jAAAAAERAAAEAAQAAAAAA+gABAAAAAAAAACgAAAAjaWluZgAAAAAAAQAAABVpbmZlAgAAAAABAABhdjAxAAAAAA5waXRtAAAAAAABAAAAVmlwcnAAAAA4aXBjbwAAAAxhdjFDgQAMAAAAABRpc3BlAAAAAAAAAAIAAAABAAAAEHBpeGkAAAAAAwgICAAAABZpcG1hAAAAAAAAAAEAAQOBAgMAAAAwbWRhdBIACggYACaICGg0IDIaGUeHhiGHnnnmgAAAkEDJHGFLi9GPUUVOpKA=";

    [Fact]
    public async Task DecodesUnpaddedJdAvifAndWebpProbesToPixels()
    {
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled, MaximumPageImagePixels = 2 });
        await browser.LoadHtmlAsync($"<img src='data:image/avif;base64,{JdAvif}'><img src='data:image/webp;base64,{JdWebp}'>");
        var page = browser.Page!;
        Assert.Empty(page.ResourceFailures);
        var images = page.Document.QuerySelectorAll("img");
        Assert.Equal(Convert.FromBase64String(JdAvif + "=="), page.GetImage(images[0]));
        Assert.Equal(new byte[] { 254, 76, 0, 255 }, page.GetImageSnapshot(images[0])!.Rgba);
        Assert.Equal(Convert.FromBase64String(JdWebp + "=="), page.GetImage(images[1]));
        Assert.Equal(new byte[4], page.GetImageSnapshot(images[1])!.Rgba);
    }

    [Fact]
    public async Task ChecksAvifPixelBudgetBeforeDecoding()
    {
        var bytes = Convert.FromBase64String(RedAvif);
        Assert.True(HtmlRaster.HasSignature(bytes));
        Assert.Equal(2, HtmlRaster.GetPixelCount(bytes));
        Assert.Null(HtmlImageDecoder.Open(bytes, default, null, 1, out var exceeded));
        Assert.True(exceeded);
        var decoded = Assert.IsType<HtmlRendererPixels>(HtmlImageDecoder.Decode(bytes, maximumPixels: 2));
        Assert.Equal((2, 1), (decoded.Width, decoded.Height));
        Assert.Equal(new byte[] { 254, 0, 0, 255, 254, 0, 0, 255 }, decoded.Rgba);
        Assert.Throws<OperationCanceledException>(() => HtmlImageDecoder.Decode(bytes, new(canceled: true)));

        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled, MaximumPageImagePixels = 1 });
        await browser.LoadHtmlAsync($"<img src='data:image/avif;base64,{RedAvif.TrimEnd('=')}'>");
        Assert.Equal(HtmlResourceFailureCategory.Budget, Assert.Single(browser.Page!.ResourceFailures).Category);
    }

    [Fact]
    public void RejectsOversizedAvifAndMismatchedPayloads()
    {
        var bytes = Convert.FromBase64String(RedAvif);
        var width = bytes.AsSpan().IndexOf("ispe"u8) + 8;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(width), HtmlRaster.MaximumImageDimension + 1);
        Assert.Equal(0, HtmlRaster.GetPixelCount(bytes));
        Assert.Null(HtmlImageDecoder.Decode(bytes));
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(width), 3000);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(width + 4), 3000);
        Assert.Equal(0, HtmlRaster.GetPixelCount(bytes));
        Assert.Null(HtmlImageDecoder.Decode(bytes));

        // The AV1 payload still encodes two pixels even if the container claims only one.
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(width), 1);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(width + 4), 1);
        Assert.Null(HtmlImageDecoder.Decode(bytes, maximumPixels: 1));
    }

    [Fact]
    public async Task RejectsTruncatedEbtoolAvifAndUnsupportedJxl()
    {
        // iloc references 29 bytes at offset 282, but the probe is only 305 bytes long.
        const string truncated = "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAADybWV0YQAAAAAAAAAoaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAGxpYmF2aWYAAAAADnBpdG0AAAAAAAEAAAAeaWxvYwAAAABEAAABAAEAAAABAAABGgAAAB0AAAAoaWluZgAAAAAAAQAAABppbmZlAgAAAAABAABhdjAxQ29sb3IAAAAAamlwcnAAAABLaXBjbwAAABRpc3BlAAAAAAAAAAEAAAABAAAAEHBpeGkAAAAAAwgICAAAAAxhdjFDgQ0MAAAAABNjb2xybmNseAACAAIABoAAAAAXaXBtYQAAAAAAAAABAAEEAQKDBAAAACVtZGF0EgAKCBgABogQEDQgMgkQAAAAB8dSLfI=";
        const string jxl = "/woIELASCAgQAFwASxLFgkWAHL0xqnCBCV0qDp901Te/5QM=";
        Assert.Null(HtmlImageDecoder.Decode(Convert.FromBase64String(jxl)));
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await browser.LoadHtmlAsync($"<img src='data:image/avif;base64,{truncated}'><img src='data:image/jxl;base64,{jxl}'>");
        var page = browser.Page!;
        Assert.Equal(2, page.ResourceFailures.Count);
        Assert.All(page.ResourceFailures, failure => Assert.Equal(HtmlResourceFailureCategory.Decode, failure.Category));
        Assert.All(page.Document.QuerySelectorAll("img"), element => Assert.Null(page.GetImageSnapshot(element)));
    }

    [Theory]
    [InlineData(Webp, 128)]
    [InlineData(Lossy, 255)]
    [InlineData(Extended, 128)]
    public void DecodesStillWebpToStraightRgba(string encoded, int alpha)
    {
        var bytes = Convert.FromBase64String(encoded);
        Assert.Equal(1, HtmlRaster.GetPixelCount(bytes));
        var decoded = Assert.IsType<HtmlRendererPixels>(HtmlImageDecoder.Decode(bytes));
        Assert.Equal(1, decoded.Width);
        Assert.Equal(1, decoded.Height);
        Assert.Equal(new byte[] { 255, 0, 0, (byte)alpha }, decoded.Rgba);
    }

    [Fact]
    public void RejectsTruncatedOversizedOrAnimatedContainers()
    {
        var truncated = Convert.FromBase64String(Webp)[..^1];
        Assert.Equal(0, HtmlRaster.GetPixelCount(truncated));
        Assert.Null(HtmlImageDecoder.Decode(truncated));

        var invalidChunk = Convert.FromBase64String(Webp);
        BinaryPrimitives.WriteUInt32LittleEndian(invalidChunk.AsSpan(16), uint.MaxValue);
        Assert.Equal(0, HtmlRaster.GetPixelCount(invalidChunk));

        var oversized = Convert.FromBase64String(Webp);
        BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(21), 0x1000);
        Assert.Equal(0, HtmlRaster.GetPixelCount(oversized));

        var animated = Convert.FromBase64String(Extended);
        animated[20] |= 2;
        Assert.Equal(0, HtmlRaster.GetPixelCount(animated));

        var mismatched = Convert.FromBase64String(Extended);
        mismatched[24] = 1;
        Assert.Equal(0, HtmlRaster.GetPixelCount(mismatched));
    }
}
