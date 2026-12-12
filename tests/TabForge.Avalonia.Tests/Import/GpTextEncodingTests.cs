using System.Text;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the choice of code page for the text of a Guitar Pro 3-5 file.
// Does not own: the full import (GpLegacyEncodingRepairTests).
// Tests: GpTextEncoding.
public class GpTextEncodingTests
{
    static GpTextEncodingTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Theory]
    [InlineData(1251, "windows-1251", "Ритм гитара", "Припев")]
    [InlineData(1253, "windows-1253", "Κιθάρα ρυθμού", "Μπάσο")]
    [InlineData(1251, "windows-1251", "Куплет", "Припев, потом куплет")]
    [InlineData(1255, "windows-1255", "גיטרה ראשית", "תופים ובס")]
    [InlineData(1252, "windows-1252", "¿Qué pasa?", "Sección")]
    [InlineData(1250, "windows-1250", "Gitara prowadząca", "Zwrotka pierwsza, początek")]
    [InlineData(1252, "windows-1252", "Björns låt", "Guitare électrique à côté")]
    [InlineData(932, "shift_jis", "ギター", "ベース")]
    [InlineData(65001, "utf-8", "Бас", "Björn")]
    public void TheCodePageOfTheTextIsRecognised(int codePage, string expected, string first, string second)
    {
        var encoding = Encoding.GetEncoding(codePage);
        Assert.Equal(expected, GpTextEncoding.Detect([encoding.GetBytes(first), encoding.GetBytes(second)]));
    }

    [Fact]
    public void AsciiTextNeedsNoChoice() => Assert.Null(GpTextEncoding.Detect([Encoding.ASCII.GetBytes("Lead Guitar")]));
}
