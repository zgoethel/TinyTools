using TinyTools.Web.Tools;

namespace TinyTools.Tests;

public class PotraceRunnerTests
{
    // A 16x16 PBM (P4) with a filled 8x8 square in the middle.
    private static byte[] SquarePbm()
    {
        var header = System.Text.Encoding.ASCII.GetBytes("P4\n16 16\n");
        var body = new byte[16 * 2];
        for (var y = 4; y < 12; y++)
        {
            body[y * 2 + 1] = 0xF0; // bits 4..7
        }

        return [.. header, .. body];
    }

    [Fact]
    public async Task SquarePbmTracesToSvgWithOnePath()
    {
        if (!TestFiles.PotraceAvailable)
        {
            return; // potrace is optional on dev machines.
        }

        var runner = new PotraceRunner(new ConverterSettings());
        var svg = System.Text.Encoding.UTF8.GetString(
            await runner.TraceAsync(SquarePbm()));

        Assert.Contains("<svg", svg);
        Assert.Contains("<path", svg);
    }

    [Fact]
    public async Task MissingExecutableFailsWithActionableError()
    {
        var runner = new PotraceRunner(new ConverterSettings { PotracePath = "/nonexistent/potrace" });

        var ex = await Assert.ThrowsAsync<ConversionException>(() => runner.TraceAsync(SquarePbm()));
        Assert.Contains("potrace was not found", ex.Message);
        Assert.Contains("Converter:PotracePath", ex.Message);
    }
}
